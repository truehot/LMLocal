using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Application.Tool;

namespace LMLocal.Infrastructure.Tooling.Scripts
{
    /// <summary>
    /// The approval rules of every tool source: the first source that asks about a tool answers for it.
    /// </summary>
    internal sealed class CompositeToolApprovalRules : IToolApprovalRules
    {
        private readonly IReadOnlyList<IToolApprovalRules> _rules;
        private readonly ScriptToolApprovalRules _scriptRules;

        public CompositeToolApprovalRules(IToolApprovalRules mcpRules, ScriptToolApprovalRules scriptRules)
        {
            if (mcpRules == null) throw new ArgumentNullException(nameof(mcpRules));
            _scriptRules = scriptRules ?? throw new ArgumentNullException(nameof(scriptRules));
            _rules = new IToolApprovalRules[] { scriptRules, mcpRules };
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

        /// <summary>The source is told apart by the server name its own requirement carried.</summary>
        public Task SetAlwaysAllowAsync(string serverName, string toolName, CancellationToken cancellationToken = default)
        {
            IToolApprovalRules owner = string.Equals(serverName, ScriptToolApprovalRules.ServerName, StringComparison.Ordinal)
                ? _scriptRules
                : _rules[1];

            return owner.SetAlwaysAllowAsync(serverName, toolName, cancellationToken);
        }
    }
}
