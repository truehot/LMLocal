using System;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Scripting;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Implementations;

namespace LMLocal.Infrastructure.Tooling.Scripts
{
    /// <summary>
    /// Checks a <c>csharp_script</c> call before the card: its action, header and arguments are checked and the code compiled, so a script that
    /// cannot run goes back to the model without asking the user, and the card shows the code itself. The compilation is cached for the call.
    /// </summary>
    internal sealed class ScriptToolPreflight : IToolPreflight
    {
        private readonly IScriptsConfigManager _config;
        private readonly ScriptPreparer _preparer;
        private readonly IVsDependencies _vsDependencies;

        public ScriptToolPreflight(IScriptsConfigManager config, ScriptPreparer preparer, IVsDependencies vsDependencies)
        {
            _config = config ?? throw new ArgumentNullException(nameof(config));
            _preparer = preparer ?? throw new ArgumentNullException(nameof(preparer));
            _vsDependencies = vsDependencies ?? throw new ArgumentNullException(nameof(vsDependencies));
        }

        public async Task<ToolPreflightResult> CheckAsync(string toolName, string argumentsJson, CancellationToken cancellationToken)
        {
            if (!string.Equals(toolName, RunCSharpScript.Name, StringComparison.Ordinal))
                return null;

            ScriptsConfigFile config = await _config.GetAsync(cancellationToken).ConfigureAwait(false);
            if (!config.EnableScripts)
                return null;

            string solutionDirectory = _vsDependencies.IsSolutionOpen ? _vsDependencies.GetSolutionDirectory() : null;
            PreparedScript script = await Task.Run(() => _preparer.PrepareForApproval(argumentsJson, config, solutionDirectory), cancellationToken).ConfigureAwait(false);

            if (script.IsRunnable)
                return new ToolPreflightResult { Code = script.Code, CodeNote = DescribeSave(script) };

            RunCSharpScriptResponse response = script.ToFailureResponse();
            return new ToolPreflightResult
            {
                RejectedResult = response,
                RejectedMessage = (script.SaveOnly ? "Script not saved: " : "Script not run: ") + (response.ErrorMessage ?? "it cannot run"),
                Code = script.Code
            };
        }

        /// <summary>Whether a call that writes creates its file or replaces one, so the user sees a replacement before approving it.</summary>
        internal static string DescribeSave(PreparedScript script)
        {
            if (script.SaveAs == null)
                return null;

            return script.SaveAsExists
                ? $"Replaces the existing file '{script.SaveAs}'."
                : $"Creates the new file '{script.SaveAs}'.";
        }
    }
}
