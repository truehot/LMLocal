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
    /// Approval rules of <c>run_csharp_script</c>: the mode of <c>scripts.json</c> decides; "always allow" switches the mode to allow.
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

        public async Task<ToolApprovalRequirement> GetRequirementAsync(string toolName, CancellationToken cancellationToken = default)
        {
            if (!string.Equals(toolName, RunCSharpScript.Name, StringComparison.Ordinal))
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

        public Task SetAlwaysAllowAsync(string serverName, string toolName, CancellationToken cancellationToken = default)
        {
            return _config.SetApprovalModeAsync(ToolApprovalModes.Allow, cancellationToken);
        }
    }
}
