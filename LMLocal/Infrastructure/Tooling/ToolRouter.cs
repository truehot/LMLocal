using LMLocal.Core.Models;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Application.SubAgents;
using LMLocal.Application.Tool;
using LMLocal.Application.Usage;
using LMLocal.Core.Common;
using LMLocal.Infrastructure.SubAgents;
using LMLocal.Infrastructure.Tooling.BuiltInVs;
using LMLocal.Infrastructure.Tooling.Mcp;
using LMLocal.Infrastructure.Tooling.Mcp.Abstractions;

namespace LMLocal.Infrastructure.Tooling
{
    /// <summary>
    /// Dumb execution router over the tool sources: given a tool name it dispatches to the right source (built-in VS tools, MCP, SubAgents).
    /// </summary>
    internal class ToolRouter : IToolRouter
    {
        private readonly IBuiltInVsToolProvider _builtInToolProvider;
        private readonly IMcpToolManager _mcpToolManager;
        private readonly ISettingsManager _settingsManager;
        private readonly ISubAgentsToolSource _subAgentsToolSource;

        public ToolRouter(
            IBuiltInVsToolProvider builtInVsToolProvider,
            IMcpToolManager mcpToolManager,
            ISettingsManager settingsManager,
            ISubAgentsToolSource subAgentsToolSource)
        {
            _builtInToolProvider = builtInVsToolProvider ?? throw new ArgumentNullException(nameof(builtInVsToolProvider));
            _mcpToolManager = mcpToolManager ?? throw new ArgumentNullException(nameof(mcpToolManager));
            _settingsManager = settingsManager ?? throw new ArgumentNullException(nameof(settingsManager));
            _subAgentsToolSource = subAgentsToolSource ?? throw new ArgumentNullException(nameof(subAgentsToolSource));
        }

        /// <summary>
        /// Checks if built-in tools are enabled (at least read-only).
        /// </summary>
        private bool AreBuiltInToolsEnabled => _settingsManager?.Current?.EnableAiTools ?? true;

        /// <summary>
        /// Checks if write tools are enabled (full access).
        /// </summary>
        private bool AreWriteToolsEnabled => _settingsManager?.Current?.EnableAiWriteTools ?? false;

        private bool IsBuiltInToolAccessAllowed(string toolName)
        {
            var accessLevel = _builtInToolProvider.GetToolAccessLevel(toolName);
            return accessLevel == ToolAccessLevel.ReadOnly || AreWriteToolsEnabled;
        }

        public bool ToolExists(string toolName)
        {
            if (string.IsNullOrEmpty(toolName))
                return false;

            if (AreBuiltInToolsEnabled && _builtInToolProvider.ToolExists(toolName))
                return IsBuiltInToolAccessAllowed(toolName);

            if (_mcpToolManager.ToolExists(toolName))
                return true;

            return _subAgentsToolSource.ToolExists(toolName);
        }

        /// <summary>
        /// Why a call did not run: the workspace reason of a built-in tool, or the name an MCP tool of that server name is called by now.
        /// </summary>
        public string GetUnavailableReason(string toolName)
        {
            if (string.IsNullOrEmpty(toolName))
                return null;

            if (!AreBuiltInToolsEnabled || !_builtInToolProvider.ToolExists(toolName))
                return GetMcpNameHint(toolName);

            return _builtInToolProvider.GetUnsupportedWorkspaceReason(toolName);
        }

        public async Task<object> ExecuteAsync(
            string toolName,
            Dictionary<string, object> parameters,
            CancellationToken cancellationToken,
            IProgress<ToolActivityEvent> progress = null,
            ToolExecutionBudget budget = null,
            UsageCallContext context = null)
        {
            if (string.IsNullOrEmpty(toolName))
                throw new ArgumentException("Tool name cannot be empty.", nameof(toolName));
            if (parameters == null)
                throw new ArgumentNullException(nameof(parameters));

            if (AreBuiltInToolsEnabled && _builtInToolProvider.ToolExists(toolName))
            {
                if (!IsBuiltInToolAccessAllowed(toolName))
                    throw new ArgumentException($"Tool '{toolName}' requires write access (EnableAiWriteTools).", nameof(toolName));

                return await _builtInToolProvider.ExecuteAsync(toolName, parameters, cancellationToken, budget, progress).ConfigureAwait(false);
            }

            if (_mcpToolManager.ToolExists(toolName))
            {
                var mcpTool = _mcpToolManager.GetTool(toolName);
                return await mcpTool.ExecuteAsync(parameters, cancellationToken).ConfigureAwait(false);
            }

            if (_subAgentsToolSource.ToolExists(toolName))
            {
                return await _subAgentsToolSource.ExecuteAsync(toolName, parameters, cancellationToken, progress, context).ConfigureAwait(false);
            }

            throw new ArgumentException($"Unknown tool: '{toolName}'.", nameof(toolName));
        }

        public string GetToolLabel(string toolName)
        {
            if (!string.IsNullOrEmpty(toolName)
                && !(AreBuiltInToolsEnabled && _builtInToolProvider.ToolExists(toolName))
                && _mcpToolManager.TryGetTool(toolName, out McpDynamicTool mcpTool))
                return $"'{mcpTool.ServerToolName}' ({mcpTool.GetServerId()})";

            return $"'{toolName}'";
        }

        public string GetProcessingMessage(string toolName, Dictionary<string, object> parameters)
        {
            if (string.IsNullOrEmpty(toolName))
                return "Processing...";

            if (AreBuiltInToolsEnabled && _builtInToolProvider.ToolExists(toolName))
                return _builtInToolProvider.GetProcessingMessage(toolName, parameters);

            if (IsSubAgentTool(toolName))
                return $"Running {_subAgentsToolSource.GetDisplayName(toolName)}...";

            return $"Executing tool {GetToolLabel(toolName)}...";
        }

        public string GetCompletionMessage(string toolName, object result)
        {
            if (string.IsNullOrEmpty(toolName))
                return "Execution completed.";

            if (AreBuiltInToolsEnabled && _builtInToolProvider.ToolExists(toolName))
                return _builtInToolProvider.GetCompletionMessage(toolName, result);

            if (IsSubAgentTool(toolName))
                return GetSubAgentCompletionMessage(toolName, result);

            return $"Tool {GetToolLabel(toolName)} execution completed.";
        }

        public TimeSpan? GetToolTimeout(string toolName)
        {
            if (string.IsNullOrEmpty(toolName))
                return null;

            if (AreBuiltInToolsEnabled && _builtInToolProvider.ToolExists(toolName))
                return _builtInToolProvider.GetToolTimeout(toolName);

            if (_mcpToolManager.ToolExists(toolName))
                return null;

            if (_subAgentsToolSource.ToolExists(toolName))
                return _subAgentsToolSource.GetToolTimeout(toolName);

            return null;
        }

        /// <summary>
        /// Tells the model the name of the MCP tool it called by the server's own tool name, or by a model name the tool had
        /// before a tool of that server differing only in case appeared or went away, and the names of all servers that answer.
        /// </summary>
        private string GetMcpNameHint(string toolName)
        {
            IReadOnlyList<McpDynamicTool> tools = _mcpToolManager.FindByFormerName(toolName);
            if (tools == null || tools.Count == 0)
                return null;

            if (tools.Count == 1)
                return $"Tool '{toolName}' is now named '{tools[0].ToolName}'. Call it by that name.";

            var names = new List<string>();
            foreach (McpDynamicTool tool in tools)
                names.Add("'" + tool.ToolName + "'");

            return $"Tool '{toolName}' has several MCP tools: {string.Join(", ", names)}. Call it by one of those names.";
        }

        /// <summary>An MCP tool of the same name runs first, so the messages follow the same order.</summary>
        private bool IsSubAgentTool(string toolName)
        {
            return !_mcpToolManager.ToolExists(toolName) && _subAgentsToolSource.ToolExists(toolName);
        }

        private string GetSubAgentCompletionMessage(string toolName, object result)
        {
            var displayName = _subAgentsToolSource.GetDisplayName(toolName);

            if (result is SubAgentsRunResponse response)
            {
                if (response.Success)
                {
                    var metrics = new List<string>();

                    var resultTokens = ToolResultTokenEstimator.EstimateResult(response.Content);
                    if (resultTokens > 0)
                        metrics.Add($"{ReadableFormatter.FormatTokens(resultTokens)} result");

                    var speed = ReadableFormatter.FormatTokensPerSecond(response.TokensPerSecond);
                    if (speed != null)
                        metrics.Add($"{speed} t/s");

                    metrics.Add(ReadableFormatter.FormatDuration(response.DurationMs));

                    return $"Done ({response.Rounds} steps) • {string.Join(" · ", metrics)}";
                }

                return !string.IsNullOrWhiteSpace(response.Error)
                    ? $"Error: {ReadableFormatter.Truncate(response.Error)}"
                    : "Failed";
            }

            return $"{displayName} complete";
        }
    }
}
