using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using LMLocal.Core.Common;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.SubAgents;
using LMLocal.Infrastructure.Tooling.BuiltInVs;
using LMLocal.Infrastructure.WebView.Models;

namespace LMLocal.Infrastructure.WebView.Controllers
{
    /// <summary>
    /// Bridge class for communication between WebView2 and the SubAgents configuration.
    /// </summary>
    public interface ISubAgentsController
    {
        /// <summary>
        /// Returns the list of configured SubAgents (read-only details + enabled flag).
        /// </summary>
        Task<string> GetSubAgentsAsync();

        /// <summary>
        /// Merges the enabled/disabled flags from the dialog into the stored configuration.
        /// </summary>
        Task<string> UpdateSubAgentsAsync(string subAgentsConfigJson);

        /// <summary>
        /// Replaces the whole stored SubAgents configuration with the provided full json.
        /// </summary>
        Task<string> ReplaceSubAgentsConfigAsync(string subAgentsConfigJson);
    }

    [System.Runtime.InteropServices.ComVisible(true)]
    public class SubAgentsController : ISubAgentsController
    {
        private readonly ISubAgentsConfigManager _configManager;
        private readonly IBuiltInVsToolProvider _builtInTools;

        public SubAgentsController(ISubAgentsConfigManager configManager, IBuiltInVsToolProvider builtInTools = null)
        {
            _configManager = configManager ?? throw new ArgumentNullException(nameof(configManager));
            _builtInTools = builtInTools;
        }

        public async Task<string> GetSubAgentsAsync()
        {
            try
            {
                var snapshot = await _configManager.GetForDialogAsync().ConfigureAwait(false);
                var config = snapshot?.Effective ?? new SubAgentsConfig();

                var response = new SubAgentsListResponse
                {
                    Defaults = new SubAgentRootDefaults
                    {
                        ProviderType = string.IsNullOrWhiteSpace(config.ProviderType) ? "lmstudio" : config.ProviderType,
                        CustomBaseUrl = config.CustomBaseUrl,
                        Model = config.Model
                    }
                };

                foreach (var agent in config.Agents)
                {
                    response.Agents.Add(new SubAgentResponse
                    {
                        Id = agent.Id,
                        DisplayName = agent.DisplayName,
                        Description = agent.Description,
                        ProviderType = agent.ProviderType,
                        CustomBaseUrl = agent.CustomBaseUrl,
                        Model = agent.Model,
                        Temperature = agent.Temperature,
                        TimeoutSeconds = agent.TimeoutSeconds,
                        MaxRounds = agent.MaxRounds,
                        MaxTokens = agent.MaxTokens,
                        ReasoningEffort = agent.ReasoningEffort,
                        OwnProvider = agent.OwnProvider == true,

                        AllowedTools = agent.AllowedTools != null
                            ? new List<string>(agent.AllowedTools)
                            : new List<string>(),
                        Enabled = agent.Enabled,
                        Exposed = agent.IsExposed
                    });
                }

                AddPipelines(response, config);

                return response.ToJson();
            }
            catch (Exception ex)
            {
                InternalLogger.Error("GetSubAgentsAsync failed", ex);
                return new SubAgentsListResponse
                {
                    Success = false,
                    Error = new SubAgentsErrorResponse { Message = ex.Message }
                }.ToJson();
            }
        }

        public async Task<string> UpdateSubAgentsAsync(string subAgentsConfigJson)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(subAgentsConfigJson))
                {
                    return Failure("Update payload is empty.");
                }

                var request = subAgentsConfigJson.FromJson<SubAgentsUpdateRequest>();
                if (request?.Agents == null)
                {
                    return Failure("Update payload is invalid: 'agents' is required.");
                }

                IReadOnlyList<string> errors;
                if (HasRootDefaults(request))
                {
                    var defaults = new SubAgentDefaults
                    {
                        ProviderType = request.ProviderType,
                        CustomBaseUrl = request.CustomBaseUrl,
                        CustomApiKey = request.CustomApiKey,
                        Model = request.Model
                    };

                    errors = await _configManager.UpdateEnabledFlagsAsync(
                        request.Agents, defaults: defaults, pipelineFlags: request.Pipelines).ConfigureAwait(false);
                }
                else
                {
                    errors = await _configManager.UpdateEnabledFlagsAsync(
                        request.Agents, pipelineFlags: request.Pipelines).ConfigureAwait(false);
                }

                if (errors.Count > 0)
                {
                    InternalLogger.Warn(
                        $"SubAgentsController: rejected config update: {string.Join("; ", errors)}.");
                    return Failure("SubAgents configuration is invalid: " + string.Join("; ", errors));
                }

                return new SubAgentsUpdateResponse { Success = true }.ToJson();
            }
            catch (Exception ex)
            {
                InternalLogger.Error("UpdateSubAgentsAsync failed", ex);
                return Failure(ex.Message);
            }
        }

        public async Task<string> ReplaceSubAgentsConfigAsync(string subAgentsConfigJson)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(subAgentsConfigJson))
                {
                    return Failure("Replace payload is empty.");
                }

                var config = subAgentsConfigJson.FromJson<SubAgentsConfig>();
                if (config?.Agents == null || config.Agents.Count == 0)
                {
                    return Failure("Replace payload is invalid: at least one agent is required.");
                }

                await _configManager.SaveAsync(config).ConfigureAwait(false);
                return new SubAgentsUpdateResponse { Success = true }.ToJson();
            }
            catch (Exception ex)
            {
                InternalLogger.Error("ReplaceSubAgentsConfigAsync failed", ex);
                return Failure(ex.Message);
            }
        }

        /// <summary>
        /// Adds the pipelines with their step chain and, when they are not offered to the main model right now,
        /// the reason.
        /// </summary>
        private void AddPipelines(SubAgentsListResponse response, SubAgentsConfig config)
        {
            if (response == null || config == null || config.Pipelines == null)
                return;

            var builtInToolNames = GetBuiltInToolNames();

            foreach (var pipeline in config.Pipelines)
            {
                if (pipeline == null || string.IsNullOrWhiteSpace(pipeline.Id))
                    continue;

                var item = new SubAgentPipelineResponse
                {
                    Id = pipeline.Id.Trim(),
                    DisplayName = pipeline.DisplayNameOrId,
                    Description = pipeline.Description,
                    Enabled = pipeline.IsEnabled,
                    UnavailableReason = SubAgentPipelineAvailability.GetUnavailableReason(
                        pipeline,
                        config,
                        builtInToolNames,
                        isAgentReadOnly: agent => SubAgentToolAccess.HasOnlyReadOnlyTools(agent, _builtInTools))
                };

                foreach (var step in pipeline.EnumerateLeafSteps())
                {
                    item.Steps.Add(step.Label);
                }

                response.Pipelines.Add(item);
            }
        }

        /// <summary>
        /// Every built-in tool name; pipeline ids share their namespace. Null when the provider is not available,
        /// which only skips that one check.
        /// </summary>
        private IReadOnlyCollection<string> GetBuiltInToolNames()
        {
            var all = _builtInTools?.GetAllToolDefinitionsUnfiltered();
            if (all == null)
                return null;

            var names = new List<string>();
            foreach (var def in all)
            {
                if (def != null && !string.IsNullOrWhiteSpace(def.Name))
                    names.Add(def.Name.Trim());
            }

            return names;
        }

        /// <summary>
        /// True when the "Use Active Model" root defaults were provided in the payload.
        /// </summary>
        private static bool HasRootDefaults(SubAgentsUpdateRequest request)
        {
            return request != null
                && (!string.IsNullOrWhiteSpace(request.ProviderType)
                    || request.CustomBaseUrl != null
                    || request.CustomApiKey != null
                    || !string.IsNullOrWhiteSpace(request.Model));
        }

        private static string Failure(string message)
        {
            return new SubAgentsUpdateResponse
            {
                Success = false,
                Error = new SubAgentsErrorResponse { Message = message }
            }.ToJson();
        }
    }
}
