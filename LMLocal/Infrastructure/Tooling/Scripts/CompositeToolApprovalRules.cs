using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Application.Tool;
using LMLocal.Infrastructure.Tooling.ConsoleCommands;

namespace LMLocal.Infrastructure.Tooling.Scripts
{
    /// <summary>
    /// The approval rules of every tool source: the first source that asks about a tool answers for it.
    /// </summary>
    internal sealed class CompositeToolApprovalRules : IToolApprovalRules
    {
        private readonly IReadOnlyList<IToolApprovalRules> _rules;
        private readonly ScriptToolApprovalRules _scriptRules;
        private readonly RunCommandApprovalRules _commandRules;
        private readonly IToolApprovalRules _mcpRules;

        public CompositeToolApprovalRules(IToolApprovalRules mcpRules, ScriptToolApprovalRules scriptRules, RunCommandApprovalRules commandRules)
        {
            _mcpRules = mcpRules ?? throw new ArgumentNullException(nameof(mcpRules));
            _scriptRules = scriptRules ?? throw new ArgumentNullException(nameof(scriptRules));
            _commandRules = commandRules ?? throw new ArgumentNullException(nameof(commandRules));
            _rules = new IToolApprovalRules[] { scriptRules, commandRules, mcpRules };
        }

        public async Task<ToolApprovalRequirement> GetRequirementAsync(string toolName, CancellationToken cancellationToken = default)
        {
            foreach (IToolApprovalRules rules in _rules)
            {
                ToolApprovalRequirement requirement = await rules.GetRequirementAsync(toolName, cancellationToken).ConfigureAwait(false);
                if (requirement != null && requirement.Required)
                    return requirement;
            }

            return ToolApprovalRequirement.NotRequired();
        }

        /// <summary>The source is told apart by the journal of its requirement; the server name does not do, because an MCP server may have any name.</summary>
        public Task SetAlwaysAllowAsync(ToolApprovalRequirement requirement, CancellationToken cancellationToken = default)
        {
            IToolApprovalRules owner = string.Equals(requirement.Journal, ToolApprovalJournals.Script, StringComparison.Ordinal)
                ? (IToolApprovalRules)_scriptRules
                : string.Equals(requirement.Journal, ToolApprovalJournals.Command, StringComparison.Ordinal)
                    ? _commandRules
                    : _mcpRules;

            return owner.SetAlwaysAllowAsync(requirement, cancellationToken);
        }
    }
}
