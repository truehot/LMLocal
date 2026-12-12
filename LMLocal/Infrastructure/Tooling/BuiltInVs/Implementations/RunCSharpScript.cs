using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Core.Common;
using LMLocal.Core.Models;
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
    /// Runs model-written C# (top-level statements) in the AppContainer sandbox: reads go through the broker, the script writes only to
    /// the session's scratch folder; with <c>save_as</c> the tool itself saves the code to the scripts folder after a successful run.
    /// </summary>
    internal sealed class RunCSharpScript : IBuiltInTool, IBuiltInToolAppliedTimeout, IBuiltInToolAvailability
    {
        internal const string Name = "run_csharp_script";

        /// <summary>Output the model receives in the answer; the rest goes to <c>scratch:output-&lt;runId&gt;.txt</c>.</summary>
        internal const int MaxResponseOutputChars = 16 * 1024;

        private const int CompletionErrorMaxChars = 160;

        private const int StatusArgsMaxChars = 80;

        private readonly IScriptsConfigManager _config;
        private readonly IScriptSandbox _sandbox;
        private readonly ScriptPreparer _preparer;
        private readonly IVsDependencies _vsDependencies;
        private readonly IChatPersistenceService _chatPersistence;
        private readonly ISnapshotManager _snapshots;
        private readonly ISearchResultCache _searchCache;

        public RunCSharpScript(
            IScriptsConfigManager config,
            IScriptSandbox sandbox,
            ScriptPreparer preparer,
            IVsDependencies vsDependencies,
            IChatPersistenceService chatPersistence,
            ISnapshotManager snapshots = null,
            ISearchResultCache searchCache = null)
        {
            _config = config ?? throw new ArgumentNullException(nameof(config));
            _sandbox = sandbox ?? throw new ArgumentNullException(nameof(sandbox));
            _preparer = preparer ?? throw new ArgumentNullException(nameof(preparer));
            _vsDependencies = vsDependencies ?? throw new ArgumentNullException(nameof(vsDependencies));
            _chatPersistence = chatPersistence ?? throw new ArgumentNullException(nameof(chatPersistence));
            _snapshots = snapshots;
            _searchCache = searchCache;
        }

        public string ToolName => Name;

        /// <summary>Starts a process like run_tests; it edits no source files, only the scripts it is asked to save.</summary>
        public ToolAccessLevel AccessLevel => ToolAccessLevel.Execution;

        /// <summary>Read from <c>scripts.json</c> on every call, so the external watchdog follows a changed setting.</summary>
        public ToolExecutionLimits TimeoutLimits => new ToolExecutionLimits(TimeSpan.FromSeconds(_config.Current.TimeoutSeconds));

        /// <summary>Scripts are switched on and the sandbox check of this Visual Studio session has not failed.</summary>
        public bool IsAvailable => _config.Current.EnableScripts && _sandbox.Status.State != ScriptSandboxState.Failed;

        /// <summary>In the ask and session modes a run waits for a card, which a SubAgent cannot show.</summary>
        public bool RequiresConfirmation => !string.Equals(_config.Current.ApprovalMode, ToolApprovalModes.Allow, StringComparison.Ordinal);

        public Task<object> ExecuteAsync(Dictionary<string, object> parameters, CancellationToken cancellationToken = default)
            => ExecuteAsync(parameters, TimeoutLimits.DefaultTimeout, cancellationToken);

        public async Task<object> ExecuteAsync(Dictionary<string, object> parameters, TimeSpan appliedTimeout, CancellationToken cancellationToken)
        {
            ScriptsConfigFile config = await _config.GetAsync(cancellationToken).ConfigureAwait(false);
            if (!config.EnableScripts)
                return Failure("C# scripts are switched off in the Scripts settings.");

            string solutionDirectory = _vsDependencies.IsSolutionOpen ? _vsDependencies.GetSolutionDirectory() : null;

            PreparedScript script = _preparer.PrepareForRun(parameters ?? new Dictionary<string, object>(), config, solutionDirectory);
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
                ScriptHostRunResult run = await _sandbox.RunAsync(
                    script.Compilation.AssemblyImage,
                    script.Compilation.PdbImage,
                    script.Args,
                    (long)config.MemoryLimitMb * 1024 * 1024,
                    broker,
                    appliedTimeout,
                    cancellationToken).ConfigureAwait(false);

                RunCSharpScriptResponse response = BuildResponse(run, broker, scratchFolder, appliedTimeout);

                if (response.Success && script.SaveAs != null)
                    await SaveScriptAsync(script, solutionDirectory, response, cancellationToken).ConfigureAwait(false);

                return response;
            }
        }

        /// <summary>Saves the code that just ran; a script in the solution gets a snapshot first, so the Changes panel can roll it back.</summary>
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
                if (inSolution && _snapshots != null && _snapshots.IsBatchActive)
                    await _snapshots.SnapshotFileAsync(fullPath, exists ? SnapshotChangeStatus.BeforeModify : SnapshotChangeStatus.BeforeCreate, cancellationToken).ConfigureAwait(false);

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
                response.SaveError = $"The script ran, but '{script.SaveAs}' could not be saved: {ex.Message}";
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
                return response;
            }

            if (run.Completion.Error != null)
            {
                response.Success = false;
                response.Exception = new RunCSharpScriptResponse.ScriptException
                {
                    Type = run.Completion.Error.Type,
                    Message = run.Completion.Error.Message,
                    Line = run.Completion.Error.Line
                };
                response.ErrorMessage = "The script threw " + run.Completion.Error.Type + (run.Completion.Error.Line.HasValue ? " at line " + run.Completion.Error.Line.Value.ToString(CultureInfo.InvariantCulture) : string.Empty) + ".";
                return response;
            }

            response.Success = true;
            return response;
        }

        private static string DescribeCrash(ScriptHostRunResult run)
        {
            const uint StackOverflow = 0xC00000FD;
            string error = string.IsNullOrWhiteSpace(run.StandardError) ? string.Empty : " " + run.StandardError.Trim();

            if (run.ExitCode == StackOverflow)
                return "The script process crashed with a stack overflow (endless recursion?)." + error;

            return "The script process ended without a result (exit code 0x" + (run.ExitCode ?? 0).ToString("X8", CultureInfo.InvariantCulture) + ", memory limit or crash)." + error;
        }

        private static RunCSharpScriptResponse Failure(string message) => new RunCSharpScriptResponse { Success = false, ErrorMessage = message };

        /// <summary>"Running 'count-errors.cs' (args: a, b) → saves as 'x.cs'... " or "Running inline C# script (42 lines)... ".</summary>
        public string GetProcessingMessage(Dictionary<string, object> parameters)
        {
            string path = ParameterText(parameters, "path");
            string code = ParameterText(parameters, "code");
            string saveAs = ParameterText(parameters, "save_as");

            var text = new StringBuilder("Running ");
            if (!string.IsNullOrWhiteSpace(path))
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

            if (!string.IsNullOrWhiteSpace(saveAs))
                text.Append(" → saves as '").Append(saveAs.Trim()).Append('\'');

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
            if (parameters == null || !parameters.TryGetValue("args", out object value) || value is string || !(value is System.Collections.IEnumerable items))
                return null;

            string joined = string.Join(", ", items.Cast<object>().Select(item => item?.ToString() ?? string.Empty));
            if (joined.Length == 0)
                return null;

            return joined.Length > StatusArgsMaxChars ? joined.Substring(0, StatusArgsMaxChars) + "..." : joined;
        }

        public string GetCompletionMessage(object result)
        {
            var response = result as RunCSharpScriptResponse;
            if (response == null)
                return "Finished.";

            if (response.Success)
            {
                string written = response.ScratchWritten == null ? string.Empty : $", wrote {string.Join(", ", response.ScratchWritten)}";
                string saved = response.SavedAs != null ? $", {response.Saved} {response.SavedAs}" : response.SaveError != null ? ", not saved" : string.Empty;
                return $"Finished in {response.DurationMs} ms{written}{saved}.";
            }

            string error = response.ErrorMessage ?? "failed";
            return "Failed: " + (error.Length > CompletionErrorMaxChars ? error.Substring(0, CompletionErrorMaxChars) + "..." : error);
        }

        public ToolDefinition GetToolInfo()
        {
            return new ToolDefinition
            {
                Name = ToolName,
                Description =
                    "Runs a C# script (top-level statements, no class or Main needed) in a sandbox and returns what it printed. Use it to count, group, compare or " +
                    "transform data mechanically instead of reading files into the conversation: the script reads the files itself, writes full results to " +
                    "scratch and prints a short summary. The code runs on .NET Framework 4.8 (C# latest with polyfills for ranges, records, MaxBy/MinBy/DistinctBy/Chunk); " +
                    "speed measured with Bench relates to that runtime. The sandbox has no network, no file system and no processes: files are reached only through this API:\n" +
                    "- Solution.ReadAllText/ReadAllLines/ReadLines(path) (ReadLines streams large files), ReadTailLines(path, count), Exists, GetInfo, FindFiles(glob): files of the open solution; " +
                    "a glob without '/' matches file names anywhere ('*.cs'), '**' crosses folders ('src/**/*Tests.cs'); bin, obj, .git and the like are skipped.\n" +
                    "- Files.* with the same methods: read-only folders from the settings, path \"alias:relative/path\", Files.FindFiles(\"alias:*.jsonl\"); " +
                    "script_files action 'list_folders' shows the folders and what is in them.\n" +
                    "- Scratch.WriteAllText/AppendAllText(name, text), ReadAllText, ReadLines, Delete, ListFiles: the session's scratch folder, plain file names; " +
                    "read results later with script_files (action 'list_scratch' or 'read_scratch') or in the next script.\n" +
                    "- Json.Parse(text) -> JToken, Json.ParseLines(text) for JSONL; navigate with indexers, Value<T>(), Children(), Properties(), SelectToken. Csv.Parse(text, ',') -> List<string[]>. " +
                    "XDocument.Parse / XElement.Parse with LINQ to XML.\n" +
                    "- Bench.Measure(name, action) / Bench.Measure(name, () => value) / Bench.Compare((\"a\", () => ...), (\"b\", () => ...)): timing and allocations, printed as a table.\n" +
                    "Allowed: System, collections, LINQ, Regex, StringBuilder, Math, DateTime, Stopwatch, Random, string helpers of Path, Console.Write/WriteLine. " +
                    "Not allowed: System.IO.File/Directory/streams, reflection, Type/GetType, dynamic, threads/tasks, Process, network, Environment (except NewLine), unsafe/extern. " +
                    "A forbidden member or a compile error is reported with its line before anything runs. " +
                    "'args' are passed to the script as 'args'. Printed output over 16 KB is cut and saved whole to 'output_file'. " +
                    "Pass either 'code' or 'path' (a .cs file in the saved scripts folder; script_files lists them with 'list_scripts' and reads one with 'get_script'). " +
                    "Add 'save_as' with 'code' to keep a script worth reusing: after a successful run the code is saved there (an existing file is replaced), and later runs pass it as 'path'.",
                Parameters = new ToolParameters
                {
                    Type = "object",
                    Properties = new Dictionary<string, ToolDetails>
                    {
                        ["code"] = new ToolDetails
                        {
                            Type = "string",
                            Description = "C# top-level statements; local functions, records and classes may follow the statements. Up to 100 000 characters."
                        },
                        ["path"] = new ToolDetails
                        {
                            Type = "string",
                            Description = "Instead of 'code': path of a saved .cs script inside the saved scripts folder configured in C# Scripts settings, such as 'count-errors.cs'; script_files lists what is there."
                        },
                        ["args"] = new ToolDetails
                        {
                            Type = "array",
                            Items = new ToolDetails { Type = "string" },
                            Description = "Optional strings passed to the script as 'args' (up to 32), so one saved script runs over different dates, folders or filters."
                        },
                        ["save_as"] = new ToolDetails
                        {
                            Type = "string",
                            Description = "Optional, with 'code' only: a .cs path inside the saved scripts folder, such as 'count-errors.cs'. The code is saved there only when the run succeeds; an existing file is updated."
                        }
                    },
                    Required = new List<string>()
                }
            };
        }
    }

    /// <summary>Answer of <c>run_csharp_script</c>.</summary>
    public sealed class RunCSharpScriptResponse
    {
        [JsonProperty("success")]
        public bool Success { get; set; }

        [JsonProperty("output", NullValueHandling = NullValueHandling.Ignore)]
        public string Output { get; set; }

        [JsonProperty("output_truncated", DefaultValueHandling = DefaultValueHandling.Ignore)]
        public bool OutputTruncated { get; set; }

        /// <summary>Set only when the output was cut: the whole output in scratch.</summary>
        [JsonProperty("output_file", NullValueHandling = NullValueHandling.Ignore)]
        public string OutputFile { get; set; }

        [JsonProperty("scratch_written", NullValueHandling = NullValueHandling.Ignore)]
        public List<string> ScratchWritten { get; set; }

        /// <summary>The <c>save_as</c> path the code was saved to after the run.</summary>
        [JsonProperty("saved_as", NullValueHandling = NullValueHandling.Ignore)]
        public string SavedAs { get; set; }

        /// <summary>"created" or "updated".</summary>
        [JsonProperty("saved", NullValueHandling = NullValueHandling.Ignore)]
        public string Saved { get; set; }

        /// <summary>The run succeeded but the code could not be saved.</summary>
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
