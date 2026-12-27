using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Core.Common;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.LlmApi;
using LMLocal.Infrastructure.LlmApi.Converter;
using LMLocal.Infrastructure.LlmApi.Provider;
using LMLocal.Infrastructure.LlmApi.Responses;
using LMLocal.Infrastructure.ModelsConfig;

namespace LMLocal.Application.ModelsList
{
    /// <summary>
    /// Service for retrieving and managing models list from backend providers.
    /// </summary>
    internal interface IModelsListService
    {
        Task<UnifiedListModelsResponse> ListModelsAsync(string currentActiveModelId, CancellationToken cancellationToken);

        /// <summary>Models of one explicit connection; without a chat connection (the C# Scripts dialog) an empty address is an error and an empty key means a request without a key.</summary>
        Task<UnifiedListModelsResponse> ListModelsForProviderAsync(string providerType, string baseUrl, string apiKey, CancellationToken cancellationToken, IReadOnlyDictionary<string, string> headers = null, bool useChatConnection = true);
    }

    internal class ModelsListService : IModelsListService
    {
        private readonly IOpenApiAdapter _openApiAdapter;
        private readonly ISettingsManager _settingsManager;
        private readonly IModelsConfigManager _modelsConfigManager;

        public ModelsListService(
            IOpenApiAdapter openApiAdapter,
            ISettingsManager settingsManager,
            IModelsConfigManager modelsConfigManager)
        {
            _openApiAdapter = openApiAdapter ?? throw new ArgumentNullException(nameof(openApiAdapter));
            _settingsManager = settingsManager ?? throw new ArgumentNullException(nameof(settingsManager));
            _modelsConfigManager = modelsConfigManager ?? throw new ArgumentNullException(nameof(modelsConfigManager));
        }

        public async Task<UnifiedListModelsResponse> ListModelsAsync(string currentActiveModelId, CancellationToken cancellationToken)
        {
            string baseUrl = GetBaseUrl();
            try
            {
                string providerName = _settingsManager.Current?.Provider ?? "lmstudio";
                ModelProvider provider = ProviderResolver.ResolveProvider(providerName);
                string endpoint = ProviderResolver.GetListModelsEndpoint(provider);

                UnifiedListModelsResponse response;
                if (provider == ModelProvider.Ollama)
                {
                    response = await GetOllamaModelsAsync(baseUrl, null, cancellationToken);
                }
                else if (provider == ModelProvider.LlamaCpp)
                {
                    response = await GetLlamaCppModelsAsync(baseUrl, null, cancellationToken);
                }
                else
                {
                    var json = await _openApiAdapter.ListModelsRawAsync(endpoint, baseUrl, null, cancellationToken);
                    response = ModelResponseConverter.ConvertToUnified(json, provider);
                }

                await ApplyModelOverridesAsync(response, providerName, _settingsManager.Current?.ProviderId, cancellationToken).ConfigureAwait(false);
                ApplyCurrentActiveModel(response, currentActiveModelId);
                return response;
            }
            catch (Exception ex)
            {
                LogListFailure("ListModelsAsync", baseUrl, ex);
                var errorResponse = new UnifiedListModelsResponse { Error = ExceptionFormatter.Format(ex) };
                await ApplyModelOverridesAsync(
                    errorResponse,
                    _settingsManager.Current?.Provider ?? "lmstudio",
                    _settingsManager.Current?.ProviderId,
                    cancellationToken).ConfigureAwait(false);
                return errorResponse;
            }
        }

        private async Task<UnifiedListModelsResponse> GetOllamaModelsAsync(string baseUrl, string apiKey, CancellationToken cancellationToken, IReadOnlyDictionary<string, string> headers = null, bool useChatConnection = true)
        {
            var activeJson = await ListModelsForConnectionAsync(ApiEndpoints.OllamaRunningModels, baseUrl, apiKey, cancellationToken, headers, useChatConnection);
            var allJson = await ListModelsForConnectionAsync(ApiEndpoints.ListModels, baseUrl, apiKey, cancellationToken, headers, useChatConnection);

            var activeModelsResponse = ModelResponseConverter.ConvertToUnified(activeJson, ModelProvider.Ollama);
            var allModelsResponse = ModelResponseConverter.ConvertToUnified(allJson, ModelProvider.OpenAi);

            return ModelResponseConverter.MergeOllamaModels(activeModelsResponse, allModelsResponse);
        }

        private async Task<UnifiedListModelsResponse> GetLlamaCppModelsAsync(string baseUrl, string apiKey, CancellationToken cancellationToken, IReadOnlyDictionary<string, string> headers = null, bool useChatConnection = true)
        {
            var modelsJson = await ListModelsForConnectionAsync(ApiEndpoints.ListModels, baseUrl, apiKey, cancellationToken, headers, useChatConnection);
            return ModelResponseConverter.ConvertLlamaCppResponseToUnified(modelsJson);
        }

        /// <summary>Models list of a connection: with <paramref name="useChatConnection"/> the chat settings fill the empty values, without it the values go out as given.</summary>
        private Task<string> ListModelsForConnectionAsync(string endpoint, string baseUrl, string apiKey, CancellationToken cancellationToken, IReadOnlyDictionary<string, string> headers, bool useChatConnection)
        {
            return useChatConnection
                ? _openApiAdapter.ListModelsRawAsync(endpoint, baseUrl, apiKey, cancellationToken, headers: headers)
                : _openApiAdapter.ListModelsForScriptsAsync(endpoint, baseUrl, apiKey, cancellationToken, headers);
        }

        private string GetBaseUrl()
        {
            string url = _settingsManager.Current?.LmStudioBaseUrl;
            if (!string.IsNullOrEmpty(url))
                return url.TrimEnd('/');
            return "http://localhost:1234";
        }

        /// <summary>An unreachable server (HttpRequestException) is one Warn line; any other failure is an Error with its stack.</summary>
        private static void LogListFailure(string operation, string baseUrl, Exception ex)
        {
            if (ex is HttpRequestException)
                InternalLogger.Warn($"{operation}: cannot reach {baseUrl}: {ExceptionFormatter.Format(ex)}");
            else
                InternalLogger.Error(operation + " failed", ex);
        }
        /// <summary>
        /// Applies user-defined model profiles (json) on top of the models reported by the provider: overrides context length and display name, and appends custom models  that the provider does not serve.
        /// </summary>
        private async Task ApplyModelOverridesAsync(
            UnifiedListModelsResponse response,
            string providerType,
            int? providerId,
            CancellationToken cancellationToken)
        {
            if (response == null || response.Models == null)
                return;

            ModelsConfigFile config;
            try
            {
                config = await _modelsConfigManager.GetAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                InternalLogger.Error("ApplyModelOverridesAsync failed to load models config", ex);
                return;
            }

            if (config == null || config.Models == null || config.Models.Count == 0)
                return;

            var profiles = config.Models
                .Where(m => m?.Enabled == true
                            && !string.IsNullOrWhiteSpace(m.ModelId)
                            && string.Equals(m.ProviderType, providerType, StringComparison.OrdinalIgnoreCase)
                            && Nullable.Equals(m.ProviderId, providerId))
                .ToList();

            if (profiles.Count == 0)
                return;

            foreach (var profile in profiles)
            {
                var model = response.Models.FirstOrDefault(
                    m => m != null && string.Equals(m.Id, profile.ModelId, StringComparison.Ordinal));

                if (model == null)
                {
                    if (!profile.IsCustom)
                        continue;

                    response.Models.Add(new UnifiedModelInfo
                    {
                        Id = profile.ModelId,
                        Name = profile.DisplayName,
                        MaxTokens = profile.ContextLength,
                        SupportsMaxTokens = profile.ContextLength.HasValue,
                        IsLoaded = false
                    });
                    continue;
                }

                if (profile.ContextLength.HasValue && profile.ContextLength.Value > 0)
                {
                    model.MaxTokens = profile.ContextLength;
                    model.SupportsMaxTokens = true;
                }

                if (!string.IsNullOrWhiteSpace(profile.DisplayName))
                {
                    model.Name = profile.DisplayName;
                }
            }


            if (!string.IsNullOrEmpty(response.Error) && response.Models.Count > 0)
            {
                response.Error = null;
            }
        }



        private void ApplyCurrentActiveModel(UnifiedListModelsResponse response, string currentActiveModelId)
        {
            if (response?.Models == null || response.Models.Count == 0)
                return;

            if (string.IsNullOrEmpty(currentActiveModelId))
                return;

            var currentModel = response.Models.FirstOrDefault(m => m.Id == currentActiveModelId);
            if (currentModel != null)
            {
                response.ActiveModel = currentModel;
                response.HasActiveModel = true;
            }
        }

        public async Task<UnifiedListModelsResponse> ListModelsForProviderAsync(string providerType, string baseUrl, string apiKey, CancellationToken cancellationToken, IReadOnlyDictionary<string, string> headers = null, bool useChatConnection = true)
        {
            try
            {
                ModelProvider provider = ProviderResolver.ResolveProvider(providerType);

                UnifiedListModelsResponse response;
                if (provider == ModelProvider.Ollama)
                {
                    response = await GetOllamaModelsAsync(baseUrl, apiKey, cancellationToken, headers, useChatConnection);
                }
                else if (provider == ModelProvider.LlamaCpp)
                {
                    response = await GetLlamaCppModelsAsync(baseUrl, apiKey, cancellationToken, headers, useChatConnection);
                }
                else
                {
                    string endpoint = ProviderResolver.GetListModelsEndpoint(provider);
                    var json = await ListModelsForConnectionAsync(endpoint, baseUrl, apiKey, cancellationToken, headers, useChatConnection);
                    response = ModelResponseConverter.ConvertToUnified(json, provider);
                }

                return response;
            }
            catch (Exception ex)
            {
                LogListFailure("ListModelsForProviderAsync", baseUrl, ex);
                return new UnifiedListModelsResponse { Error = ExceptionFormatter.Format(ex) };
            }
        }
    }
}
