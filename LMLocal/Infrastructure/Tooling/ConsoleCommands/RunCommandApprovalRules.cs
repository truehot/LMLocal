using System;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Application.Tool;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Implementations;

namespace LMLocal.Infrastructure.Tooling.ConsoleCommands
{
    /// <summary>
    /// Approval rules of <c>run_command</c>: the Commands setting decides between a card on every call and no cards at all; a session permission covers the same command in the same folder only.
    /// </summary>
    internal sealed class RunCommandApprovalRules : IToolApprovalRules
    {
        /// <summary>Name the card and the journal show as the source of the call.</summary>
        internal const string ServerName = "Commands";

        private readonly ISettingsManager _settings;

        public RunCommandApprovalRules(ISettingsManager settings)
        {
            _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        }

        /// <summary>The name is compared without case, as the tool router does, so no spelling of it skips the card; with the built-in tools off the name can only belong to an MCP tool.</summary>
        public Task<ToolApprovalRequirement> GetRequirementAsync(string toolName, CancellationToken cancellationToken = default)
        {
            if (!string.Equals(toolName, RunCommand.Name, StringComparison.OrdinalIgnoreCase) || _settings.Current?.EnableAiTools == false)
                return Task.FromResult(ToolApprovalRequirement.NotRequired());

            return Task.FromResult(new ToolApprovalRequirement
            {
                Required = true,
                ServerName = ServerName,
                ToolName = RunCommand.Name,
                Mode = NormalizeMode(_settings.Current?.RunCommandApprovalMode),
                AllowedByConfig = false,
                ExactCallOnly = true,
                Journal = ToolApprovalJournals.Command
            });
        }

        /// <summary>"allow" stays as it is; anything else, including a missing value, asks every time.</summary>
        internal static string NormalizeMode(string mode)
        {
            return string.Equals((mode ?? string.Empty).Trim(), ToolApprovalModes.Allow, StringComparison.OrdinalIgnoreCase)
                ? ToolApprovalModes.Allow
                : ToolApprovalModes.Ask;
        }

        /// <summary>Nothing is stored: a command permission lasts for the chat session only, and only the setting allows every call.</summary>
        public Task SetAlwaysAllowAsync(ToolApprovalRequirement requirement, CancellationToken cancellationToken = default)
        {
            return Task.CompletedTask;
        }
    }
}
