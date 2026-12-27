using System;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Application.Tool;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Implementations;

namespace LMLocal.Infrastructure.Tooling.Scripts
{
    /// <summary>
    /// Approval rules of <c>csharp_script</c>: the mode of <c>scripts.json</c> decides; "always allow" switches the mode to allow.
    /// </summary>
    internal sealed class ScriptToolApprovalRules : IToolApprovalRules
    {
        /// <summary>Name the card and the journal show as the source of the call.</summary>
        internal const string ServerName = "C# scripts";

        private readonly IScriptsConfigManager _config;

        public ScriptToolApprovalRules(IScriptsConfigManager config)
        {
            _config = config ?? throw new ArgumentNullException(nameof(config));
        }

        /// <summary>The name is compared without case, as the tool router does, so no spelling of it skips the card.</summary>
        public async Task<ToolApprovalRequirement> GetRequirementAsync(string toolName, CancellationToken cancellationToken = default)
        {
            if (!string.Equals(toolName, RunCSharpScript.Name, StringComparison.OrdinalIgnoreCase))
                return ToolApprovalRequirement.NotRequired();

            ScriptsConfigFile config = await _config.GetAsync(cancellationToken).ConfigureAwait(false);

            return new ToolApprovalRequirement
            {
                Required = true,
                ServerName = ServerName,
                ToolName = RunCSharpScript.Name,
                Mode = config.ApprovalMode ?? ToolApprovalModes.Ask,
                AllowedByConfig = false,
                Journal = ToolApprovalJournals.Script
            };
        }

        public Task SetAlwaysAllowAsync(ToolApprovalRequirement requirement, CancellationToken cancellationToken = default)
        {
            return _config.SetApprovalModeAsync(ToolApprovalModes.Allow, cancellationToken);
        }
    }
}
