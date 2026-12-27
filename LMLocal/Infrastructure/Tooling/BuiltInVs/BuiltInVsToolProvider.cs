using LMLocal.Core.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Application.Tool;
using LMLocal.Core.Common;
using LMLocal.Infrastructure.Tooling.Abstractions;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Abstractions;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common;
using Microsoft.VisualStudio.Threading;

namespace LMLocal.Infrastructure.Tooling.BuiltInVs
{

    /// <summary>
    /// Interface for built-in VS tool provider.
    /// </summary>
    public interface IBuiltInVsToolProvider
    {
        /// <summary>
        /// Returns all registered tool definitions for the LLM (filtered by enabled status).
        /// </summary>
        IReadOnlyList<ToolDefinition> GetAllToolDefinitions();

        /// <summary>
        /// Returns all registered tool definitions including disabled ones (for UI configuration).
        /// </summary>
        IReadOnlyList<ToolDefinition> GetAllToolDefinitionsUnfiltered();

        /// <summary>
        /// Returns the access level of a tool by its name. Throws if the tool is not found.
        /// </summary>
        ToolAccessLevel GetToolAccessLevel(string toolName);

        /// <summary>
        /// Checks whether a tool with the specified name is registered.
        /// </summary>
        bool ToolExists(string toolName);

        /// <summary>
        /// Resolves a tool by its name.
        /// </summary>
        ITool GetTool(string toolName);

        /// <summary>
        /// Executes a tool with the given parameters from LLM response.
        /// </summary>
        Task<object> ExecuteAsync(string toolName, Dictionary<string, object> parameters, CancellationToken cancellationToken, ToolExecutionBudget budget = null, IProgress<ToolActivityEvent> progress = null);

        /// <summary>
        /// Gets processing message for a tool based on its parameters.
        /// </summary>
        string GetProcessingMessage(string toolName, Dictionary<string, object> parameters);

        /// <summary>
        /// Gets completion message for a tool based on its execution result.
        /// </summary>
        string GetCompletionMessage(string toolName, object result);

        /// <summary>
        /// Returns the external watchdog duration for a built-in tool, or null when the tool declares no ceiling.
        /// </summary>
        TimeSpan? GetToolTimeout(string toolName);

        /// <summary>
        /// True when a call of the tool needs a confirmation card; a SubAgent has no card, so such a tool is not given to it.
        /// </summary>
        bool RequiresConfirmation(string toolName);

        /// <summary>
        /// True when the tool works in the current workspace; a tool that the user switched off or that the write mode hides is still supported.
        /// </summary>
        bool IsSupportedInWorkspace(string toolName);

        /// <summary>
        /// Why the tool does not work in the current workspace, for the model; null when it works there or is unknown.
        /// </summary>
        string GetUnsupportedWorkspaceReason(string toolName);
    }

    /// <summary>
    /// Provider for Visual Studio built-in tools.
    /// </summary>
    internal class BuiltInVsToolProvider : IBuiltInVsToolProvider
    {
        private readonly IReadOnlyList<ToolDefinition> _allToolDefinitions;
        private readonly Dictionary<string, IBuiltInTool> _toolsByName;
        private readonly IToolsConfigManager _toolsConfigManager;
        private readonly ISearchResultCache _searchCache;
        private readonly IToolFileOpener _toolFileOpener;
        private readonly IWorkspaceContext _workspace;

        public BuiltInVsToolProvider(
            IEnumerable<IBuiltInTool> tools,
            IToolsConfigManager toolsConfigManager,
            ISearchResultCache searchCache,
            IToolFileOpener toolFileOpener,
            IWorkspaceContext workspace)
        {
            var toolsList = tools?.ToList() ?? throw new ArgumentNullException(nameof(tools));
            if (toolsList.Count == 0)
                throw new ArgumentException("At least one tool must be provided.", nameof(tools));

            _toolsConfigManager = toolsConfigManager ?? throw new ArgumentNullException(nameof(toolsConfigManager));
            _searchCache = searchCache ?? throw new ArgumentNullException(nameof(searchCache));
            _toolFileOpener = toolFileOpener ?? throw new ArgumentNullException(nameof(toolFileOpener));
            _workspace = workspace ?? throw new ArgumentNullException(nameof(workspace));
            _toolsByName = new Dictionary<string, IBuiltInTool>(StringComparer.OrdinalIgnoreCase);
            var definitions = new List<ToolDefinition>();

            foreach (var tool in toolsList)
            {
                _toolsByName[tool.ToolName] = tool;
                definitions.Add(tool.GetToolInfo());
            }

            _allToolDefinitions = definitions.AsReadOnly();
        }

        /// <summary>
        /// Checks if a tool is enabled based on cached configuration.
        /// </summary>
        private bool IsToolEnabled(string toolName)
        {
            if (string.IsNullOrEmpty(toolName))
                return false;

            // A tool that cannot run right now (scripts switched off, sandbox unavailable) is not offered at all.
            if (_toolsByName.TryGetValue(toolName, out IBuiltInTool tool))
            {
                if (tool is IBuiltInToolAvailability availability && !availability.IsAvailable)
                    return false;

                if (!tool.SupportedWorkspaces.Supports(_workspace.Current.Kind))
                    return false;
            }

            try
            {
                var config = _toolsConfigManager.Current;
                if (config?.Tools == null || config.Tools.Count == 0)
                    return true;

                var toolConfig = config.Tools.FirstOrDefault(t => t.Id == toolName);
                if (toolConfig == null)
                    return true;

                return toolConfig.Enabled;
            }
            catch (InvalidOperationException ex)
            {
                InternalLogger.Warn($"Failed to get tool configuration for '{toolName}'. Defaulting to disabled", ex);
                return false;
            }
        }

        public IReadOnlyList<ToolDefinition> GetAllToolDefinitions()
        {
            return _allToolDefinitions
                .Where(t => IsToolEnabled(t.Name))
                .ToList()
                .AsReadOnly();
        }

        public IReadOnlyList<ToolDefinition> GetAllToolDefinitionsUnfiltered()
        {
            return _allToolDefinitions;
        }

        public bool IsSupportedInWorkspace(string toolName)
        {
            if (string.IsNullOrEmpty(toolName) || !_toolsByName.TryGetValue(toolName, out IBuiltInTool tool))
                return false;

            return tool.SupportedWorkspaces.Supports(_workspace.Current.Kind);
        }

        public string GetUnsupportedWorkspaceReason(string toolName)
        {
            if (string.IsNullOrEmpty(toolName) || !_toolsByName.TryGetValue(toolName, out IBuiltInTool tool))
                return null;

            var kind = _workspace.Current.Kind;
            return tool.SupportedWorkspaces.Supports(kind) ? null : DescribeUnsupportedWorkspace(toolName, tool.SupportedWorkspaces, kind);
        }

        public bool ToolExists(string toolName)
        {
            if (string.IsNullOrEmpty(toolName))
                return false;

            return _toolsByName.ContainsKey(toolName);
        }

        public ITool GetTool(string toolName)
        {
            if (string.IsNullOrEmpty(toolName))
                throw new ArgumentException("Tool name cannot be empty.", nameof(toolName));

            if (_toolsByName.TryGetValue(toolName, out var tool))
                return tool;

            throw new ArgumentException($"Unknown tool: '{toolName}'", nameof(toolName));
        }

        public ToolAccessLevel GetToolAccessLevel(string toolName)
        {
            if (string.IsNullOrEmpty(toolName))
                throw new ArgumentException("Tool name cannot be empty.", nameof(toolName));

            if (_toolsByName.TryGetValue(toolName, out var tool))
                return tool.AccessLevel;

            throw new ArgumentException($"Unknown tool: '{toolName}'", nameof(toolName));
        }

        /// <summary>Starts every tool on a background thread; a tool switches to the UI thread only for its Visual Studio calls.</summary>
        public async Task<object> ExecuteAsync(string toolName, Dictionary<string, object> parameters, CancellationToken cancellationToken, ToolExecutionBudget budget = null, IProgress<ToolActivityEvent> progress = null)
        {
            if (string.IsNullOrEmpty(toolName))
                throw new ArgumentException("Tool name cannot be empty.", nameof(toolName));

            if (!_toolsByName.TryGetValue(toolName, out var tool))
                throw new ArgumentException($"Unknown tool: '{toolName}'", nameof(toolName));

            string unsupported = GetUnsupportedWorkspaceReason(toolName);
            if (unsupported != null)
                throw new InvalidOperationException(unsupported);

            var limits = (tool as IBuiltInToolTimeoutLimits)?.TimeoutLimits;
            var applied = ResolveAppliedOrThrow(toolName, limits, budget);
            LogTimeout(toolName, limits, budget, applied);

            await TaskScheduler.Default;

            object result;
            if (applied.HasValue && tool is IBuiltInToolProgress progressAware)
            {
                result = await progressAware
                    .ExecuteAsync(parameters ?? new Dictionary<string, object>(), applied.Value, cancellationToken, progress)
                    .ConfigureAwait(false);
            }
            else if (applied.HasValue && tool is IBuiltInToolAppliedTimeout budgetAware)
            {
                result = await budgetAware
                    .ExecuteAsync(parameters ?? new Dictionary<string, object>(), applied.Value, cancellationToken)
                    .ConfigureAwait(false);
            }
            else
            {
                result = await tool.ExecuteAsync(parameters ?? new Dictionary<string, object>(), cancellationToken).ConfigureAwait(false);
            }

            if (tool.AccessLevel == ToolAccessLevel.FullAccess)
            {
                _searchCache.Clear();
                await _toolFileOpener.TryOpenEditedFileAsync(toolName, result).ConfigureAwait(false);
            }

            return result;
        }

        /// <summary>
        /// Resolves how long the tool may run: <c>min(Default, Available − Grace)</c>; a spent budget throws
        /// <see cref="ToolBudgetExhaustedException"/> and the tool is not started.
        /// </summary>
        private static TimeSpan? ResolveAppliedOrThrow(string toolName, ToolExecutionLimits limits, ToolExecutionBudget budget)
        {
            if (limits == null)
                return null;

            if (ToolTimeoutPolicy.IsBudgetExhausted(limits, budget?.Available))
            {
                int left = Math.Max(0, ToolTimeoutPolicy.ToWholeSeconds(
                    ToolTimeoutPolicy.EffectiveAvailable(limits, budget.Available)));
                throw new ToolBudgetExhaustedException(
                    $"Tool '{toolName}' was not started: agent budget exhausted ({left} s left). Answer with what you have.");
            }

            return ToolTimeoutPolicy.ResolveApplied(limits, budget?.Available);
        }

        /// <summary>
        /// One line per long-running tool start: <c>requested/default/max</c> were four numbers nobody could join after
        /// the fact, so the applied and external values are logged together with the input they came from.
        /// </summary>
        private static void LogTimeout(string toolName, ToolExecutionLimits limits, ToolExecutionBudget budget, TimeSpan? applied)
        {
            if (limits == null)
                return;

            InternalLogger.Info(
                $"tool={toolName} default={FormatSeconds(limits.DefaultTimeout)} available={FormatSeconds(budget?.Available)} "
                + $"applied={FormatSeconds(applied)} external={FormatSeconds(ToolTimeoutPolicy.ResolveExternal(limits))}");
        }

        private static string FormatSeconds(TimeSpan? value)
            => value.HasValue
                ? ((int)Math.Round(value.Value.TotalSeconds, MidpointRounding.AwayFromZero)).ToString() + "s"
                : "none";

        public string GetProcessingMessage(string toolName, Dictionary<string, object> parameters)
        {
            if (!string.IsNullOrEmpty(toolName) && _toolsByName.TryGetValue(toolName, out var tool))
            {
                return tool.GetProcessingMessage(parameters ?? new Dictionary<string, object>());
            }

            return "Processing...";
        }

        public string GetCompletionMessage(string toolName, object result)
        {
            if (!string.IsNullOrEmpty(toolName) && _toolsByName.TryGetValue(toolName, out var tool))
            {
                return tool.GetCompletionMessage(result);
            }

            return "Completed";
        }

        public bool RequiresConfirmation(string toolName)
        {
            return !string.IsNullOrEmpty(toolName) &&
                   _toolsByName.TryGetValue(toolName, out IBuiltInTool tool) &&
                   tool is IBuiltInToolAvailability availability &&
                   availability.RequiresConfirmation;
        }

        public TimeSpan? GetToolTimeout(string toolName)
        {
            if (string.IsNullOrEmpty(toolName) || !_toolsByName.TryGetValue(toolName, out var tool))
                return null;

            if (tool is IBuiltInToolTimeoutLimits limited)
                return ToolTimeoutPolicy.ResolveExternal(limited.TimeoutLimits);

            return null;
        }

        /// <summary>
        /// What a tool needs and what is open now, so the model learns why the call did not run.
        /// </summary>
        internal static string DescribeUnsupportedWorkspace(string toolName, WorkspaceSupport support, WorkspaceKind current)
        {
            return $"Tool '{toolName}' did not run: it needs {DescribeSupport(support)}; {DescribeKind(current)}.";
        }

        private static string DescribeSupport(WorkspaceSupport support)
        {
            switch (support)
            {
                case WorkspaceSupport.Solution:
                    return "an open solution";
                case WorkspaceSupport.Folder:
                    return "an open folder";
                case WorkspaceSupport.NothingOpen:
                    return "no open workspace";
                case WorkspaceSupport.SolutionOrFolder:
                    return "an open solution or folder";
                default:
                    return "a workspace it supports";
            }
        }

        private static string DescribeKind(WorkspaceKind kind)
        {
            switch (kind)
            {
                case WorkspaceKind.Solution:
                    return "a solution is open";
                case WorkspaceKind.Folder:
                    return "a folder is open";
                default:
                    return "nothing is open";
            }
        }
    }
}
