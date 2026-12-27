using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.Tooling.Abstractions;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Abstractions;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Python;
using LMLocal.Infrastructure.Tooling.ConsoleCommands;
using Newtonsoft.Json;

namespace LMLocal.Infrastructure.Tooling.BuiltInVs.Implementations
{
    /// <summary>
    /// Runs dotnet, npm or npx with the arguments of the call: no shell, at most 10 minutes and each output stream capped at 16 thousand characters.
    /// </summary>
    internal sealed class RunCommand : IBuiltInTool, IBuiltInToolAppliedTimeout, IBuiltInToolAvailability
    {
        internal const string Name = "run_command";

        /// <summary>Most characters kept from each of stdout and stderr.</summary>
        internal const int MaxStreamChars = 16 * 1024;

        /// <summary>Answer to a call made while the setting or the write/modify tools are off.</summary>
        internal const string SwitchedOffMessage = "Running commands is switched off in the Settings.";

        private const int CompletionErrorMaxChars = 160;

        private static readonly TimeSpan DefaultTimeout = TimeSpan.FromMinutes(10);

        private static readonly IReadOnlyDictionary<string, string> EnvironmentVariables = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            { "DOTNET_CLI_UI_LANGUAGE", "en" },
            { "NO_COLOR", "1" }
        };

        private readonly RunCommandPreparer _preparer;
        private readonly IToolProcessRunner _runner;
        private readonly IWorkspaceContext _workspace;
        private readonly ISettingsManager _settings;
        private readonly ISearchResultCache _searchCache;

        public RunCommand(
            RunCommandPreparer preparer,
            IToolProcessRunner runner,
            IWorkspaceContext workspace,
            ISettingsManager settings,
            ISearchResultCache searchCache = null)
        {
            _preparer = preparer ?? throw new ArgumentNullException(nameof(preparer));
            _runner = runner ?? throw new ArgumentNullException(nameof(runner));
            _workspace = workspace ?? throw new ArgumentNullException(nameof(workspace));
            _settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _searchCache = searchCache;
        }

        public string ToolName => Name;

        /// <summary>A command can change or delete any file, so the tool runs only with the write/modify tools on.</summary>
        public ToolAccessLevel AccessLevel => ToolAccessLevel.FullAccess;

        public WorkspaceSupport SupportedWorkspaces => WorkspaceSupport.SolutionOrFolder;

        public ToolExecutionLimits TimeoutLimits { get; } = new ToolExecutionLimits(DefaultTimeout);

        /// <summary>Offered only while the Commands setting is on.</summary>
        public bool IsAvailable => _settings.Current?.EnableRunCommand == true;

        /// <summary>A call may need a card; a SubAgent has none, so the tool is never given to it.</summary>
        public bool RequiresConfirmation => true;

        public Task<object> ExecuteAsync(Dictionary<string, object> parameters, CancellationToken cancellationToken = default)
            => ExecuteAsync(parameters, TimeoutLimits.DefaultTimeout, cancellationToken);

        public async Task<object> ExecuteAsync(Dictionary<string, object> parameters, TimeSpan appliedTimeout, CancellationToken cancellationToken)
        {
            if (_settings.Current?.EnableRunCommand != true)
                return Failure(SwitchedOffMessage);

            var workspace = _workspace.Current;
            PreparedCommand command = _preparer.Prepare(parameters, workspace.IsOpen ? workspace.RootDirectory : null);
            if (!command.IsValid)
                return Failure(command.Error);

            var stopwatch = Stopwatch.StartNew();
            try
            {
                ToolProcessResult result = await _runner
                    .RunExecutableAsync(command.ExecutablePath, command.ProcessArguments, command.WorkingDirectory, appliedTimeout, cancellationToken, MaxStreamChars, EnvironmentVariables)
                    .ConfigureAwait(false);
                stopwatch.Stop();

                if (result.Cancelled)
                    throw new OperationCanceledException("The command was cancelled.", cancellationToken);

                return new RunCommandResponse
                {
                    Success = !result.TimedOut && result.ExitCode == 0,
                    ExitCode = result.ExitCode,
                    Output = result.Combined,
                    OutputTruncated = result.OutputTruncated,
                    TimedOut = result.TimedOut,
                    DurationMs = stopwatch.ElapsedMilliseconds,
                    WorkingDirectory = command.WorkingDirectory
                };
            }
            finally
            {
                _searchCache?.Clear();
            }
        }

        private static RunCommandResponse Failure(string message)
        {
            return new RunCommandResponse { Success = false, ErrorMessage = message };
        }

        public string GetProcessingMessage(Dictionary<string, object> parameters)
        {
            string program = null;
            if (parameters != null && parameters.TryGetValue(RunCommandPreparer.ProgramParameter, out object value) && value != null && !(value is IEnumerable && !(value is string)))
                program = value.ToString();

            return string.IsNullOrWhiteSpace(program) ? "Running command... " : $"Running {program.Trim()}... ";
        }

        public string GetCompletionMessage(object result)
        {
            if (!(result is RunCommandResponse response))
                return "Finished.";

            if (response.TimedOut)
                return "Command timed out.";

            if (!string.IsNullOrEmpty(response.ErrorMessage))
                return "Failed: " + Shorten(response.ErrorMessage);

            return response.Success ? "Command finished." : $"Command exited with code {response.ExitCode}.";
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
                    "Runs a dotnet, npm or npx command and returns its exit code and output. Any command of these programs can be used, for example dotnet restore, dotnet format, npm install, npm uninstall, npm update, npm run build, npm test or npx eslint. " +
                    "There is no shell: '&&', '|', '>', environment variables and quoting inside an argument do not work; pass each argument as a separate element of 'args' and call the tool again for another step. " +
                    "A command runs with the user's Windows permissions and can change or delete any file the user can; the user may be asked to confirm the command and its folder before it runs. " +
                    "A command may run at most 10 minutes; do not start long-running processes such as 'npm run dev' or a watch mode.",
                Parameters = new ToolParameters
                {
                    Type = "object",
                    Properties = new Dictionary<string, ToolDetails>
                    {
                        [RunCommandPreparer.ProgramParameter] = new ToolDetails
                        {
                            Type = "string",
                            Description = "Required: 'dotnet', 'npm' or 'npx'."
                        },
                        [RunCommandPreparer.ArgsParameter] = new ToolDetails
                        {
                            Type = "array",
                            Items = new ToolDetails { Type = "string" },
                            Description = "Optional list of arguments, one string per argument, up to 64. Spaces and empty strings are passed as they are; omit it for a command without arguments."
                        },
                        [RunCommandPreparer.WorkingDirectoryParameter] = new ToolDetails
                        {
                            Type = "string",
                            Description = "Optional folder the command runs in. A relative path is counted from the root of the open solution or folder; an absolute path may be anywhere on disk. The folder must exist. Defaults to the root of the open solution or folder."
                        }
                    },
                    Required = new List<string> { RunCommandPreparer.ProgramParameter }
                }
            };
        }
    }

    /// <summary>Answer of <c>run_command</c>.</summary>
    public sealed class RunCommandResponse
    {
        [JsonProperty("success")]
        public bool Success { get; set; }

        /// <summary>Exit code of the process; null when the command was not started.</summary>
        [JsonProperty("exit_code", NullValueHandling = NullValueHandling.Ignore)]
        public int? ExitCode { get; set; }

        [JsonProperty("output", NullValueHandling = NullValueHandling.Ignore)]
        public string Output { get; set; }

        [JsonProperty("output_truncated", DefaultValueHandling = DefaultValueHandling.Ignore)]
        public bool OutputTruncated { get; set; }

        [JsonProperty("timed_out", DefaultValueHandling = DefaultValueHandling.Ignore)]
        public bool TimedOut { get; set; }

        [JsonProperty("duration_ms", DefaultValueHandling = DefaultValueHandling.Ignore)]
        public long DurationMs { get; set; }

        [JsonProperty("working_directory", NullValueHandling = NullValueHandling.Ignore)]
        public string WorkingDirectory { get; set; }

        [JsonProperty("error_message", NullValueHandling = NullValueHandling.Ignore)]
        public string ErrorMessage { get; set; }
    }
}
