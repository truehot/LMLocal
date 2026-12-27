using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Implementations;
using Newtonsoft.Json;

namespace LMLocal.Infrastructure.Tooling.ConsoleCommands
{
    /// <summary>
    /// Checks a <c>run_command</c> call before the card: an invalid call goes back to the model without asking the user, and a valid one shows its command line, folder and note on the card.
    /// </summary>
    internal sealed class RunCommandPreflight : IToolPreflight
    {
        private readonly ISettingsManager _settings;
        private readonly IWorkspaceContext _workspace;
        private readonly RunCommandPreparer _preparer;

        public RunCommandPreflight(ISettingsManager settings, IWorkspaceContext workspace, RunCommandPreparer preparer)
        {
            _settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _workspace = workspace ?? throw new ArgumentNullException(nameof(workspace));
            _preparer = preparer ?? throw new ArgumentNullException(nameof(preparer));
        }

        /// <summary>A call made while commands are switched off is refused here, so the user never sees a card for it.</summary>
        public Task<ToolPreflightResult> CheckAsync(string toolName, string argumentsJson, CancellationToken cancellationToken)
        {
            if (!string.Equals(toolName, RunCommand.Name, StringComparison.OrdinalIgnoreCase))
                return Task.FromResult<ToolPreflightResult>(null);

            var settings = _settings.Current;
            if (settings?.EnableAiTools == false)
                return Task.FromResult<ToolPreflightResult>(null);

            if (settings?.EnableRunCommand != true || !settings.EnableAiWriteTools)
                return Task.FromResult(Reject(RunCommand.SwitchedOffMessage, null));

            var workspace = _workspace.Current;
            PreparedCommand command = _preparer.PrepareFromJson(argumentsJson, workspace.IsOpen ? workspace.RootDirectory : null);

            if (!command.IsValid)
                return Task.FromResult(Reject(command.Error, command.DisplayCommand));

            return Task.FromResult(new ToolPreflightResult
            {
                Code = command.DisplayCommand,
                CodeNote = DescribeNote(command),
                ApprovedArgumentsJson = BuildApprovedArguments(command)
            });
        }

        /// <summary>The same call with the full path of its folder, so a solution opened while the card waits does not move the command to another folder.</summary>
        private static string BuildApprovedArguments(PreparedCommand command)
        {
            return JsonConvert.SerializeObject(new Dictionary<string, object>
            {
                [RunCommandPreparer.ProgramParameter] = command.Program,
                [RunCommandPreparer.ArgsParameter] = command.Arguments,
                [RunCommandPreparer.WorkingDirectoryParameter] = command.WorkingDirectory
            });
        }

        private static ToolPreflightResult Reject(string error, string displayCommand)
        {
            return new ToolPreflightResult
            {
                RejectedResult = new RunCommandResponse { Success = false, ErrorMessage = error },
                RejectedMessage = "Command not run: " + error,
                Code = displayCommand
            };
        }

        /// <summary>The folder the command runs in, with the note of the program under it when it has one.</summary>
        internal static string DescribeNote(PreparedCommand command)
        {
            string folder = "Folder: " + RunCommandPreparer.MakeVisible(command.WorkingDirectory);
            return string.IsNullOrEmpty(command.Note) ? folder : folder + "\n" + command.Note;
        }
    }
}
