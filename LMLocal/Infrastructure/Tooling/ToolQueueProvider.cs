using System;
using System.Collections.Generic;
using System.Linq;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Application.SubAgents;
using LMLocal.Core.Common;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.SubAgents;
using LMLocal.Infrastructure.Tooling.BuiltInVs;
using LMLocal.Infrastructure.Tooling.Mcp.Abstractions;

namespace LMLocal.Infrastructure.Tooling
{
    /// <summary>
    /// Single source of truth for tool queue policy.
    /// </summary>
    internal class ToolQueueProvider : IToolQueueProvider
    {
        private readonly ISettingsManager _settingsManager;
        private readonly IBuiltInVsToolProvider _builtInTools;
        private readonly IMcpToolManager _mcpToolManager;
        private readonly ISubAgentsCatalog _subAgentsCatalog;
        private readonly ISubAgentsParallelPolicy _parallelPolicy;
        private readonly IWorkspaceContext _workspace;

        private const string ParallelHint = "Safe to call several times in parallel.";

        private readonly object _lock = new object();
        private SubAgentsConfig _cachedConfig;
        private string _cachedModeKey;
        private IReadOnlyList<ToolDefinition> _cachedMcp;
        private ToolQueue _cachedMainQueue;

        private const string TaskParam = "task";
        private const string TaskDescription = "The task to delegate to the agent. Provide all relevant context, such as file paths or symbol names, since the agent has no access to the conversation history.";
        private const string PipelineTaskDescription = "The task the pipeline must complete. Provide all relevant context, such as file paths or symbol names, since the pipeline has no access to the conversation history.";
        public ToolQueueProvider(
            ISettingsManager settingsManager,
            IBuiltInVsToolProvider builtInTools,
            IMcpToolManager mcpToolManager,
            ISubAgentsCatalog subAgentsCatalog,
            ISubAgentsParallelPolicy parallelPolicy,
            IWorkspaceContext workspace)
        {
            _settingsManager = settingsManager ?? throw new ArgumentNullException(nameof(settingsManager));
            _builtInTools = builtInTools ?? throw new ArgumentNullException(nameof(builtInTools));
            _mcpToolManager = mcpToolManager ?? throw new ArgumentNullException(nameof(mcpToolManager));
            _subAgentsCatalog = subAgentsCatalog ?? throw new ArgumentNullException(nameof(subAgentsCatalog));
            _parallelPolicy = parallelPolicy ?? throw new ArgumentNullException(nameof(parallelPolicy));
            _workspace = workspace ?? throw new ArgumentNullException(nameof(workspace));
        }

        /// <summary>
        /// The queue is cached per workspace kind; one built while the workspace was changing is returned but not cached. MCP tools are
        /// compared by definition, because a server may change a description or parameters and keep the name.
        /// </summary>
        public ToolQueue GetMainQueue()
        {
            var settings = _settingsManager.Current;
            if (settings == null)
                return ToolQueue.Main(new List<ToolDefinition>());

            var workspaceKind = _workspace.Current.Kind;
            var enableAiTools = settings.EnableAiTools;
            var enableSubAgents = settings.EnableSubAgents;
            var allowWrite = settings.EnableAiWriteTools;

            var builtIn = enableAiTools ? GetAvailableBuiltInTools(settings) : Array.Empty<ToolDefinition>();
            var mcp = _mcpToolManager.GetMcpToolDefinitions() ?? Array.Empty<ToolDefinition>();

            SubAgentsConfig config = null;
            if (enableSubAgents)
                config = _subAgentsCatalog.TryGetSnapshot();

            var modeKey = string.Join("|",
                workspaceKind.ToString(),
                enableAiTools ? "T" : "F",
                enableSubAgents ? "T" : "F",
                allowWrite ? "T" : "F",
                BuildNamesKey(builtIn));

            lock (_lock)
            {
                if (_cachedMainQueue != null &&
                    ReferenceEquals(_cachedConfig, config) &&
                    HasSameDefinitions(_cachedMcp, mcp) &&
                    string.Equals(_cachedModeKey, modeKey, StringComparison.Ordinal))
                {
                    return _cachedMainQueue;
                }
            }

            var definitions = new List<ToolDefinition>();
            if (enableSubAgents && config?.Agents != null)
            {
                definitions.AddRange(FilterOwnedBuiltIn(config, builtIn));
                definitions.AddRange(GetAgentTools(config, builtIn));
            }
            else
            {
                definitions.AddRange(builtIn);
            }

            if (enableSubAgents && config != null)
                definitions.AddRange(GetPipelineTools(config, builtIn));
            definitions.AddRange(mcp);

            var queue = ToolQueue.Main(definitions);

            if (_workspace.Current.Kind != workspaceKind)
                return queue;

            lock (_lock)
            {
                _cachedConfig = config;
                _cachedModeKey = modeKey;
                _cachedMcp = mcp;
                _cachedMainQueue = queue;
            }

            return queue;
        }

        public ToolQueue GetSubAgentQueue(SubAgentRunRequest request)
        {
            if (request == null)
                throw new ArgumentNullException(nameof(request));
            if (string.IsNullOrWhiteSpace(request.AgentName))
                throw new ArgumentException("AgentName is required.", nameof(request));

            var settings = _settingsManager.Current;
            var allowed = request.AllowedTools;
            var definitions = new List<ToolDefinition>();

            if (allowed != null && allowed.Count > 0)
            {
                var allowedNames = new HashSet<string>(
                    allowed.Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n.Trim()),
                    StringComparer.OrdinalIgnoreCase);

                var all = GetAvailableBuiltInTools(settings);
                foreach (var def in all)
                {
                    if (def == null || string.IsNullOrWhiteSpace(def.Name))
                        continue;

                    // A SubAgent cannot show a confirmation card, so a tool that waits for one is left out.
                    if (allowedNames.Contains(def.Name) && !_builtInTools.RequiresConfirmation(def.Name))
                        definitions.Add(def);
                }
            }

            return ToolQueue.ForSubAgent(request.AgentName, definitions);
        }

        /// <summary>
        /// Enabled built-in tools available in the current mode (read-only vs write).
        /// </summary>
        private IReadOnlyList<ToolDefinition> GetAvailableBuiltInTools(AppSettings settings)
        {
            var all = _builtInTools.GetAllToolDefinitions();
            if (all == null)
                return Array.Empty<ToolDefinition>();

            var allowWrite = settings?.EnableAiWriteTools ?? false;
            var result = new List<ToolDefinition>();
            foreach (var def in all)
            {
                if (def == null || string.IsNullOrWhiteSpace(def.Name))
                    continue;

                if (!allowWrite && _builtInTools.GetToolAccessLevel(def.Name) != ToolAccessLevel.ReadOnly)
                    continue;

                result.Add(def);
            }

            return result;
        }

        /// <summary>
        /// Built-in tools minus the ones owned by visible agents.
        /// </summary>
        private IReadOnlyList<ToolDefinition> FilterOwnedBuiltIn(
            SubAgentsConfig config,
            IReadOnlyList<ToolDefinition> builtIn)
        {
            var owned = GetOwnedToolNames(config, builtIn);
            return builtIn
                .Where(t => t != null && !owned.Contains(t.Name))
                .ToList();
        }

        /// <summary>
        /// Built-in tool names available in the current mode (already filtered by mode and per-tool enabled state).
        /// </summary>
        private static HashSet<string> BuildAvailableNames(IReadOnlyList<ToolDefinition> builtIn)
        {
            return new HashSet<string>(
                builtIn.Where(t => t != null && !string.IsNullOrWhiteSpace(t.Name)).Select(t => t.Name),
                StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>
        /// True when the agent is visible in the current mode: no resolvable tools at all, at least one allowed built-in tool works here,
        /// and every allowed built-in tool that works here is available (a tool the user switched off or the write mode hid still hides the agent).
        /// A tool that only does not work in the current workspace is left out of the agent's queue instead.
        /// </summary>
        private bool IsAgentVisible(SubAgentDefinition agent, HashSet<string> availableNames)
        {
            var allowed = agent.AllowedTools;
            if (allowed == null || allowed.Count == 0)
                return true;

            int known = 0;
            int supported = 0;

            foreach (var name in allowed)
            {
                if (string.IsNullOrWhiteSpace(name))
                    continue;

                var trimmed = name.Trim();

                if (!_builtInTools.ToolExists(trimmed))
                    continue;

                known++;

                if (!_builtInTools.IsSupportedInWorkspace(trimmed))
                    continue;

                supported++;

                if (!availableNames.Contains(trimmed))
                    return false;
            }

            return known == 0 || supported > 0;
        }

        /// <summary>
        /// Tool definitions of visible agents (reasoning-only or with every allowed tool available).
        /// </summary>
        private IReadOnlyList<ToolDefinition> GetAgentTools(
            SubAgentsConfig config,
            IReadOnlyList<ToolDefinition> builtIn)
        {
            var available = BuildAvailableNames(builtIn);

            var agents = new List<ToolDefinition>();
            foreach (var agent in config.Agents)
            {
                if (agent == null || !agent.Enabled || !agent.IsExposed || string.IsNullOrWhiteSpace(agent.Id))
                    continue;

                if (IsAgentVisible(agent, available))
                    agents.Add(GetToolDefinition(agent));
            }

            return agents;
        }

        /// <summary>
        /// Union of allowed tool names of all visible agents, minus the config's sharedTools.
        /// </summary>
        private IReadOnlyCollection<string> GetOwnedToolNames(
            SubAgentsConfig config,
            IReadOnlyList<ToolDefinition> builtIn)
        {
            var available = BuildAvailableNames(builtIn);

            var owned = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var agent in config.Agents)
            {
                if (agent == null || !agent.Enabled || string.IsNullOrWhiteSpace(agent.Id))
                    continue;

                var allowed = agent.AllowedTools;
                if (allowed == null || allowed.Count == 0)
                    continue;

                if (!IsAgentVisible(agent, available))
                    continue;

                foreach (var name in allowed)
                {
                    if (!string.IsNullOrWhiteSpace(name))
                        owned.Add(name.Trim());
                }
            }

            if (config.SharedTools != null)
            {
                foreach (var name in config.SharedTools)
                {
                    if (!string.IsNullOrWhiteSpace(name))
                        owned.Remove(name.Trim());
                }
            }

            return owned;
        }

        private ToolDefinition GetToolDefinition(SubAgentDefinition agent)
        {
            var description = agent.Description?.Trim() ?? string.Empty;

            if (_parallelPolicy.IsParallelEnabled(agent.Id))
                description = string.IsNullOrEmpty(description) ? ParallelHint : description + " " + ParallelHint;
            return new ToolDefinition
            {
                Name = agent.Id,
                Description = description,
                Parameters = new ToolParameters
                {
                    Type = "object",
                    Properties = new Dictionary<string, ToolDetails>
                    {
                        { TaskParam, new ToolDetails { Type = "string", Description = TaskDescription } }
                    },
                    Required = new List<string> { TaskParam }
                }
            };
        }

        /// <summary>
        /// Tool definitions of the pipelines available now: enabled, structurally correct, and every step agent
        /// existing, enabled and usable in the current mode.
        /// </summary>
        private IReadOnlyList<ToolDefinition> GetPipelineTools(
            SubAgentsConfig config,
            IReadOnlyList<ToolDefinition> builtIn)
        {
            if (config.Pipelines == null || config.Pipelines.Count == 0)
                return Array.Empty<ToolDefinition>();

            var available = BuildAvailableNames(builtIn);
            var builtInNames = GetBuiltInToolNames();

            var pipelines = new List<ToolDefinition>();
            foreach (var pipeline in config.Pipelines)
            {
                if (pipeline == null || !pipeline.IsEnabled || string.IsNullOrWhiteSpace(pipeline.Id))
                    continue;

                var reason = SubAgentPipelineAvailability.GetUnavailableReason(
                    pipeline,
                    config,
                    builtInNames,
                    agent => IsAgentVisible(agent, available),
                    agent => SubAgentToolAccess.HasOnlyReadOnlyTools(agent, _builtInTools));

                if (reason != null)
                {
                    InternalLogger.Info($"ToolQueueProvider: pipeline '{pipeline.Id.Trim()}' is unavailable: {reason}");
                    continue;
                }

                pipelines.Add(GetToolDefinition(pipeline));
            }

            return pipelines;
        }

        /// <summary>
        /// Every built-in tool name, whatever the current mode: pipeline ids share their namespace.
        /// </summary>
        private IReadOnlyCollection<string> GetBuiltInToolNames()
        {
            var all = _builtInTools.GetAllToolDefinitionsUnfiltered();
            if (all == null)
                return Array.Empty<string>();

            var names = new List<string>();
            foreach (var def in all)
            {
                if (def != null && !string.IsNullOrWhiteSpace(def.Name))
                    names.Add(def.Name.Trim());
            }

            return names;
        }

        private ToolDefinition GetToolDefinition(SubAgentPipelineDefinition pipeline)
        {
            var description = pipeline.Description?.Trim() ?? string.Empty;

            if (_parallelPolicy.IsParallelEnabled(pipeline.Id))
                description = string.IsNullOrEmpty(description) ? ParallelHint : description + " " + ParallelHint;

            return new ToolDefinition
            {
                Name = pipeline.Id.Trim(),
                Description = description,
                Parameters = new ToolParameters
                {
                    Type = "object",
                    Properties = new Dictionary<string, ToolDetails>
                    {
                        { TaskParam, new ToolDetails { Type = "string", Description = PipelineTaskDescription } }
                    },
                    Required = new List<string> { TaskParam }
                }
            };
        }

        private static bool HasSameDefinitions(IReadOnlyList<ToolDefinition> cached, IReadOnlyList<ToolDefinition> current)
        {
            return cached != null
                && cached.Count == current.Count
                && !cached.Where((definition, i) => !ReferenceEquals(definition, current[i])).Any();
        }

        private static string BuildNamesKey(IReadOnlyList<ToolDefinition> tools)
        {
            if (tools == null || tools.Count == 0)
                return string.Empty;

            return string.Join("|", tools.Select(t => t?.Name ?? string.Empty));
        }
    }
}
