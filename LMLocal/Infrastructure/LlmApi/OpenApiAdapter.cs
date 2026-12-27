using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Application.Autocompletions;
using LMLocal.Core.Common;
using LMLocal.Core.Exceptions;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.HttpWrapper;
using LMLocal.Infrastructure.LlmApi.Protocols;
using LMLocal.Infrastructure.LlmApi.Protocols.AnthropicMessages;
using LMLocal.Infrastructure.LlmApi.Provider;
using LMLocal.Infrastructure.LlmApi.Responses;
using LMLocal.Infrastructure.Providers;
using LMLocal.Infrastructure.Tooling;
using Newtonsoft.Json;

namespace LMLocal.Infrastructure.LlmApi
{
    /// <summary>
    /// Client for communicating with the LLM backend API.
    /// </summary>
    internal interface IOpenApiAdapter
    {
        /// <summary>
        /// Retrieves raw JSON response for models list from a specific backend with explicit credentials; null headers mean the headers of the profile that serves the base URL.
        /// </summary>
        Task<string> ListModelsRawAsync(string endpoint, string baseUrl, string apiKey, CancellationToken cancellationToken, string certificatePath = null, IReadOnlyDictionary<string, string> headers = null);

        /// <summary>Models list of an explicit connection taken as given: an empty address is an error, an empty key sends no key and the profiles of the chat are not asked for headers.</summary>
        Task<string> ListModelsForScriptsAsync(string endpoint, string baseUrl, string apiKey, CancellationToken cancellationToken, IReadOnlyDictionary<string, string> headers = null);

        /// <summary>
        /// Sends a chat request and returns the parsed completion without the wire format.
        /// </summary>
        Task<ChatCompletionResult> SendChatAsync(MessageContext messageContext, ModelContext modelContext, CancellationToken cancellationToken);

        /// <summary>
        /// Sends a chat request with an explicit provider connection and restricted tools (used by SubAgent).
        /// </summary>
        Task<ChatCompletionResult> SendChatAsync(MessageContext messageContext, ModelContext modelContext, ProviderContext provider, IReadOnlyList<ToolDefinition> tools, CancellationToken cancellationToken);

        /// <summary>
        /// Sends chat request and returns the streaming response with the parser of its protocol.
        /// </summary>
        Task<StreamingResponse> SendChatStreamingAsync(MessageContext messageContext, ModelContext modelContext, CancellationToken cancellationToken);

        /// <summary>
        /// Sends a streaming chat request with an explicit provider connection and restricted tools (used by SubAgent).
        /// </summary>
        Task<StreamingResponse> SendChatStreamingAsync(MessageContext messageContext, ModelContext modelContext, ProviderContext provider, IReadOnlyList<ToolDefinition> tools, CancellationToken cancellationToken);

        /// <summary>
        /// Sends a text completion request (FIM - Fill In the Middle) and returns the generated text.
        /// </summary>
        Task<string> SendCompletionAsync(CompletionContext context, CancellationToken cancellationToken);
    }

    internal class OpenApiAdapter : IOpenApiAdapter
    {
        private readonly LlmHttpSender _sender;
        private readonly ISettingsManager _settingsManager;
        private readonly IToolQueueProvider _toolQueueProvider;
        private readonly ITemporaryHttpClientFactory _temporaryHttpClientFactory;
        private readonly IProvidersConfigManager _providersConfigManager;
        private readonly IChatPersistenceService _chatPersistenceService;
        private const string DefaultBaseUrl = "http://localhost:1234";

        /// <summary>
        /// Creates the adapter; the provider profile managers are optional and only add the profile headers to requests.
        /// </summary>
        public OpenApiAdapter(
            IHttpClientWrapper httpClientWrapper,
            ISettingsManager settingsManager,
            IToolQueueProvider toolQueueProvider,
            ITemporaryHttpClientFactory temporaryHttpClientFactory,
            IProvidersConfigManager providersConfigManager = null,
            IChatPersistenceService chatPersistenceService = null)
        {
            _settingsManager = settingsManager ?? throw new ArgumentNullException(nameof(settingsManager));
            _toolQueueProvider = toolQueueProvider ?? throw new ArgumentNullException(nameof(toolQueueProvider));
            _sender = new LlmHttpSender(httpClientWrapper, settingsManager);
            _temporaryHttpClientFactory = temporaryHttpClientFactory ?? throw new ArgumentNullException(nameof(temporaryHttpClientFactory));
            _providersConfigManager = providersConfigManager;
            _chatPersistenceService = chatPersistenceService;
        }

        /// <summary>
        /// Builds the request headers of a provider profile, replacing {chat_id} with the ID of the current chat.
        /// </summary>
        private List<KeyValuePair<string, string>> BuildProviderHeaders(IReadOnlyDictionary<string, string> headers)
        {
            return ProviderHeadersBuilder.Build(headers, _chatPersistenceService?.CurrentSessionId);
        }

        /// <summary>
        /// Adds the headers a protocol needs unless the profile already set a header of the same name.
        /// </summary>
        private static List<KeyValuePair<string, string>> MergeHeaders(IReadOnlyList<KeyValuePair<string, string>> profileHeaders, IReadOnlyList<KeyValuePair<string, string>> defaultHeaders)
        {
            var result = profileHeaders != null
                ? new List<KeyValuePair<string, string>>(profileHeaders)
                : new List<KeyValuePair<string, string>>();

            if (defaultHeaders == null)
                return result;

            foreach (var header in defaultHeaders)
            {
                if (string.IsNullOrEmpty(header.Key) || ContainsHeader(result, header.Key))
                    continue;

                result.Add(header);
            }

            return result;
        }

        private static bool ContainsHeader(List<KeyValuePair<string, string>> headers, string name)
        {
            foreach (var header in headers)
            {
                if (string.Equals(header.Key, name, StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            return false;
        }

        /// <summary>Headers the models list needs: the Anthropic models endpoint carries the API version header.</summary>
        private static IReadOnlyList<KeyValuePair<string, string>> ResolveListModelsHeaders(string endpoint)
        {
            return string.Equals(endpoint, ApiEndpoints.AnthropicListModels, StringComparison.OrdinalIgnoreCase)
                ? MessagesProtocol.DefaultHeaders
                : null;
        }

        /// <summary>
        /// Reads the raw headers of the profile the selector picks; null when there is no such profile or the configuration cannot be read.
        /// </summary>
        private async Task<IReadOnlyDictionary<string, string>> GetProviderHeadersAsync(Func<ProvidersConfigFile, CustomProvider> select, CancellationToken cancellationToken)
        {
            if (_providersConfigManager == null || select == null)
                return null;

            try
            {
                var config = await _providersConfigManager.GetAsync(cancellationToken).ConfigureAwait(false);
                return select(config)?.Headers;
            }
            catch (Exception ex)
            {
                InternalLogger.Warn("OpenApiAdapter: provider headers are unavailable", ex);
                return null;
            }
        }

        /// <summary>
        /// Reads the raw headers of the provider profile selected in the settings.
        /// </summary>
        private Task<IReadOnlyDictionary<string, string>> GetActiveProviderHeadersAsync(CancellationToken cancellationToken)
        {
            return GetProviderHeadersAsync(
                config => ProviderHeadersBuilder.FindActiveProvider(config, _settingsManager.Current),
                cancellationToken);
        }

        /// <summary>
        /// Reads the raw headers of the profile that serves an explicit base URL, so another profile's headers never reach it.
        /// </summary>
        private Task<IReadOnlyDictionary<string, string>> GetBaseUrlProviderHeadersAsync(string baseUrl, string apiKey, CancellationToken cancellationToken)
        {
            return GetProviderHeadersAsync(
                config => ProviderHeadersBuilder.FindConnectionProvider(config, _settingsManager.Current, baseUrl, apiKey),
                cancellationToken);
        }

        /// <summary>
        /// Reads the raw headers of the profile that serves the given connection.
        /// </summary>
        private Task<IReadOnlyDictionary<string, string>> GetConnectionProviderHeadersAsync(string providerType, string baseUrl, string apiKey, CancellationToken cancellationToken)
        {
            return GetProviderHeadersAsync(
                config => ProviderHeadersBuilder.FindProvider(config, providerType, baseUrl, apiKey),
                cancellationToken);
        }

        private string GetBaseUrl()
        {
            string url = _settingsManager.Current?.LmStudioBaseUrl;
            if (!string.IsNullOrEmpty(url))
                return url.TrimEnd('/');
            return DefaultBaseUrl;
        }

        /// <summary>Tools the main chat sends: the queue of enabled tools, or nothing when AI tools are switched off.</summary>
        private IReadOnlyList<ToolDefinition> ResolveMainChatTools()
        {
            if (_settingsManager.Current?.EnableAiTools != true)
                return null;

            return _toolQueueProvider.GetMainQueue()?.Definitions;
        }

        public Task<string> ListModelsRawAsync(string endpoint, string baseUrl, string apiKey, CancellationToken cancellationToken, string certificatePath = null, IReadOnlyDictionary<string, string> headers = null)
        {
            return ListModelsCoreAsync(endpoint, baseUrl, apiKey, cancellationToken, certificatePath, headers, useChatConnection: true);
        }

        public Task<string> ListModelsForScriptsAsync(string endpoint, string baseUrl, string apiKey, CancellationToken cancellationToken, IReadOnlyDictionary<string, string> headers = null)
        {
            return ListModelsCoreAsync(endpoint, baseUrl, apiKey, cancellationToken, null, headers, useChatConnection: false);
        }

        private async Task<string> ListModelsCoreAsync(string endpoint, string baseUrl, string apiKey, CancellationToken cancellationToken, string certificatePath, IReadOnlyDictionary<string, string> headers, bool useChatConnection)
        {
            if (string.IsNullOrWhiteSpace(baseUrl))
            {
                if (!useChatConnection)
                    throw new InvalidOperationException("The base URL of the connection is empty.");

                baseUrl = GetBaseUrl();
            }
            else
            {
                baseUrl = baseUrl.TrimEnd('/');
            }

            if (string.IsNullOrEmpty(apiKey) && useChatConnection)
                apiKey = _settingsManager.Current?.ApiKey;

            string url = baseUrl + endpoint;

            var rawHeaders = headers ?? (useChatConnection ? await GetBaseUrlProviderHeadersAsync(baseUrl, apiKey, cancellationToken).ConfigureAwait(false) : null);
            var requestHeaders = BuildProviderHeaders(rawHeaders);
            requestHeaders = MergeHeaders(requestHeaders, ResolveListModelsHeaders(endpoint));

            if (string.IsNullOrWhiteSpace(certificatePath))
            {
                return await ListModelsRawCoreAsync(_sender.SharedClientSend, url, apiKey, requestHeaders, cancellationToken).ConfigureAwait(false);
            }

            HttpClient temporaryClient = _temporaryHttpClientFactory.Create(certificatePath);
            try
            {
                return await ListModelsRawCoreAsync(temporaryClient.SendAsync, url, apiKey, requestHeaders, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                temporaryClient.Dispose();
            }
        }

        private async Task<string> ListModelsRawCoreAsync(
            LlmHttpSender.SendFunc sendAsync,
            string url,
            string apiKey,
            List<KeyValuePair<string, string>> headers,
            CancellationToken cancellationToken)
        {
            try
            {
                using (var request = new HttpRequestMessage(HttpMethod.Get, url))
                {
                    return await _sender.SendAndReadAsync(sendAsync, request, HttpCompletionOption.ResponseHeadersRead, apiKey, headers, "ListModelsRawAsync", cancellationToken).ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (!(ex is ApiException) && !(ex is OperationCanceledException))
            {
                InternalLogger.Warn("ListModelsRawAsync failed", ex);
                throw;
            }
        }

        public async Task<StreamingResponse> SendChatStreamingAsync(
            MessageContext messageContext,
            ModelContext modelContext,
            CancellationToken cancellationToken)
        {
            var headers = BuildProviderHeaders(await GetActiveProviderHeadersAsync(cancellationToken).ConfigureAwait(false));

            return await SendChatStreamingCoreAsync(
                new ChatCall { Messages = messageContext, Model = modelContext, Tools = ResolveMainChatTools(), Stream = true },
                ResolveProviderType(null),
                GetBaseUrl(),
                _settingsManager.Current?.ApiKey,
                headers,
                cancellationToken,
                _settingsManager.Current?.ProviderId).ConfigureAwait(false);
        }

        /// <summary>
        /// Sends a streaming chat request with an explicit provider connection and restricted tools.
        /// </summary>
        public async Task<StreamingResponse> SendChatStreamingAsync(
            MessageContext messageContext,
            ModelContext modelContext,
            ProviderContext provider,
            IReadOnlyList<ToolDefinition> tools,
            CancellationToken cancellationToken)
        {
            return await SendChatStreamingCoreAsync(
                new ChatCall { Messages = messageContext, Model = modelContext, Tools = tools, Stream = true },
                ResolveProviderType(provider?.ProviderType),
                ResolveBaseUrl(provider?.BaseUrl),
                ResolveApiKey(provider?.ApiKey),
                BuildExplicitHeaders(provider),
                cancellationToken).ConfigureAwait(false);
        }

        private async Task<StreamingResponse> SendChatStreamingCoreAsync(
            ChatCall call,
            ModelProvider provider,
            string baseUrl,
            string apiKey,
            List<KeyValuePair<string, string>> headers,
            CancellationToken cancellationToken,
            int? providerId = null)
        {
            var protocol = ChatProtocolResolver.Resolve(provider);
            call.StateSource = StateSource.Build(protocol.StateSourceName, baseUrl, providerId, call.Model?.ModelId);
            var body = protocol.BuildBody(call);
            if (!string.IsNullOrEmpty(body.StateSource))
                call.StateSource = body.StateSource;

            var requestHeaders = MergeHeaders(headers, protocol.RequestHeaders);
            var content = new StringContent(body.Json, Encoding.UTF8, "application/json");
            HttpRequestMessage request = null;
            HttpResponseMessage response = null;
            bool success = false;

            try
            {
                request = new HttpRequestMessage(HttpMethod.Post, baseUrl + protocol.GetEndpoint(provider)) { Content = content };
                response = await _sender.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, apiKey, requestHeaders, "SendChatStreamingAsync", cancellationToken).ConfigureAwait(false);

                var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
                var streamingResponse = new StreamingResponse(stream, response, request, content)
                {
                    ReasoningEchoChars = body.ReasoningEchoChars,
                    Parser = protocol.CreateSseParser(call)
                };

                success = true;
                return streamingResponse;
            }
            finally
            {
                if (!success)
                {
                    response?.Dispose();
                    request?.Dispose();
                    content?.Dispose();
                }
            }
        }

        public async Task<ChatCompletionResult> SendChatAsync(
            MessageContext messageContext,
            ModelContext modelContext,
            CancellationToken cancellationToken)
        {
            var headers = BuildProviderHeaders(await GetActiveProviderHeadersAsync(cancellationToken).ConfigureAwait(false));

            return await SendChatCoreAsync(
                new ChatCall { Messages = messageContext, Model = modelContext, Tools = null, Stream = false },
                ResolveProviderType(null),
                GetBaseUrl(),
                _settingsManager.Current?.ApiKey,
                headers,
                cancellationToken,
                _settingsManager.Current?.ProviderId).ConfigureAwait(false);
        }

        /// <summary>
        /// Sends a chat request with an explicit provider connection and a restricted tool set.
        /// </summary>
        public Task<ChatCompletionResult> SendChatAsync(
            MessageContext messageContext,
            ModelContext modelContext,
            ProviderContext provider,
            IReadOnlyList<ToolDefinition> tools,
            CancellationToken cancellationToken)
        {
            return SendChatCoreAsync(
                new ChatCall { Messages = messageContext, Model = modelContext, Tools = tools, Stream = false },
                ResolveProviderType(provider?.ProviderType),
                ResolveBaseUrl(provider?.BaseUrl),
                ResolveApiKey(provider?.ApiKey),
                BuildExplicitHeaders(provider),
                cancellationToken);
        }

        private async Task<ChatCompletionResult> SendChatCoreAsync(
            ChatCall call,
            ModelProvider provider,
            string baseUrl,
            string apiKey,
            List<KeyValuePair<string, string>> headers,
            CancellationToken cancellationToken,
            int? providerId = null)
        {
            var protocol = ChatProtocolResolver.Resolve(provider);
            call.StateSource = StateSource.Build(protocol.StateSourceName, baseUrl, providerId, call.Model?.ModelId);
            var body = protocol.BuildBody(call);
            if (!string.IsNullOrEmpty(body.StateSource))
                call.StateSource = body.StateSource;

            var requestHeaders = MergeHeaders(headers, protocol.RequestHeaders);

            using (var content = new StringContent(body.Json, Encoding.UTF8, "application/json"))
            using (var request = new HttpRequestMessage(HttpMethod.Post, baseUrl + protocol.GetEndpoint(provider)) { Content = content })
            {
                var json = await _sender.SendAndReadAsync(request, HttpCompletionOption.ResponseHeadersRead, apiKey, requestHeaders, "SendChatAsync", cancellationToken).ConfigureAwait(false);
                return protocol.ParseCompletion(json);
            }
        }

        private string ResolveBaseUrl(string explicitUrl)
        {
            if (!string.IsNullOrWhiteSpace(explicitUrl))
            {
                return explicitUrl.TrimEnd('/');
            }

            return GetBaseUrl();
        }

        /// <summary>Headers of an explicit connection; null when it has none.</summary>
        private List<KeyValuePair<string, string>> BuildExplicitHeaders(ProviderContext provider)
        {
            return provider?.Headers == null || provider.Headers.Count == 0
                ? null
                : BuildProviderHeaders(provider.Headers);
        }

        private string ResolveApiKey(string explicitKey)
        {
            if (explicitKey != null)
            {
                return explicitKey;
            }

            return _settingsManager.Current?.ApiKey;
        }

        private ModelProvider ResolveProviderType(string explicitProviderType)
        {
            if (!string.IsNullOrWhiteSpace(explicitProviderType))
            {
                return ProviderResolver.ResolveProvider(explicitProviderType);
            }

            return ProviderResolver.ResolveProvider(_settingsManager.Current?.Provider);
        }

        /// <summary>
        /// Sends a text completion request (FIM) to the LLM backend and returns the generated text.
        /// </summary>
        public async Task<string> SendCompletionAsync(CompletionContext context, CancellationToken cancellationToken)
        {
            var body = new
            {
                model = context.ModelId,
                prompt = context.Prompt,
                suffix = context.Suffix,
                max_tokens = context.MaxTokens,
                temperature = context.Temperature,
                stop = context.Stop
            };

            var provider = ProviderResolver.ResolveProvider(context.ProviderType);
            var endpoint = ProviderResolver.GetCompletionsEndpoint(provider);
            var url = string.IsNullOrWhiteSpace(context.BaseUrl) ? DefaultBaseUrl : context.BaseUrl.TrimEnd('/');

            var rawHeaders = context.Headers ?? await GetConnectionProviderHeadersAsync(context.ProviderType, url, context.ApiKey, cancellationToken).ConfigureAwait(false);
            var headers = BuildProviderHeaders(rawHeaders);

            using (var request = new HttpRequestMessage(HttpMethod.Post, url + endpoint)
            {
                Content = new StringContent(body.ToJson(), Encoding.UTF8, "application/json")
            })
            {
                var rawJson = await _sender.SendAndReadAsync(request, HttpCompletionOption.ResponseContentRead, context.ApiKey, headers, "SendCompletionAsync", cancellationToken).ConfigureAwait(false);

                try
                {
                    var result = rawJson.FromJson<CompletionResponse>();
                    if (result?.Choices != null && result.Choices.Count > 0)
                    {
                        return result.Choices[0].Text;
                    }
                }
                catch (JsonException ex)
                {
                    InternalLogger.Error("SendCompletionAsync: failed to parse response JSON", ex);
                }

                return string.Empty;
            }
        }
    }
}
