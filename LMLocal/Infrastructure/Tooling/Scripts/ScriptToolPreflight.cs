using System;
using System.Collections.Generic;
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
        private readonly IWorkspaceContext _workspace;

        public ScriptToolPreflight(IScriptsConfigManager config, ScriptPreparer preparer, IWorkspaceContext workspace)
        {
            _config = config ?? throw new ArgumentNullException(nameof(config));
            _preparer = preparer ?? throw new ArgumentNullException(nameof(preparer));
            _workspace = workspace ?? throw new ArgumentNullException(nameof(workspace));
        }

        public async Task<ToolPreflightResult> CheckAsync(string toolName, string argumentsJson, CancellationToken cancellationToken)
        {
            if (!string.Equals(toolName, RunCSharpScript.Name, StringComparison.OrdinalIgnoreCase))
                return null;

            ScriptsConfigFile config = await _config.GetAsync(cancellationToken).ConfigureAwait(false);
            if (!config.EnableScripts)
                return null;

            var workspace = _workspace.Current;
            string solutionDirectory = workspace.IsOpen ? workspace.RootDirectory : null;
            PreparedScript script = await Task.Run(() => _preparer.PrepareForApproval(argumentsJson, config, solutionDirectory), cancellationToken).ConfigureAwait(false);

            if (script.IsRunnable)
                return new ToolPreflightResult { Code = script.Code, CodeNote = DescribeNote(script, config) };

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

        /// <summary>The note under the code: that the script may send data to the script model when model calls are on, and what the save does.</summary>
        internal static string DescribeNote(PreparedScript script, ScriptsConfigFile config)
        {
            var lines = new List<string>();

            string model = DescribeModel(config);
            if (model != null)
                lines.Add(model);

            string save = DescribeSave(script);
            if (save != null)
                lines.Add(save);

            return lines.Count == 0 ? null : string.Join("\n", lines);
        }

        /// <summary>Where a script with <c>Llm.Ask</c> may send the data it read; null while model calls are off or the connection is incomplete.</summary>
        internal static string DescribeModel(ScriptsConfigFile config)
        {
            if (config?.EnableModelCalls != true || config.Model == null)
                return null;

            string model = (config.Model.ModelId ?? string.Empty).Trim();
            string address = (config.Model.BaseUrl ?? string.Empty).Trim();

            if (model.Length == 0 || address.Length == 0)
                return null;

            return $"Can send data to {model} at {address}.";
        }
    }
}
