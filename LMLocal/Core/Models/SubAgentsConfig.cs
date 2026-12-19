using System;
using System.Collections.Generic;
using Newtonsoft.Json;

namespace LMLocal.Core.Models
{
    /// <summary>
    /// Runtime configuration for all SubAgents, stored in json.
    /// </summary>
    public class SubAgentsConfig
    {
        /// <summary>
        /// Ultimate fallback for <see cref="MaxParallel"/> / <see cref="SubAgentDefinition.MaxParallel"/> when neither the agent nor the top-level config provides a value.
        /// </summary>
        public const int DefaultMaxParallel = 2;

        /// <summary>
        /// Upper bound for the effective maxParallel; larger configured values are treated as this value.
        /// </summary>
        public const int MaxParallelLimit = 8;

        /// <summary>
        /// All defined SubAgents in file order.
        /// </summary>
        [JsonProperty("agents")]
        public List<SubAgentDefinition> Agents { get; set; } = new List<SubAgentDefinition>();

        /// <summary>
        /// Default provider type applied to agents that don't specify their own. Optional.
        /// </summary>
        [JsonProperty("providerType")]
        public string ProviderType { get; set; }

        /// <summary>
        /// Default base URL applied to agents that don't specify their own. Optional.
        /// </summary>
        [JsonProperty("customBaseUrl")]
        public string CustomBaseUrl { get; set; }

        /// <summary>
        /// Default API key applied to agents that don't specify their own. Optional.
        /// </summary>
        [JsonProperty("customApiKey")]
        public string CustomApiKey { get; set; }

        /// <summary>
        /// Default model applied to agents that don't specify their own. Optional.
        /// </summary>
        [JsonProperty("model")]
        public string Model { get; set; }

        /// <summary>
        /// Default sampling temperature (0..2) applied to agents that don't specify their own. Optional.
        /// </summary>
        [JsonProperty("temperature")]
        public double? Temperature { get; set; }

        /// <summary>
        /// Default watchdog timeout in seconds applied to agents that don't specify their own. Optional.
        /// </summary>
        [JsonProperty("timeoutSeconds")]
        public int? TimeoutSeconds { get; set; }

        /// <summary>
        /// Default max tool-call rounds applied to agents that don't specify their own. Optional.
        /// </summary>
        [JsonProperty("maxRounds")]
        public int? MaxRounds { get; set; }

        /// <summary>
        /// Default max output tokens applied to agents that don't specify their own. Optional.
        /// </summary>
        [JsonProperty("maxTokens")]
        public int? MaxTokens { get; set; }

        /// <summary>
        /// Default reasoning effort applied to agents that don't specify their own. Optional. Valid values: "none", "low", "medium", "high". Empty => not sent .
        /// </summary>
        [JsonProperty("reasoningEffort")]
        public string ReasoningEffort { get; set; }

        /// <summary>
        /// Top-level default for <see cref="SubAgentDefinition.Parallel"/>: when true, every agent that does not
        /// already enable parallelism itself is enabled for parallel groups. Default: false (opt-in everywhere).
        /// </summary>
        [JsonProperty("parallel")]
        public bool Parallel { get; set; }

        /// <summary>
        /// Top-level default for <see cref="SubAgentDefinition.MaxParallel"/>: the width of a parallel SubAgent
        /// group (how many SubAgent runs may execute at once). Optional; when unset the runtime falls back to
        /// <see cref="DefaultMaxParallel"/>.
        /// </summary>
        [JsonProperty("maxParallel")]
        public int? MaxParallel { get; set; }

        /// <summary>
        /// Built-in tools the main model keeps even when an enabled agent lists them in allowedTools
        /// (normally such tools are owned by the agent and hidden from the main model). Optional.
        /// </summary>
        [JsonProperty("sharedTools")]
        public List<string> SharedTools { get; set; }

        /// <summary>
        /// Pipelines: fixed sequences of agent runs exposed to the main model as a single tool each. Optional;
        /// a missing section keeps the configuration unchanged and is not written back.
        /// </summary>
        [JsonProperty("pipelines")]
        public List<SubAgentPipelineDefinition> Pipelines { get; set; }

        /// <summary>
        /// Validation errors of the most recent parse.
        /// </summary>
        [JsonIgnore]
        public IReadOnlyList<string> Errors { get; set; } = new List<string>();

        /// <summary>
        /// Validates all agents and returns a list of human-readable errors.
        /// </summary>
        public IReadOnlyList<string> Validate()
        {
            var errors = new List<string>();
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (MaxParallel.HasValue && MaxParallel.Value < 1)
                errors.Add("'maxParallel' must be >= 1");

            for (int i = 0; i < Agents.Count; i++)
            {
                var agent = Agents[i];
                foreach (var e in agent.Validate())
                {
                    errors.Add($"agent[{i}] {e}");
                }

                if (!string.IsNullOrWhiteSpace(agent.Id))
                {
                    if (!names.Add(agent.Id.Trim()))
                    {
                        errors.Add($"duplicate agent id '{agent.Id.Trim()}'");
                    }
                }
            }

            if (Pipelines != null)
            {
                var pipelineIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < Pipelines.Count; i++)
                {
                    var pipeline = Pipelines[i];
                    if (pipeline == null)
                    {
                        errors.Add($"pipeline[{i}] is empty");
                        continue;
                    }

                    foreach (var e in pipeline.Validate())
                    {
                        errors.Add($"pipeline[{i}] {e}");
                    }

                    if (!string.IsNullOrWhiteSpace(pipeline.Id) && !pipelineIds.Add(pipeline.Id.Trim()))
                    {
                        errors.Add($"duplicate pipeline id '{pipeline.Id.Trim()}'");
                    }
                }
            }

            return errors;
        }

        /// <summary>
        /// Fills agent-level settings from the top-level defaults when an agent has no value of its own.
        /// </summary>
        public void ApplyDefaults()
        {
            if (Agents == null)
                return;

            foreach (var agent in Agents)
            {
                if (agent == null)
                    continue;

                if (!agent.OwnProvider.HasValue)
                    agent.OwnProvider = !string.IsNullOrWhiteSpace(agent.ProviderType);

                if (agent.OwnProvider != true)
                {
                    if (string.IsNullOrWhiteSpace(agent.ProviderType))
                        agent.ProviderType = string.IsNullOrWhiteSpace(ProviderType) ? "lmstudio" : ProviderType;

                    if (string.IsNullOrWhiteSpace(agent.CustomBaseUrl))
                        agent.CustomBaseUrl = CustomBaseUrl;

                    if (string.IsNullOrWhiteSpace(agent.CustomApiKey))
                        agent.CustomApiKey = CustomApiKey;

                    if (string.IsNullOrWhiteSpace(agent.Model))
                        agent.Model = Model;
                }

                if (!agent.Temperature.HasValue)
                    agent.Temperature = Temperature;

                if (!agent.TimeoutSeconds.HasValue)
                    agent.TimeoutSeconds = TimeoutSeconds;

                if (!agent.MaxRounds.HasValue)
                    agent.MaxRounds = MaxRounds;

                if (!agent.MaxTokens.HasValue)
                    agent.MaxTokens = MaxTokens;

                if (string.IsNullOrWhiteSpace(agent.ReasoningEffort))
                    agent.ReasoningEffort = ReasoningEffort;

                if (Parallel)
                    agent.Parallel = true;

                if (!agent.MaxParallel.HasValue)
                    agent.MaxParallel = MaxParallel;
            }
        }

        /// <summary>
        /// Deep copy used to validate and snapshot the effective configuration without mutating the raw config.
        /// </summary>
        public SubAgentsConfig Clone()
        {
            var clone = new SubAgentsConfig
            {
                ProviderType = ProviderType,
                CustomBaseUrl = CustomBaseUrl,
                CustomApiKey = CustomApiKey,
                Model = Model,
                Temperature = Temperature,
                TimeoutSeconds = TimeoutSeconds,
                MaxRounds = MaxRounds,
                MaxTokens = MaxTokens,
                ReasoningEffort = ReasoningEffort,
                Parallel = Parallel,
                MaxParallel = MaxParallel,
                SharedTools = SharedTools != null ? new List<string>(SharedTools) : null,
                Pipelines = ClonePipelines()
            };

            foreach (var agent in Agents)
            {
                if (agent == null)
                {
                    clone.Agents.Add(null);
                    continue;
                }

                clone.Agents.Add(new SubAgentDefinition
                {
                    Id = agent.Id,
                    DisplayName = agent.DisplayName,
                    Description = agent.Description,
                    ProviderType = agent.ProviderType,
                    OwnProvider = agent.OwnProvider,
                    CustomBaseUrl = agent.CustomBaseUrl,
                    CustomApiKey = agent.CustomApiKey,
                    Model = agent.Model,
                    System = agent.System,
                    Temperature = agent.Temperature,
                    TimeoutSeconds = agent.TimeoutSeconds,
                    MaxRounds = agent.MaxRounds,
                    MaxTokens = agent.MaxTokens,
                    ReasoningEffort = agent.ReasoningEffort,
                    Parallel = agent.Parallel,
                    MaxParallel = agent.MaxParallel,
                    Enabled = agent.Enabled,
                    Exposed = agent.Exposed,
                    AllowedTools = agent.AllowedTools != null ? new List<string>(agent.AllowedTools) : new List<string>()
                });
            }

            return clone;
        }
        /// <summary>
        /// Deep copy of the pipelines, including their steps and branches.
        /// </summary>
        private List<SubAgentPipelineDefinition> ClonePipelines()
        {
            if (Pipelines == null)
                return null;

            var clone = new List<SubAgentPipelineDefinition>(Pipelines.Count);
            foreach (var pipeline in Pipelines)
            {
                clone.Add(pipeline?.Clone());
            }

            return clone;
        }
    }

    /// <summary>
    /// Configuration for a single SubAgent, one item of the subagents array in json.
    /// </summary>
    public class SubAgentEnabledFlag
    {
        [JsonProperty("id")]
        public string Id { get; set; }

        [JsonProperty("index")]
        public int? Index { get; set; }

        [JsonProperty("enabled")]
        public bool Enabled { get; set; }

        /// <summary>Provider type of the agent's own provider set.</summary>
        [JsonProperty("providerType")]
        public string ProviderType { get; set; }

        /// <summary>Model of the agent's own provider set; required together with <see cref="ProviderType"/>.</summary>
        [JsonProperty("model")]
        public string Model { get; set; }

        /// <summary>Base URL of the agent's own provider set; empty removes the field.</summary>
        [JsonProperty("customBaseUrl")]
        public string CustomBaseUrl { get; set; }

        /// <summary>API key of the agent's own provider set; empty removes the field.</summary>
        [JsonProperty("customApiKey")]
        public string CustomApiKey { get; set; }

        /// <summary>Removes the provider fields of the agent so it inherits the root ones.</summary>
        [JsonProperty("resetProvider")]
        public bool ResetProvider { get; set; }
    }

    /// <summary>
    /// Top-level provider/model defaults sent by the "Use Active Model" operation in the SubAgents dialog.
    /// </summary>
    public class SubAgentDefaults
    {
        [JsonProperty("providerType")]
        public string ProviderType { get; set; }

        [JsonProperty("customBaseUrl")]
        public string CustomBaseUrl { get; set; }

        [JsonProperty("customApiKey")]
        public string CustomApiKey { get; set; }

        [JsonProperty("model")]
        public string Model { get; set; }
    }

    /// <summary>
    /// Configuration for a single SubAgent.
    /// </summary>
    public class SubAgentDefinition
    {
        /// <summary>
        /// Agent id. Required (unique, case-insensitive). Used as the tool name.
        /// </summary>
        [JsonProperty("id")]
        public string Id { get; set; }

        /// <summary>
        /// Optional human-readable display name shown in the UI/chat. Falls back to <see cref="Id"/> .
        /// </summary>
        [JsonProperty("displayName")]
        public string DisplayName { get; set; }

        /// <summary>
        /// Human-readable agent description. Required.
        /// </summary>
        [JsonProperty("description")]
        public string Description { get; set; }

        /// <summary>
        /// Provider type key: "lmstudio", "ollama", "openai", ... Falls back to "lmstudio" when neither the agent nor the top-level defaults specify one.
        /// </summary>
        [JsonProperty("providerType")]
        public string ProviderType { get; set; }

        /// <summary>True when the file sets providerType for this agent; filled by ApplyDefaults.</summary>
        [JsonIgnore]
        public bool? OwnProvider { get; set; }

        /// <summary>
        /// Base URL for the SubAgent's dedicated provider endpoint. Required.
        /// </summary>
        [JsonProperty("customBaseUrl")]
        public string CustomBaseUrl { get; set; }

        /// <summary>
        /// API key for the SubAgent's dedicated provider endpoint.
        /// </summary>
        [JsonProperty("customApiKey")]
        public string CustomApiKey { get; set; }

        /// <summary>
        /// ModelId the SubAgent must use. Required; comes from subagents.json.
        /// </summary>
        [JsonProperty("model")]
        public string Model { get; set; }

        /// <summary>
        /// System prompt for the SubAgent. Empty => fall back to the main chat system prompt.
        /// </summary>
        [JsonProperty("system")]
        public string System { get; set; }

        /// <summary>
        /// Sampling temperature (0..2).
        /// </summary>
        [JsonProperty("temperature")]
        public double? Temperature { get; set; }

        /// <summary>
        /// Overall watchdog timeout in seconds. 0 = disabled.
        /// </summary>
        [JsonProperty("timeoutSeconds")]
        public int? TimeoutSeconds { get; set; }

        /// <summary>
        /// Max tool-call rounds before the SubAgent stops.
        /// </summary>
        [JsonProperty("maxRounds")]
        public int? MaxRounds { get; set; }

        /// <summary>
        /// Max output tokens for a SubAgent reply.
        /// </summary>
        [JsonProperty("maxTokens")]
        public int? MaxTokens { get; set; }

        /// <summary>
        /// Reasoning effort hint for this SubAgent ("none"/"low"/"medium"/"high"). Optional. Empty => reasoning_effort is not sent; falls back to the model profile when one matches.
        /// </summary>
        [JsonProperty("reasoningEffort")]
        public string ReasoningEffort { get; set; }

        /// <summary>
        /// Whether this agent may run inside a parallel subagent group. Default: false (sequential, as before).
        /// </summary>
        [JsonProperty("parallel")]
        public bool Parallel { get; set; }

        /// <summary>
        /// Width of the parallel subagent group this agent may run in (how many runs at once). Optional.
        /// Falls back to the top-level <see cref="SubAgentsConfig.MaxParallel"/>, then to
        /// <see cref="SubAgentsConfig.DefaultMaxParallel"/>.
        /// </summary>
        [JsonProperty("maxParallel")]
        public int? MaxParallel { get; set; }

        /// <summary>
        /// Whether the agent is enabled. Default: true.
        /// </summary>
        [JsonProperty("enabled")]
        public bool Enabled { get; set; } = true;

        /// <summary>
        /// Allowed built-in tool names. Empty list => no tools at all.
        /// </summary>
        [JsonProperty("allowedTools")]
        public List<string> AllowedTools { get; set; } = new List<string>();

        /// <summary>
        /// Whether the agent is listed in the tool queue of the main model. Default: true. A hidden agent
        /// (<c>false</c>) can still be used inside a pipeline and through IPC, and it still owns its tools.
        /// </summary>
        [JsonProperty("exposed")]
        public bool? Exposed { get; set; }

        /// <summary>True unless the config explicitly hides the agent from the main model.</summary>
        [JsonIgnore]
        public bool IsExposed
        {
            get { return Exposed != false; }
        }

        /// <summary>
        /// Validates the agent and returns a list of human-readable errors.
        /// </summary>
        public IReadOnlyList<string> Validate()
        {
            var errors = new List<string>();

            if (!string.IsNullOrWhiteSpace(Id) && !IsValidToolIdentifier(Id))
                errors.Add($"'id' '{Id.Trim()}' is not a valid tool identifier (allowed: letters, digits, '_', '-', 1..64 chars)");

            if (string.IsNullOrWhiteSpace(Id))
                errors.Add("'id' is required");

            if (string.IsNullOrWhiteSpace(Description))
                errors.Add("'description' is required");

            if (string.IsNullOrWhiteSpace(Model))
                errors.Add("'model' is required");

            if (string.IsNullOrWhiteSpace(CustomBaseUrl))
                errors.Add("'customBaseUrl' is required");
            else if (!Uri.TryCreate(CustomBaseUrl, UriKind.Absolute, out _))
                errors.Add($"'customBaseUrl' is not a valid URL: '{CustomBaseUrl}'");

            if (Temperature.HasValue && (Temperature.Value < 0 || Temperature.Value > 2))
                errors.Add("'temperature' must be between 0 and 2");

            if (TimeoutSeconds.HasValue && TimeoutSeconds.Value < 0)
                errors.Add("'timeoutSeconds' must be >= 0 (0 disables the timeout)");

            if (MaxRounds.HasValue && MaxRounds.Value < 1)
                errors.Add("'maxRounds' must be >= 1");

            if (MaxTokens.HasValue && MaxTokens.Value < 1)
                errors.Add("'maxTokens' must be >= 1");

            if (MaxParallel.HasValue && MaxParallel.Value < 1)
                errors.Add("'maxParallel' must be >= 1");

            return errors;
        }

        /// <summary>
        /// Validates the agent name as a tool identifier: letters, digits, '_', '-', 1..64 chars.
        /// </summary>
        private static bool IsValidToolIdentifier(string name)
        {
            return SubAgentToolIdentifier.IsValid(name);
        }
    }

    /// <summary>
    /// Shared rule for every name that becomes a tool name: agents, pipelines and pipeline steps.
    /// </summary>
    internal static class SubAgentToolIdentifier
    {
        /// <summary>
        /// True when the name is usable as a tool identifier: letters, digits, '_', '-', 1..64 chars.
        /// </summary>
        internal static bool IsValid(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
                return false;

            var value = name.Trim();
            if (value.Length > 64)
                return false;

            foreach (var c in value)
            {
                if (!(char.IsLetterOrDigit(c) || c == '_' || c == '-'))
                    return false;
            }

            return true;
        }
    }
}
