using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Application.Autocompletions;
using LMLocal.Application.ModelsList;
using LMLocal.Core.Common;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.Autocompletions;
using LMLocal.Infrastructure.LlmApi;
using LMLocal.Infrastructure.Providers;
using LMLocal.Models;

namespace LMLocal.Infrastructure.WebView.Controllers
{
    public interface IAutocompletionsController
    {
        Task<string> GetConfigAsync();
        Task<bool> UpdateConfigAsync(string configJson);
        Task<string> GetCompletionAsync(string json);
        Task<string> ListModelsForProviderAsync(string json);
        Task<string> TestCompletionAsync(string json);
    }

    [System.Runtime.InteropServices.ComVisible(true)]
    public class AutocompletionsController : IAutocompletionsController
    {
        private readonly IAutocompletionsConfigManager _configManager;
        private readonly IAutocompletionsService _autocompletionsService;
        private readonly IModelsListService _modelsListService;
        private readonly IProvidersConfigManager _providersConfigManager;

        internal AutocompletionsController(
            IAutocompletionsConfigManager configManager,
            IAutocompletionsService autocompletionsService,
            IModelsListService modelsListService,
            IProvidersConfigManager providersConfigManager)
        {
            _configManager = configManager ?? throw new ArgumentNullException(nameof(configManager));
            _autocompletionsService = autocompletionsService ?? throw new ArgumentNullException(nameof(autocompletionsService));
            _modelsListService = modelsListService ?? throw new ArgumentNullException(nameof(modelsListService));
            _providersConfigManager = providersConfigManager ?? throw new ArgumentNullException(nameof(providersConfigManager));
        }

        /// <summary>
        /// Returns the current autocomplete configuration as JSON.
        /// </summary>
        public async Task<string> GetConfigAsync()
        {
            try
            {
                var config = await _configManager.GetAsync().ConfigureAwait(false);
                return config.ToJson();
            }
            catch (Exception ex)
            {
                InternalLogger.Error("GetConfigAsync failed", ex);
                return "{}";
            }
        }

        /// <summary>
        /// Updates the autocomplete configuration from JSON.
        /// </summary>
        public async Task<bool> UpdateConfigAsync(string configJson)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(configJson))
                {
                    return false;
                }

                var config = configJson.FromJson<AutocompletionsConfig>();
                if (config == null)
                {
                    return false;
                }

                await _configManager.UpdateAsync(config).ConfigureAwait(false);
                return true;
            }
            catch (Exception ex)
            {
                InternalLogger.Error("UpdateConfigAsync failed", ex);
                return false;
            }
        }

        /// <summary>
        /// Sends a FIM (Fill-In-the-Middle) completion request to the LLM backend and returns the generated ghost text.
        /// </summary>
        public async Task<string> GetCompletionAsync(string json)
        {
            try
            {
                var parameters = json.FromJson<CompletionParameters>();
                if (parameters == null)
                {
                    InternalLogger.Warn("GetCompletionAsync: invalid JSON parameters");
                    return string.Empty;
                }

                var result = await _autocompletionsService.GetCompletionAsync(parameters, CancellationToken.None).ConfigureAwait(false);
                return result ?? string.Empty;
            }
            catch (Exception ex)
            {
                InternalLogger.Error("GetCompletionAsync failed", ex);
                return string.Empty;
            }
        }

        /// <summary>
        /// Lists models for a given provider.
        /// </summary>
        public async Task<string> ListModelsForProviderAsync(string json)
        {
            try
            {
                var parameters = json.FromJson<ListModelsParameters>();
                if (parameters == null)
                {
                    return new { Error = "Invalid JSON parameters" }.ToJson();
                }

                var response = await _modelsListService.ListModelsForProviderAsync(
                    parameters.ProviderType,
                    parameters.BaseUrl ?? string.Empty,
                    parameters.ApiKey ?? string.Empty,
                    CancellationToken.None,
                    await GetProviderHeadersAsync(parameters).ConfigureAwait(false)
                ).ConfigureAwait(false);

                return response == null ? "{}" : response.ToJson();
            }
            catch (Exception ex)
            {
                InternalLogger.Error("ListModelsForProviderAsync failed", ex);
                return new { Error = "Failed to list models: " + ExceptionFormatter.Format(ex) }.ToJson();
            }
        }

        /// <summary>
        /// Returns the headers of the profile that serves the requested connection, or an empty set so a foreign profile's headers are never sent.
        /// </summary>
        private async Task<IReadOnlyDictionary<string, string>> GetProviderHeadersAsync(ListModelsParameters parameters)
        {
            var config = await _providersConfigManager.GetAsync().ConfigureAwait(false);
            var provider = ProviderHeadersBuilder.FindProvider(config, parameters.ProviderType, parameters.BaseUrl, parameters.ApiKey);
            return provider?.Headers ?? NoHeaders;
        }

        private static readonly IReadOnlyDictionary<string, string> NoHeaders = new Dictionary<string, string>();

        /// <summary>
        /// Tests the FIM completion by sending a fixed prompt to the specified provider and model.
        /// </summary>
        public async Task<string> TestCompletionAsync(string json)
        {
            string baseUrl = null;
            try
            {
                if (string.IsNullOrWhiteSpace(json))
                    return new { success = false, error = "Invalid parameters", url = (string)null }.ToJson();

                var request = json.FromJson<TestCompletionRequest>();
                if (request == null || string.IsNullOrWhiteSpace(request.ProviderType))
                    return new { success = false, error = "Provider type is required", url = request?.BaseUrl }.ToJson();

                baseUrl = request.BaseUrl;

                var (success, data) = await _autocompletionsService.TestCompletionAsync(
                    request.ProviderType,
                    request.BaseUrl ?? string.Empty,
                    request.ApiKey ?? string.Empty,
                    request.ModelId ?? string.Empty,
                    CancellationToken.None
                ).ConfigureAwait(false);

                return new { success, data, url = baseUrl }.ToJson();
            }
            catch (Exception ex)
            {
                InternalLogger.Error("TestCompletionAsync failed", ex);
                return new { success = false, error = ExceptionFormatter.Format(ex), url = baseUrl }.ToJson();
            }
        }
    }
}
