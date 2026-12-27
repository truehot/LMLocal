using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Core.Common;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.Persistence;
using LMLocal.Infrastructure.Security;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Infrastructure.LlmApi.Provider;

namespace LMLocal.Infrastructure.Providers
{
    /// <summary>
    /// Manager for custom providers stored in a local JSON file.
    /// </summary>
    public interface IProvidersConfigManager
    {
        Task<ProvidersConfigFile> GetAsync(CancellationToken cancellationToken = default);
        Task UpdateAsync(ProvidersConfigFile config, CancellationToken cancellationToken = default);
    }

    internal class ProvidersConfigManager : IProvidersConfigManager, IApiKeyFile
    {
        private readonly string _filePath;
        private readonly IFileSystem _fileSystem;
        private readonly ISettingsManager _settingsManager;
        private readonly SemaphoreSlim _fileLock = new SemaphoreSlim(1, 1);
        private readonly ApiKeyFileLock _keyFileLock;
        private readonly string _settingsFilePath;

        /// <summary>Defines the built-in profiles with their stable IDs and default base URLs; a new built-in profile takes ID 99, 98 and below, because 6 and above are already taken by profiles of existing users.</summary>
        private static readonly (int Id, ModelProvider Provider, string BaseUrl)[] DefaultProviderDefs =
        {
            (0, ModelProvider.LmStudio, "http://localhost:1234"),
            (1, ModelProvider.Ollama,   "http://localhost:11434"),
            (2, ModelProvider.Jan,      "http://localhost:1337"),
            (4, ModelProvider.LlamaCpp, "http://localhost:9931"),
            (5, ModelProvider.Unsloth,  "http://localhost:8888/"),
            (3, ModelProvider.OpenAi,   string.Empty),
        };

        public ProvidersConfigManager(
            IFileSystem fileSystem,
            ISettingsManager settingsManager,
            ApiKeyFileLock keyFileLock = null,
            string settingsFilePath = null)
        {
            _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
            _settingsManager = settingsManager ?? throw new ArgumentNullException(nameof(settingsManager));

            var filePath = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    _settingsManager?.LocalAppDataFolder ?? "LMLocalChat",
                    "providers.json"
                );

            _fileSystem.ValidateFilePath(filePath);
            _fileSystem.EnsureDirectoryExistsForFile(filePath);
            _filePath = filePath;
            _keyFileLock = keyFileLock;
            _settingsFilePath = string.IsNullOrWhiteSpace(settingsFilePath)
                ? ApiKeyFileLock.ResolveSettingsFilePath(_settingsManager)
                : settingsFilePath;
        }

        internal static List<CustomProvider> BuildDefaultProviders()
        {
            var result = new List<CustomProvider>(DefaultProviderDefs.Length);
            foreach (var (Id, Provider, BaseUrl) in DefaultProviderDefs)
            {
                result.Add(new CustomProvider
                {
                    Id = Id,
                    ProviderName = ProviderResolver.GetDisplayName(Provider),
                    ProviderType = Provider.ToString().ToLowerInvariant(),
                    CustomBaseUrl = BaseUrl,
                    CustomApiKey = string.Empty
                });
            }
            return result;
        }

        private static ProvidersConfigFile GetDefaultProviders()
        {
            return new ProvidersConfigFile
            {
                DefaultProviders = BuildDefaultProviders(),
                Providers = new List<CustomProvider>()
            };
        }

        public async Task<ProvidersConfigFile> GetAsync(CancellationToken cancellationToken = default)
        {
            await _fileLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var defaultConfig = GetDefaultProviders();

                if (!_fileSystem.FileExists(_filePath))
                    return defaultConfig;

                var fileContent = await _fileSystem.ReadAllTextAsync(_filePath, cancellationToken).ConfigureAwait(false);

                try
                {
                    var configFile = ApiKeyProtection.UnprotectJson(fileContent).FromJson<ProvidersConfigFile>();
                    if (configFile != null)
                    {
                        configFile.DefaultProviders = defaultConfig.DefaultProviders;
                        return configFile;
                    }
                    return defaultConfig;
                }
                catch (Exception ex)
                {
                    InternalLogger.Error("Error parsing providers config", ex);
                    return defaultConfig;
                }
            }
            catch (Exception ex)
            {
                InternalLogger.Error("Error reading providers config file", ex);
                return GetDefaultProviders();
            }
            finally
            {
                _fileLock.Release();
            }
        }

        public async Task UpdateAsync(ProvidersConfigFile config, CancellationToken cancellationToken = default)
        {
            if (config == null)
            {
                config = new ProvidersConfigFile();
            }

            if (config.DefaultProviders == null || config.DefaultProviders.Count == 0)
            {
                config.DefaultProviders = GetDefaultProviders().DefaultProviders;
            }

            var json = config.ToJson();

            FileStream keyLock = null;
            bool lockTaken = false;
            try
            {
                if (_keyFileLock != null)
                    keyLock = await _keyFileLock.AcquireAsync(cancellationToken).ConfigureAwait(false);

                await _fileLock.WaitAsync(cancellationToken).ConfigureAwait(false);
                lockTaken = true;

                if (await ApiKeyProtection.ResolveWriteModeAsync(_fileSystem, _settingsFilePath, cancellationToken).ConfigureAwait(false))
                    json = ApiKeyProtection.ProtectJson(json);

                await ConfigFileWriter.WriteAllTextAsync(_fileSystem, _filePath, json, cancellationToken, content => content.FromJson<ProvidersConfigFile>()).ConfigureAwait(false);
            }
            finally
            {
                if (lockTaken) _fileLock.Release();
                keyLock?.Dispose();
            }
        }

        /// <summary>
        /// Path of providers.json.
        /// </summary>
        public string FilePath => _filePath;

        public async Task<string> ReadRawAsync(CancellationToken cancellationToken = default)
        {
            if (!_fileSystem.FileExists(_filePath))
                return null;

            return await _fileSystem.ReadAllTextAsync(_filePath, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// Rewrites the API keys of providers.json; the lock shared with the other Visual Studio instances is held by the caller.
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
                    InternalLogger.Error("providers.json is not valid JSON; its API keys are left as they are.");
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
