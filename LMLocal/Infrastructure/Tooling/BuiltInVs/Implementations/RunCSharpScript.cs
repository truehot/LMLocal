using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Application.SubAgents;
using LMLocal.Application.Tool;
using LMLocal.Core.Common;
using LMLocal.Core.Models;
using LMLocal.Core.Models.Usage;
using LMLocal.Infrastructure.Tooling.Abstractions;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Abstractions;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Scripting;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Snapshot;
using LMLocal.Infrastructure.Tooling.Scripts;
using Newtonsoft.Json;

namespace LMLocal.Infrastructure.Tooling.BuiltInVs.Implementations
{
    /// <summary>
    /// Runs model-written C# (top-level statements) in the AppContainer sandbox, or only checks and saves it: reads go through the broker,
    /// the script writes only to the session's scratch folder, and a script is saved only after a successful run.
    /// </summary>
    internal sealed class RunCSharpScript : IBuiltInTool, IBuiltInToolAppliedTimeout, IBuiltInToolProgress, IBuiltInToolAvailability
    {
        internal const string Name = "csharp_script";

        /// <summary>Output the model receives in the answer; the rest goes to <c>scratch:output-&lt;runId&gt;.txt</c>.</summary>
        internal const int MaxResponseOutputChars = 16 * 1024;

        private const int CompletionErrorMaxChars = 160;

        private const int StatusArgsMaxChars = 80;

        private readonly IScriptsConfigManager _config;
        private readonly IScriptSandbox _sandbox;
        private readonly ScriptPreparer _preparer;
        private readonly IWorkspaceContext _workspace;
        private readonly IChatPersistenceService _chatPersistence;
        private readonly ISnapshotManager _snapshots;
        private readonly ISearchResultCache _searchCache;
        private readonly Func<ISubAgentsService> _subAgentsServiceResolver;
        private readonly Func<IBuiltInVsToolProvider> _builtInToolProviderResolver;
        private readonly IUsageRecorder _usageRecorder;

        public RunCSharpScript(
            IScriptsConfigManager config,
            IScriptSandbox sandbox,
            ScriptPreparer preparer,
            IWorkspaceContext workspace,
            IChatPersistenceService chatPersistence,
            ISnapshotManager snapshots = null,
            ISearchResultCache searchCache = null,
            Func<ISubAgentsService> subAgentsServiceResolver = null,
            Func<IBuiltInVsToolProvider> builtInToolProviderResolver = null,
            IUsageRecorder usageRecorder = null)
        {
            _config = config ?? throw new ArgumentNullException(nameof(config));
            _sandbox = sandbox ?? throw new ArgumentNullException(nameof(sandbox));
            _preparer = preparer ?? throw new ArgumentNullException(nameof(preparer));
            _workspace = workspace ?? throw new ArgumentNullException(nameof(workspace));
            _chatPersistence = chatPersistence ?? throw new ArgumentNullException(nameof(chatPersistence));
            _snapshots = snapshots;
            _searchCache = searchCache;
            _subAgentsServiceResolver = subAgentsServiceResolver;
            _builtInToolProviderResolver = builtInToolProviderResolver;
            _usageRecorder = usageRecorder;
        }

        public string ToolName => Name;

        /// <summary>Starts a process like run_tests; it edits no source files, only the scripts it is asked to save.</summary>
        public ToolAccessLevel AccessLevel => ToolAccessLevel.Execution;

        public WorkspaceSupport SupportedWorkspaces => WorkspaceSupport.All;

        /// <summary>Read from <c>scripts.json</c> on every call, so the external watchdog follows a changed setting.</summary>
        public ToolExecutionLimits TimeoutLimits => new ToolExecutionLimits(TimeSpan.FromSeconds(_config.Current.TimeoutSeconds));

        /// <summary>Scripts are switched on and the sandbox check of this Visual Studio session has not failed.</summary>
        public bool IsAvailable => _config.Current.EnableScripts && _sandbox.Status.State != ScriptSandboxState.Failed;

        /// <summary>In the ask and session modes a call waits for a card, which a SubAgent cannot show.</summary>
        public bool RequiresConfirmation => !string.Equals(_config.Current.ApprovalMode, ToolApprovalModes.Allow, StringComparison.Ordinal);

        public Task<object> ExecuteAsync(Dictionary<string, object> parameters, CancellationToken cancellationToken = default)
            => ExecuteCoreAsync(parameters, TimeoutLimits.DefaultTimeout, cancellationToken, null);

        public Task<object> ExecuteAsync(Dictionary<string, object> parameters, TimeSpan appliedTimeout, CancellationToken cancellationToken)
            => ExecuteCoreAsync(parameters, appliedTimeout, cancellationToken, null);

        public Task<object> ExecuteAsync(Dictionary<string, object> parameters, TimeSpan appliedTimeout, CancellationToken cancellationToken, IProgress<ToolActivityEvent> progress)
            => ExecuteCoreAsync(parameters, appliedTimeout, cancellationToken, progress);

        private async Task<object> ExecuteCoreAsync(Dictionary<string, object> parameters, TimeSpan appliedTimeout, CancellationToken cancellationToken, IProgress<ToolActivityEvent> progress)
        {
            ScriptsConfigFile config = await _config.GetAsync(cancellationToken).ConfigureAwait(false);
            if (!config.EnableScripts)
                return Failure("C# scripts are switched off in the Scripts settings.");

            var workspace = _workspace.Current;
            string solutionDirectory = workspace.IsOpen ? workspace.RootDirectory : null;

            PreparedScript script = _preparer.PrepareForRun(parameters ?? new Dictionary<string, object>(), config, solutionDirectory);

            if (script.SaveOnly)
            {
                return script.IsRunnable
                    ? await SaveWithoutRunAsync(script, solutionDirectory, cancellationToken).ConfigureAwait(false)
                    : script.ToFailureResponse();
            }

            if (!script.IsRunnable)
                return script.ToFailureResponse();

            ScriptSandboxStatus status = await _sandbox.CheckAsync(false, cancellationToken).ConfigureAwait(false);
            if (status.State != ScriptSandboxState.Ready)
                return Failure("The script sandbox is unavailable on this machine (" + status.Describe() + "); this tool is switched off until Visual Studio restarts.");

            string scratchFolder = ScriptScratch.GetSessionFolder(_config.ChatFolder, _chatPersistence.CurrentSessionId);

            using (var broker = new ScriptBroker(new ScriptBrokerOptions
            {
                SolutionDirectory = solutionDirectory,
                ReadFolders = config.ReadFolders
                    .Where(f => f != null && !string.IsNullOrWhiteSpace(f.Alias) && !string.IsNullOrWhiteSpace(f.Path))
                    .GroupBy(f => f.Alias, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key, g => g.First().Path, StringComparer.OrdinalIgnoreCase),
                ScratchFolder = scratchFolder,
                ProtectedFolder = _config.ChatFolder
            }))
            {
                var llm = new ScriptLlmService(config, _subAgentsServiceResolver, _builtInToolProviderResolver, _usageRecorder, _config.ChatFolder, progress);
                var handler = new ScriptCallRouter(broker, llm);

                ScriptHostRunResult run = null;
                try
                {
                    run = await _sandbox.RunAsync(
                        script.Compilation.AssemblyImage,
                        script.Compilation.PdbImage,
                        script.Args,
                        (long)config.MemoryLimitMb * 1024 * 1024,
                        handler,
                        appliedTimeout,
                        cancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    await llm.RecordUsageAsync(InterruptionOf(run, cancellationToken)).ConfigureAwait(false);
                }

                RunCSharpScriptResponse response = BuildResponse(run, broker, scratchFolder, appliedTimeout);
                response.Action = script.Action;
                response.Executed = run.ProcessStarted;

                if (response.Success && script.SaveAs != null)
                    await SaveScriptAsync(script, solutionDirectory, response, cancellationToken).ConfigureAwait(false);

                return response;
            }
        }

        /// <summary>How the run failed or was cut short, for its Usage record; null when the script finished. A run that threw has no result.</summary>
        private static UsageOutcome? InterruptionOf(ScriptHostRunResult run, CancellationToken cancellationToken)
        {
            if (run == null)
                return cancellationToken.IsCancellationRequested ? UsageOutcome.Cancelled : UsageOutcome.Error;

            if (run.TimedOut)
                return UsageOutcome.Timeout;

            bool finished = run.Completion != null && run.Completion.Error == null;
            return finished ? (UsageOutcome?)null : UsageOutcome.Error;
        }

        /// <summary>Writes the checked code without a sandbox, a broker or a script process: the only thing created is the file itself.</summary>
        private async Task<RunCSharpScriptResponse> SaveWithoutRunAsync(PreparedScript script, string solutionDirectory, CancellationToken cancellationToken)
        {
            var response = new RunCSharpScriptResponse { Action = script.Action, Executed = false };
            await SaveScriptAsync(script, solutionDirectory, response, cancellationToken).ConfigureAwait(false);

            if (response.SaveError != null)
            {
                response.Success = false;
                response.ErrorMessage = response.SaveError;
            }
            else
            {
                response.Success = true;
            }

            return response;
        }

        /// <summary>Saves the checked code; a script in the solution gets a snapshot first, so the Changes panel can roll it back.</summary>
        private async Task SaveScriptAsync(PreparedScript script, string solutionDirectory, RunCSharpScriptResponse response, CancellationToken cancellationToken)
        {
            string fullPath = script.SaveAsFullPath;
            try
            {
                bool exists = File.Exists(fullPath);
                if (exists && (File.GetAttributes(fullPath) & FileAttributes.ReparsePoint) != 0)
                {
                    response.SaveError = $"'{script.SaveAs}' became a junction or a symbolic link; the script was not saved.";
                    return;
                }

                bool inSolution = !string.IsNullOrEmpty(solutionDirectory) && ScriptLibrary.IsInside(fullPath, solutionDirectory);
                if (inSolution)
                {
                    if (_snapshots == null)
                        throw new InvalidOperationException("Snapshots are not available, so the script was not saved.");

                    await _snapshots.SnapshotFileAsync(fullPath, exists ? SnapshotChangeStatus.BeforeModify : SnapshotChangeStatus.BeforeCreate, cancellationToken).ConfigureAwait(false);
                }

                Directory.CreateDirectory(Path.GetDirectoryName(fullPath));
                File.WriteAllText(fullPath, script.Code, new UTF8Encoding(false));

                if (inSolution)
                    _searchCache?.Clear();

                response.SavedAs = script.SaveAs;
                response.Saved = exists ? "updated" : "created";
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is InvalidOperationException)
            {
                InternalLogger.Warn("The script could not be saved: " + ex.Message);
                response.SaveError = script.SaveOnly
                    ? $"'{script.SaveAs}' could not be saved: {ex.Message}"
                    : $"The script ran, but '{script.SaveAs}' could not be saved: {ex.Message}";
            }
        }

        private static RunCSharpScriptResponse BuildResponse(ScriptHostRunResult run, ScriptBroker broker, string scratchFolder, TimeSpan appliedTimeout)
        {
            var response = new RunCSharpScriptResponse
            {
                DurationMs = run.DurationMs,
                TimedOut = run.TimedOut,
                ScratchWritten = broker.ScratchWritten.Count == 0 ? null : broker.ScratchWritten.ToList()
            };

            string output = run.Completion?.Output ?? string.Empty;
            response.OutputTruncated = run.Completion?.OutputTruncated == true;

            if (output.Length > MaxResponseOutputChars)
            {
                string runId = Guid.NewGuid().ToString("N").Substring(0, 8);
                string name = "output-" + runId + ".txt";
                try
                {
                    Directory.CreateDirectory(scratchFolder);
                    File.WriteAllText(Path.Combine(scratchFolder, name), output, new UTF8Encoding(false));
                    response.OutputFile = ScriptScratch.PathPrefix + name;
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    InternalLogger.Warn("The full script output could not be saved to scratch: " + ex.Message);
                }

                output = output.Substring(0, MaxResponseOutputChars);
                response.OutputTruncated = true;
            }

            response.Output = output;

            if (run.Completion == null)
            {
                response.Success = false;
                response.ErrorMessage = run.HostError ?? (run.TimedOut
                    ? $"The script was stopped after {(int)Math.Round(appliedTimeout.TotalSeconds)} s (timeout from the Scripts settings)."
                    : DescribeCrash(run));
            }
            else if (run.Completion.Error != null)
            {
                response.Success = false;
                response.Exception = new RunCSharpScriptResponse.ScriptException
                {
                    Type = run.Completion.Error.Type,
                    Message = run.Completion.Error.Message,
                    Line = run.Completion.Error.Line
                };
                response.ErrorMessage = "The script threw " + run.Completion.Error.Type + (run.Completion.Error.Line.HasValue ? " at line " + run.Completion.Error.Line.Value.ToString(CultureInfo.InvariantCulture) : string.Empty) + ".";
            }
            else
            {
                response.Success = true;
            }

            if (run.CleanupError != null)
                AddCleanupError(response, run.CleanupError);

            return response;
        }

        /// <summary>A run whose host did not stop cleanly is a failure even with a result, so the problem is never hidden behind success.</summary>
        private static void AddCleanupError(RunCSharpScriptResponse response, string cleanupError)
        {
            if (response.Success)
            {
                response.Success = false;
                response.ErrorMessage = "The script finished, but its process was not cleaned up: " + cleanupError;
                return;
            }

            response.ErrorMessage += " " + cleanupError;
        }

        private static string DescribeCrash(ScriptHostRunResult run)
        {
            const uint StackOverflow = 0xC00000FD;
            string error = string.IsNullOrWhiteSpace(run.StandardError) ? string.Empty : " " + run.StandardError.Trim();

            if (run.ExitCode == StackOverflow)
                return "The script process crashed with a stack overflow (endless recursion?)." + error;

            return "The script process ended without a result (exit code 0x" + (run.ExitCode ?? 0).ToString("X8", CultureInfo.InvariantCulture) + ")." + error;
        }

        private static RunCSharpScriptResponse Failure(string message) => new RunCSharpScriptResponse { Success = false, ErrorMessage = message };

        /// <summary>"Running 'count-errors.cs' (args: a, b)... ", "Running inline C# script (42 lines) → saves as 'x.cs'... " or "Saving 'x.cs' without running it... ".</summary>
        public string GetProcessingMessage(Dictionary<string, object> parameters)
        {
            string action = ParameterText(parameters, ScriptPreparer.ActionParameter);
            string path = ParameterText(parameters, ScriptPreparer.PathParameter);
            string code = ParameterText(parameters, ScriptPreparer.CodeParameter);

            if (string.Equals(action, ScriptPreparer.SaveAction, StringComparison.OrdinalIgnoreCase))
                return string.IsNullOrWhiteSpace(path) ? "Saving C# script... " : $"Saving '{path.Trim()}' without running it... ";

            var text = new StringBuilder("Running ");
            if (!string.IsNullOrWhiteSpace(path) && string.IsNullOrWhiteSpace(code))
            {
                text.Append('\'').Append(path.Trim()).Append('\'');
            }
            else
            {
                text.Append("inline C# script");
                if (!string.IsNullOrEmpty(code))
                {
                    int lines = code.TrimEnd('\r', '\n').Split('\n').Length;
                    text.Append(" (").Append(lines.ToString(CultureInfo.InvariantCulture)).Append(lines == 1 ? " line)" : " lines)");
                }
            }

            string args = FormatArgs(parameters);
            if (args != null)
                text.Append(" (args: ").Append(args).Append(')');

            if (string.Equals(action, ScriptPreparer.RunAndSaveAction, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(path))
                text.Append(" → saves as '").Append(path.Trim()).Append('\'');

            return text.Append("... ").ToString();
        }

        private static string ParameterText(Dictionary<string, object> parameters, string name)
        {
            return parameters != null && parameters.TryGetValue(name, out object value) && !(value is System.Collections.IEnumerable && !(value is string))
                ? value?.ToString()
                : null;
        }

        private static string FormatArgs(Dictionary<string, object> parameters)
        {
            if (parameters == null || !parameters.TryGetValue(ScriptPreparer.ArgsParameter, out object value) || value is string || !(value is System.Collections.IEnumerable items))
                return null;

            string joined = string.Join(", ", items.Cast<object>().Select(item => item?.ToString() ?? string.Empty));
            if (joined.Length == 0)
                return null;

            return joined.Length > StatusArgsMaxChars ? joined.Substring(0, StatusArgsMaxChars) + "..." : joined;
        }

        public string GetCompletionMessage(object result)
        {
            if (!(result is RunCSharpScriptResponse response))
                return "Finished.";

            if (string.Equals(response.Action, ScriptPreparer.SaveAction, StringComparison.Ordinal))
            {
                return response.Success
                    ? $"Saved '{response.SavedAs}' without running it."
                    : "Saving failed: " + Shorten(response.ErrorMessage);
            }

            if (response.Success)
            {
                string written = response.ScratchWritten == null ? string.Empty : $", wrote {string.Join(", ", response.ScratchWritten)}";
                string saved = response.SavedAs != null ? $", {response.Saved} {response.SavedAs}" : response.SaveError != null ? ", not saved" : string.Empty;
                return $"Finished in {response.DurationMs} ms{written}{saved}.";
            }

            return "Failed: " + Shorten(response.ErrorMessage);
        }

        private static string Shorten(string error)
        {
            string text = error ?? "failed";
            return text.Length > CompletionErrorMaxChars ? text.Substring(0, CompletionErrorMaxChars) + "..." : text;
        }

        public ToolDefinition GetToolInfo()
        {
            return new ToolDefinition
            {
                Name = ToolName,
                Description =
                    "Run or save sandboxed C# scripts (.NET Framework 4.8) for data analysis, transformations and benchmarks.\n" +
                    "- 'run': execute inline code or a saved script.\n" +
                    "- 'run_and_save': run code and save on success.\n" +
                    "- 'save': validate and save without running.\n" +
                    "API: Solution, Files, Scratch, Json, Csv, Bench, Llm (see get_api 'llm'). No direct filesystem access, network or processes.\n" +
                    "Use script_files: 'describe_script' for arguments, 'list_folders' for aliases. Before writing code, " +
                    "use 'get_api' for examples and rules ('authoring' for saved script headers, 'bench' for benchmarks).",
                Parameters = new ToolParameters
                {
                    Type = "object",
                    Properties = new Dictionary<string, ToolDetails>
                    {
                        [ScriptPreparer.ActionParameter] = new ToolDetails
                        {
                            Type = "string",
                            Description = "Required, one of: 'run' (run 'code' or 'path'), 'run_and_save' (run 'code' and save it to 'path' after a successful run), 'save' (check 'code' and write it to 'path' without running)."
                        },
                        [ScriptPreparer.CodeParameter] = new ToolDetails
                        {
                            Type = "string",
                            Description = "C# top-level statements; local functions, records and classes may follow the statements. Up to 100 000 characters. Required for 'run_and_save' and 'save', and for 'run' instead of 'path'."
                        },
                        [ScriptPreparer.PathParameter] = new ToolDetails
                        {
                            Type = "string",
                            Description = "A .cs path inside the saved scripts folder, such as 'count-errors.cs': the source for 'run', the destination for 'run_and_save' and 'save'. script_files lists what is there."
                        },
                        [ScriptPreparer.ArgsParameter] = new ToolDetails
                        {
                            Type = "array",
                            Items = new ToolDetails { Type = "string" },
                            Description = "Optional strings passed to the script as 'args' (up to 32), so one saved script runs over different dates, folders or filters; checked against the header of the script."
                        }
                    },
                    Required = new List<string> { ScriptPreparer.ActionParameter }
                }
            };
        }
    }

    /// <summary>Answer of <c>csharp_script</c>.</summary>
    public sealed class RunCSharpScriptResponse
    {
        [JsonProperty("success")]
        public bool Success { get; set; }

        /// <summary>The action of the call: <c>run</c>, <c>run_and_save</c> or <c>save</c>.</summary>
        [JsonProperty("action", NullValueHandling = NullValueHandling.Ignore)]
        public string Action { get; set; }

        /// <summary>False when no script process started: the code was only saved, or the run ended before its process was created.</summary>
        [JsonProperty("executed")]
        public bool Executed { get; set; }

        [JsonProperty("output", NullValueHandling = NullValueHandling.Ignore)]
        public string Output { get; set; }

        [JsonProperty("output_truncated", DefaultValueHandling = DefaultValueHandling.Ignore)]
        public bool OutputTruncated { get; set; }

        /// <summary>Set only when the output was cut: the whole output in scratch.</summary>
        [JsonProperty("output_file", NullValueHandling = NullValueHandling.Ignore)]
        public string OutputFile { get; set; }

        [JsonProperty("scratch_written", NullValueHandling = NullValueHandling.Ignore)]
        public List<string> ScratchWritten { get; set; }

        /// <summary>The path the code was saved to.</summary>
        [JsonProperty("saved_as", NullValueHandling = NullValueHandling.Ignore)]
        public string SavedAs { get; set; }

        /// <summary>"created" or "updated".</summary>
        [JsonProperty("saved", NullValueHandling = NullValueHandling.Ignore)]
        public string Saved { get; set; }

        /// <summary>The code could not be saved: the run succeeded but nothing was written, or a save-only call wrote nothing.</summary>
        [JsonProperty("save_error", NullValueHandling = NullValueHandling.Ignore)]
        public string SaveError { get; set; }

        [JsonProperty("compile_errors", NullValueHandling = NullValueHandling.Ignore)]
        public List<LineMessage> CompileErrors { get; set; }

        [JsonProperty("not_allowed", NullValueHandling = NullValueHandling.Ignore)]
        public List<LineSymbol> NotAllowed { get; set; }

        [JsonProperty("exception", NullValueHandling = NullValueHandling.Ignore)]
        public ScriptException Exception { get; set; }

        [JsonProperty("timed_out", DefaultValueHandling = DefaultValueHandling.Ignore)]
        public bool TimedOut { get; set; }

        [JsonProperty("duration_ms", DefaultValueHandling = DefaultValueHandling.Ignore)]
        public long DurationMs { get; set; }

        [JsonProperty("error_message", NullValueHandling = NullValueHandling.Ignore)]
        public string ErrorMessage { get; set; }

        public sealed class LineMessage
        {
            [JsonProperty("line")]
            public int Line { get; set; }

            [JsonProperty("message")]
            public string Message { get; set; }
        }

        public sealed class LineSymbol
        {
            [JsonProperty("line")]
            public int Line { get; set; }

            [JsonProperty("symbol")]
            public string Symbol { get; set; }
        }

        public sealed class ScriptException
        {
            [JsonProperty("type")]
            public string Type { get; set; }

            [JsonProperty("message")]
            public string Message { get; set; }

            [JsonProperty("line", NullValueHandling = NullValueHandling.Ignore)]
            public int? Line { get; set; }
        }
    }
}
