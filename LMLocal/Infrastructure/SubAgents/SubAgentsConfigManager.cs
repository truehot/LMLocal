using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Core.Common;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.Persistence;
using LMLocal.Infrastructure.Security;
using LMLocal.Infrastructure.Tooling;
using LMLocal.Infrastructure.Tooling.BuiltInVs;
using LMLocal.Infrastructure.Tooling.Mcp;
using Newtonsoft.Json;

namespace LMLocal.Infrastructure.SubAgents
{
    /// <summary>
    /// Manager for the SubAgent configuration stored in a local JSON file.
    /// </summary>
    public interface ISubAgentsConfigManager
    {
        /// <summary>
        /// Reads, parses and validates json.
        /// </summary>
        Task<SubAgentsConfig> GetAsync(CancellationToken cancellationToken = default);

        /// <summary>
        /// Reads the raw configuration and the effective one (defaults applied and validated) from one read of the file.
        /// </summary>
        Task<SubAgentsDialogSnapshot> GetForDialogAsync(CancellationToken cancellationToken = default);

        /// <summary>
        /// Last validation errors from GetAsync or RefreshAsync call.
        /// </summary>
        IReadOnlyList<string> LastErrors { get; }

        /// <summary>
        /// Re-reads json and replaces the in-memory snapshot used by the runtime.
        /// </summary>
        Task RefreshAsync(CancellationToken cancellationToken = default);

        /// <summary>
        /// Returns the current in-memory snapshot, or an empty config when no snapshot has been built yet.
        /// </summary>
        SubAgentsConfig TryGetSnapshot();

        /// <summary>
        /// Validates the whole configuration: model-level rules plus tool-name collisions and allowedTools references against the registered built-in tools.
        /// </summary>
        IReadOnlyList<string> Validate(SubAgentsConfig config);

        /// <summary>
        /// Merges enabled flags into the stored configuration and optionally applies the "Use Active Model" top-level defaults, validates the whole result and saves it. Pipeline flags are applied to the pipelines of the same raw config.
        /// </summary>
        Task<IReadOnlyList<string>> UpdateEnabledFlagsAsync(
            IReadOnlyList<SubAgentEnabledFlag> flags,
            CancellationToken cancellationToken = default,
            SubAgentDefaults defaults = null,
            IReadOnlyList<SubAgentEnabledFlag> pipelineFlags = null);

        /// <summary>
        /// Serializes the provided configuration to json and invalidates the snapshot so it is re-read on the next session.
        /// </summary>
        Task SaveAsync(SubAgentsConfig config, CancellationToken cancellationToken = default);
    }

    /// <summary>
    /// Raw configuration as stored in the file and the effective configuration built from it.
    /// </summary>
    public class SubAgentsDialogSnapshot
    {
        /// <summary>Configuration as stored in the file, without defaults applied.</summary>
        public SubAgentsConfig Raw { get; set; }

        /// <summary>Configuration with defaults applied and with validation errors collected.</summary>
        public SubAgentsConfig Effective { get; set; }
    }

    internal class SubAgentsConfigManager : ISubAgentsConfigManager, ISubAgentsCatalog, IApiKeyFile
    {
        private readonly string _filePath;
        private readonly string _defaultConfigPath;
        private readonly IFileSystem _fileSystem;
        private readonly IBuiltInVsToolProvider _builtInTools;
        private readonly SemaphoreSlim _fileLock = new SemaphoreSlim(1, 1);
        private readonly ApiKeyFileLock _keyFileLock;
        private readonly string _settingsFilePath;
        private readonly object _snapshotLock = new object();
        private SubAgentsConfig _snapshot = new SubAgentsConfig();
        private IReadOnlyList<string> _lastErrors = new List<string>();

        private static readonly JsonSerializerSettings SubAgentsJsonSettings = new JsonSerializerSettings
        {
            Formatting = Formatting.Indented,
            NullValueHandling = NullValueHandling.Ignore
        };

        public SubAgentsConfigManager(
            IFileSystem fileSystem,
            ISettingsManager settingsManager,
            IBuiltInVsToolProvider builtInTools,
            string defaultConfigPath = null,
            ApiKeyFileLock keyFileLock = null,
            string settingsFilePath = null)
        {
            _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
            if (settingsManager == null)
                throw new ArgumentNullException(nameof(settingsManager));
            _builtInTools = builtInTools ?? throw new ArgumentNullException(nameof(builtInTools));

            var filePath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                settingsManager.LocalAppDataFolder ?? "LMLocalChat",
                "subagents.json");

            _fileSystem.ValidateFilePath(filePath);
            _fileSystem.EnsureDirectoryExistsForFile(filePath);
            _filePath = filePath;
            _keyFileLock = keyFileLock;
            _settingsFilePath = string.IsNullOrWhiteSpace(settingsFilePath)
                ? ApiKeyFileLock.ResolveSettingsFilePath(settingsManager)
                : settingsFilePath;

            _defaultConfigPath = string.IsNullOrWhiteSpace(defaultConfigPath)
                ? Path.Combine(
                    Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location) ?? string.Empty,
                    "Resources",
                    "json",
                    "subagents.json")
                : defaultConfigPath;
        }

        public IReadOnlyList<string> LastErrors
        {
            get
            {
                lock (_snapshotLock)
                {
                    return _lastErrors;
                }
            }
        }

        public SubAgentsConfig TryGetSnapshot()
        {
            lock (_snapshotLock)
            {
                return _snapshot;
            }
        }

        /// <summary>
        /// Enabled agents with a non-empty name, in file order.
        /// </summary>
        public IReadOnlyList<SubAgentDefinition> GetEnabledAgents()
        {
            var config = TryGetSnapshot();
            if (config == null || config.Agents == null)
                return Array.Empty<SubAgentDefinition>();

            return config.Agents
                .Where(a => a != null && a.Enabled && !string.IsNullOrWhiteSpace(a.Id))
                .ToList();
        }

        /// <summary>
        /// Enabled pipelines with a non-empty id, in file order.
        /// </summary>
        public IReadOnlyList<SubAgentPipelineDefinition> GetEnabledPipelines()
        {
            var config = TryGetSnapshot();
            if (config == null || config.Pipelines == null)
                return Array.Empty<SubAgentPipelineDefinition>();

            return config.Pipelines
                .Where(p => p != null && p.IsEnabled && !string.IsNullOrWhiteSpace(p.Id))
                .ToList();
        }

        public async Task RefreshAsync(CancellationToken cancellationToken = default)
        {
            var config = await ReadEffectiveConfigAsync(cancellationToken).ConfigureAwait(false);

            lock (_snapshotLock)
            {
                _snapshot = config;
                _lastErrors = config.Errors ?? new List<string>();
            }
        }

        /// <summary>
        /// Builds the effective runtime configuration used by <see cref="RefreshAsync"/>.
        /// </summary>
        private async Task<SubAgentsConfig> ReadEffectiveConfigAsync(CancellationToken cancellationToken)
        {
            SubAgentsConfig config = _fileSystem.FileExists(_filePath)
                ? await ReadConfigCoreAsync(cancellationToken).ConfigureAwait(false)
                : await ReadDefaultConfigAsync(cancellationToken).ConfigureAwait(false);

            DisableMcpNames(config);
            return config;
        }

        /// <summary>
        /// Switches off agents and pipelines named like an MCP tool: validation errors do not stop a stored file from being
        /// used, and the model would get two tools of one name.
        /// </summary>
        private static void DisableMcpNames(SubAgentsConfig config)
        {
            foreach (var agent in config.Agents ?? new List<SubAgentDefinition>())
            {
                if (agent == null || !agent.Enabled || !HasMcpPrefix(agent.Id))
                    continue;

                agent.Enabled = false;
                InternalLogger.Warn($"SubAgentsConfigManager: agent '{agent.Id}' is switched off, '{McpToolNames.Prefix}' is reserved for MCP tools.");
            }

            foreach (var pipeline in config.Pipelines ?? new List<SubAgentPipelineDefinition>())
            {
                if (pipeline == null || !pipeline.IsEnabled || !HasMcpPrefix(pipeline.Id))
                    continue;

                pipeline.Enabled = false;
                InternalLogger.Warn($"SubAgentsConfigManager: pipeline '{pipeline.Id}' is switched off, '{McpToolNames.Prefix}' is reserved for MCP tools.");
            }
        }

        /// <summary>
        /// Reads, parses and validates the built-in default configuration shipped with the extension.
        /// </summary>
        private async Task<SubAgentsConfig> ReadDefaultConfigAsync(CancellationToken cancellationToken)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(_defaultConfigPath) || !_fileSystem.FileExists(_defaultConfigPath))
                {
                    InternalLogger.Warn("SubAgentsConfigManager: no custom subagents.json and no built-in default available; runtime SubAgents list is empty.");
                    return new SubAgentsConfig();
                }

                string fileContent = await _fileSystem.ReadAllTextAsync(_defaultConfigPath, cancellationToken).ConfigureAwait(false);
                var parsed = ParseConfig(fileContent);
                parsed.ApplyDefaults();

                var errors = parsed.Validate();
                if (errors.Count > 0)
                {
                    InternalLogger.Warn($"SubAgentsConfigManager: invalid default subagents.json ({_defaultConfigPath}): {string.Join("; ", errors)}.");
                    parsed.Errors = errors;
                }

                return parsed;
            }
            catch (Exception ex) when (!(ex is OperationCanceledException))
            {
                InternalLogger.Error("SubAgentsConfigManager: failed to read default subagents config", ex);
                return new SubAgentsConfig();
            }
        }

        public async Task<SubAgentsConfig> GetAsync(CancellationToken cancellationToken = default)
        {
            var config = await ReadConfigCoreAsync(cancellationToken).ConfigureAwait(false);

            lock (_snapshotLock)
            {
                _lastErrors = config.Errors ?? new List<string>();
            }

            return config;
        }

        public async Task<SubAgentsDialogSnapshot> GetForDialogAsync(CancellationToken cancellationToken = default)
        {
            var raw = await ReadConfigCoreAsync(cancellationToken, applyDefaults: false).ConfigureAwait(false);

            var effective = raw.Clone();
            effective.ApplyDefaults();

            var errors = new List<string>();
            if (raw.Errors != null)
                errors.AddRange(raw.Errors);
            errors.AddRange(Validate(effective));

            effective.Errors = errors;

            lock (_snapshotLock)
            {
                _lastErrors = errors;
            }

            return new SubAgentsDialogSnapshot { Raw = raw, Effective = effective };
        }

        public IReadOnlyList<string> Validate(SubAgentsConfig config)
        {
            if (config == null)
                return new List<string> { "SubAgents configuration is required." };

            var errors = new List<string>(config.Validate());

            var toolNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var unfiltered = _builtInTools.GetAllToolDefinitionsUnfiltered();
            if (unfiltered != null)
            {
                foreach (var def in unfiltered)
                {
                    if (!string.IsNullOrEmpty(def.Name))
                        toolNames.Add(def.Name);
                }
            }

            var allAgentNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var agent in config.Agents)
            {
                if (agent == null)
                    continue;

                var name = agent.Id?.Trim();
                if (!string.IsNullOrEmpty(name))
                    allAgentNames.Add(name);
            }

            var allPipelineNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (config.Pipelines != null)
            {
                foreach (var pipeline in config.Pipelines)
                {
                    if (pipeline == null)
                        continue;

                    var name = pipeline.Id?.Trim();
                    if (!string.IsNullOrEmpty(name))
                        allPipelineNames.Add(name);
                }
            }

            var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var agent in config.Agents)
            {
                if (agent == null)
                    continue;

                var name = agent.Id?.Trim();
                if (string.IsNullOrEmpty(name))
                    continue;

                if (!seenNames.Add(name))
                {
                    errors.Add($"agent id '{name}' is not unique (used by another SubAgent)");
                }

                if (toolNames.Contains(name))
                {
                    errors.Add($"agent id '{name}' collides with a built-in tool name");
                }

                if (HasMcpPrefix(name))
                {
                    errors.Add($"agent id '{name}' starts with '{McpToolNames.Prefix}', which is reserved for MCP tools");
                }

                if (agent.AllowedTools == null)
                    continue;

                foreach (var allowed in agent.AllowedTools)
                {
                    var tool = allowed?.Trim();
                    if (string.IsNullOrEmpty(tool))
                        continue;

                    if (allAgentNames.Contains(tool))
                    {
                        errors.Add($"agent '{name}': allowedTools references another SubAgent '{tool}' (recursion is not allowed)");
                    }
                    else if (allPipelineNames.Contains(tool))
                    {
                        errors.Add($"agent '{name}': allowedTools references the pipeline '{tool}' (recursion is not allowed)");
                    }
                    else if (!toolNames.Contains(tool))
                    {
                        errors.Add($"agent '{name}': allowedTools references unknown tool '{tool}'");
                    }
                }
            }

            // Pipelines share the tool namespace with agents and built-in tools, and their steps must reference
            // existing agents.
            if (config.Pipelines != null)
            {
                foreach (var pipeline in config.Pipelines)
                {
                    if (pipeline == null)
                        continue;

                    var name = pipeline.Id?.Trim();
                    if (string.IsNullOrEmpty(name))
                        continue;

                    if (toolNames.Contains(name))
                    {
                        errors.Add($"pipeline id '{name}' collides with a built-in tool name");
                    }

                    if (HasMcpPrefix(name))
                    {
                        errors.Add($"pipeline id '{name}' starts with '{McpToolNames.Prefix}', which is reserved for MCP tools");
                    }

                    if (allAgentNames.Contains(name))
                    {
                        errors.Add($"pipeline id '{name}' collides with a SubAgent id");
                    }

                    foreach (var step in pipeline.EnumerateLeafSteps())
                    {
                        var agentName = step.Agent?.Trim();
                        if (string.IsNullOrEmpty(agentName))
                            continue;

                        if (!allAgentNames.Contains(agentName))
                        {
                            errors.Add($"pipeline '{name}': step references unknown SubAgent '{agentName}'");
                        }
                    }

                    foreach (var group in pipeline.Steps ?? new List<SubAgentPipelineStep>())
                    {
                        if (group == null || !group.IsParallelGroup)
                            continue;

                        foreach (var branch in group.Parallel)
                        {
                            var branchAgent = FindAgent(config.Agents, branch?.Agent);
                            if (branchAgent == null)
                                continue;

                            if (!SubAgentToolAccess.HasOnlyReadOnlyTools(branchAgent, _builtInTools))
                            {
                                errors.Add(
                                    $"pipeline '{name}': branch agent '{branchAgent.Id.Trim()}' uses write tools "
                                    + "(the branches of a parallel group run at the same time and may only use read-only agents)");
                            }
                        }
                    }
                }
            }

            return errors;
        }

        private static bool HasMcpPrefix(string name)
        {
            return name != null && name.Trim().StartsWith(McpToolNames.Prefix, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Agent with this id from the config, or null.
        /// </summary>
        private static SubAgentDefinition FindAgent(IEnumerable<SubAgentDefinition> agents, string id)
        {
            var name = string.IsNullOrWhiteSpace(id) ? null : id.Trim();
            if (name == null || agents == null)
                return null;

            foreach (var agent in agents)
            {
                if (agent == null)
                    continue;

                var agentId = agent.Id?.Trim();
                if (string.Equals(agentId, name, StringComparison.OrdinalIgnoreCase))
                    return agent;
            }

            return null;
        }

        public async Task<IReadOnlyList<string>> UpdateEnabledFlagsAsync(
            IReadOnlyList<SubAgentEnabledFlag> flags,
            CancellationToken cancellationToken = default,
            SubAgentDefaults defaults = null,
            IReadOnlyList<SubAgentEnabledFlag> pipelineFlags = null)
        {

            var raw = await ReadConfigCoreAsync(cancellationToken, applyDefaults: false).ConfigureAwait(false);

            if (flags != null)
            {
                foreach (var flag in flags)
                {
                    SubAgentDefinition target = null;

                    if (!string.IsNullOrWhiteSpace(flag.Id))
                    {
                        target = raw.Agents.FirstOrDefault(a =>
                            string.Equals(a.Id, flag.Id, StringComparison.OrdinalIgnoreCase));
                    }

                    if (target == null)
                    {
                        int index = flag.Index ?? -1;
                        if (index >= 0 && index < raw.Agents.Count)
                        {
                            target = raw.Agents[index];
                        }
                    }

                    if (target != null)
                    {
                        target.Enabled = flag.Enabled;
                    }
                }
            }

            // Pipelines have their own flags: they are not agents, so they are never matched by the agent flags.
            if (pipelineFlags != null && raw.Pipelines != null)
            {
                foreach (var flag in pipelineFlags)
                {
                    if (flag == null || string.IsNullOrWhiteSpace(flag.Id))
                        continue;

                    var target = raw.Pipelines.FirstOrDefault(p =>
                        p != null && string.Equals(p.Id, flag.Id, StringComparison.OrdinalIgnoreCase));

                    if (target != null)
                    {
                        target.Enabled = flag.Enabled;
                    }
                }
            }

            if (defaults != null)
            {
                ApplyActiveModelDefaults(raw, defaults);
            }

            var overrideErrors = ApplyAgentProviderOverrides(raw, flags);
            if (overrideErrors.Count > 0)
            {
                return overrideErrors;
            }

            var effective = raw.Clone();
            effective.ApplyDefaults();

            var errors = Validate(effective);
            if (errors.Count > 0)
            {
                return errors;
            }

            await WriteCoreAsync(raw, cancellationToken).ConfigureAwait(false);

            lock (_snapshotLock)
            {
                _snapshot = effective;
                _lastErrors = new List<string>();
            }

            return new List<string>();
        }

        private static string NullIfEmpty(string value)
        {
            return string.IsNullOrWhiteSpace(value) ? null : value;
        }

        /// <summary>
        /// Applies the "Use Active Model" top-level defaults to the raw config.
        /// </summary>
        private static void ApplyActiveModelDefaults(SubAgentsConfig config, SubAgentDefaults defaults)
        {
            if (config == null || defaults == null)
                return;

            if (!string.IsNullOrWhiteSpace(defaults.ProviderType))
                config.ProviderType = defaults.ProviderType;
            if (defaults.CustomBaseUrl != null)
                config.CustomBaseUrl = NullIfEmpty(defaults.CustomBaseUrl);
            if (defaults.CustomApiKey != null)
                config.CustomApiKey = NullIfEmpty(defaults.CustomApiKey);
            if (!string.IsNullOrWhiteSpace(defaults.Model))
                config.Model = defaults.Model;

            if (config.Agents == null)
                return;

            foreach (var agent in config.Agents)
            {
                if (agent == null)
                    continue;

                if (!string.IsNullOrWhiteSpace(agent.ProviderType))
                {
                    if (!string.IsNullOrWhiteSpace(defaults.ProviderType))
                        agent.ProviderType = defaults.ProviderType;
                    if (defaults.CustomBaseUrl != null)
                        agent.CustomBaseUrl = NullIfEmpty(defaults.CustomBaseUrl);
                    if (defaults.CustomApiKey != null)
                        agent.CustomApiKey = NullIfEmpty(defaults.CustomApiKey);
                    if (!string.IsNullOrWhiteSpace(defaults.Model))
                        agent.Model = defaults.Model;
                    continue;
                }

                if (!string.IsNullOrWhiteSpace(agent.CustomBaseUrl) && defaults.CustomBaseUrl != null)
                    agent.CustomBaseUrl = NullIfEmpty(defaults.CustomBaseUrl);
                if (!string.IsNullOrWhiteSpace(agent.CustomApiKey) && defaults.CustomApiKey != null)
                    agent.CustomApiKey = NullIfEmpty(defaults.CustomApiKey);
                if (!string.IsNullOrWhiteSpace(agent.Model) && !string.IsNullOrWhiteSpace(defaults.Model))
                    agent.Model = defaults.Model;
            }
        }

        /// <summary>
        /// Applies the provider sets sent by the dialog; an entry is applied only to the agent with the same id.
        /// </summary>
        private static IReadOnlyList<string> ApplyAgentProviderOverrides(SubAgentsConfig config, IReadOnlyList<SubAgentEnabledFlag> flags)
        {
            var errors = new List<string>();
            if (config == null || flags == null)
                return errors;

            foreach (var flag in flags)
            {
                if (flag == null)
                    continue;

                var hasProviderSet = flag.ResetProvider
                    || flag.ProviderType != null
                    || flag.Model != null
                    || flag.CustomBaseUrl != null
                    || flag.CustomApiKey != null;

                if (!hasProviderSet || string.IsNullOrWhiteSpace(flag.Id))
                    continue;

                var target = FindAgent(config.Agents, flag.Id);
                if (target == null)
                    continue;

                if (flag.ResetProvider)
                {
                    target.ProviderType = null;
                    target.CustomBaseUrl = null;
                    target.CustomApiKey = null;
                    target.Model = null;
                    continue;
                }

                if (string.IsNullOrWhiteSpace(flag.ProviderType) || string.IsNullOrWhiteSpace(flag.Model))
                {
                    errors.Add($"agent '{target.Id}': providerType and model are required");
                    continue;
                }

                target.ProviderType = flag.ProviderType;
                target.Model = flag.Model;
                target.CustomBaseUrl = NullIfEmpty(flag.CustomBaseUrl);
                target.CustomApiKey = NullIfEmpty(flag.CustomApiKey);
            }

            return errors;
        }

        public async Task SaveAsync(SubAgentsConfig config, CancellationToken cancellationToken = default)
        {
            if (config == null)
                throw new ArgumentNullException(nameof(config));

            var effective = config.Clone();
            effective.ApplyDefaults();

            var errors = Validate(effective);
            if (errors.Count > 0)
                throw new ArgumentException("SubAgents configuration is invalid: " + string.Join("; ", errors));

            cancellationToken.ThrowIfCancellationRequested();

            await WriteCoreAsync(config, cancellationToken).ConfigureAwait(false);

            lock (_snapshotLock)
            {
                _snapshot = effective;
                _lastErrors = new List<string>();
            }
        }

        /// <summary>
        /// Serializes the provided config (as given) and writes it to disk.
        /// </summary>
        private async Task WriteCoreAsync(SubAgentsConfig config, CancellationToken cancellationToken)
        {
            FileStream keyLock = null;
            bool lockTaken = false;
            try
            {
                if (_keyFileLock != null)
                    keyLock = await _keyFileLock.AcquireAsync(cancellationToken).ConfigureAwait(false);

                await _fileLock.WaitAsync(cancellationToken).ConfigureAwait(false);
                lockTaken = true;

                string json = JsonConvert.SerializeObject(config, SubAgentsJsonSettings);
                if (await ApiKeyProtection.ResolveWriteModeAsync(_fileSystem, _settingsFilePath, cancellationToken).ConfigureAwait(false))
                    json = ApiKeyProtection.ProtectJson(json);

                await ConfigFileWriter.WriteAllTextAsync(_fileSystem, _filePath, json, cancellationToken, content => ParseConfig(content)).ConfigureAwait(false);
            }
            catch (Exception ex) when (!(ex is OperationCanceledException))
            {
                InternalLogger.Error("SubAgentsConfigManager: failed to save subagents config", ex);
                throw;
            }
            finally
            {
                if (lockTaken) _fileLock.Release();
                keyLock?.Dispose();
            }
        }

        /// <summary>
        /// Reads the file and parses it.
        private async Task<SubAgentsConfig> ReadConfigCoreAsync(CancellationToken cancellationToken, bool applyDefaults = true)
        {
            await _fileLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            var config = new SubAgentsConfig();
            try
            {
                if (!_fileSystem.FileExists(_filePath))
                {
                    return config;
                }

                string fileContent = await _fileSystem.ReadAllTextAsync(_filePath, cancellationToken).ConfigureAwait(false);
                var parsed = ParseConfig(ApiKeyProtection.UnprotectJson(fileContent));

                if (!applyDefaults)
                {
                    return parsed;
                }

                parsed.ApplyDefaults();

                var errors = parsed.Validate();
                config = parsed;

                if (errors.Count > 0)
                {
                    InternalLogger.Warn($"SubAgentsConfigManager: invalid subagents.json ({_filePath}): {string.Join("; ", errors)}.");
                    config.Errors = errors;
                }

                return config;
            }
            catch (Exception ex) when (!(ex is OperationCanceledException))
            {
                InternalLogger.Error("SubAgentsConfigManager: failed to read subagents config", ex);
                config.Errors = new System.Collections.Generic.List<string> { ex.Message };
                return config;
            }
            finally
            {
                _fileLock.Release();
            }
        }

        /// <summary>
        /// Deserializes json content.
        /// </summary>
        private static SubAgentsConfig ParseConfig(string fileContent)
        {
            if (string.IsNullOrWhiteSpace(fileContent))
            {
                return new SubAgentsConfig();
            }

            var config = fileContent.FromJson<SubAgentsConfig>() ?? new SubAgentsConfig();
            NormalizeLegacyToolNames(config);
            return config;
        }

        /// <summary>Renamed tools keep working in a subagents.json written with the old name.</summary>
        private static void NormalizeLegacyToolNames(SubAgentsConfig config)
        {
            if (config == null)
                return;

            LegacyToolNames.NormalizeList(config.SharedTools);
            if (config.Agents == null)
                return;

            foreach (var agent in config.Agents)
            {
                if (agent == null)
                    continue;

                LegacyToolNames.NormalizeList(agent.AllowedTools);
                agent.System = LegacyToolNames.NormalizeText(agent.System);
                agent.Description = LegacyToolNames.NormalizeText(agent.Description);
            }
        }

        /// <summary>
        /// Path of subagents.json.
        /// </summary>
        public string FilePath => _filePath;

        public async Task<string> ReadRawAsync(CancellationToken cancellationToken = default)
        {
            if (!_fileSystem.FileExists(_filePath))
                return null;

            return await _fileSystem.ReadAllTextAsync(_filePath, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// Rewrites the API keys of subagents.json; the lock shared with the other Visual Studio instances is held by the caller.
        /// </summary>
        public async Task<bool> RewriteKeysAsync(bool protect, CancellationToken cancellationToken = default)
        {
            await _fileLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                string raw = await ReadRawAsync(cancellationToken).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(raw))
                    return true;

                if (!ApiKeyProtection.IsValidJson(raw))
                {
                    InternalLogger.Error("subagents.json is not valid JSON; its API keys are left as they are.");
                    return false;
                }

                string rewritten = protect ? ApiKeyProtection.ProtectJson(raw) : ApiKeyProtection.UnprotectJson(raw);
                if (string.Equals(rewritten, raw, StringComparison.Ordinal))
                    return true;

                await ConfigFileWriter.WriteAllTextAsync(_fileSystem, _filePath, rewritten, cancellationToken).ConfigureAwait(false);
                return true;
            }
            finally
            {
                _fileLock.Release();
            }
        }
    }
}
