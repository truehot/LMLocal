using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Application.Autocompletions;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.HttpWrapper;
using LMLocal.Infrastructure.LlmApi;
using LMLocal.Infrastructure.LlmApi.Responses;
using LMLocal.Infrastructure.Providers;
using LMLocal.Infrastructure.Tooling;
using Moq;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure
{
    /// <summary>
    /// Checks that the HTTP headers of a provider profile reach the requests of the main chat, the models list and FIM, and never the sub-agent connections.
    /// </summary>
    [TestFixture]
    public class OpenApiAdapterProviderHeadersTests
    {
        private static readonly Guid SessionId = new Guid("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");

        private CapturingHttpClientWrapper _wrapper;
        private Mock<ISettingsManager> _settingsManager;
        private Mock<IProvidersConfigManager> _providersConfigManager;
        private Mock<IChatPersistenceService> _chatPersistenceService;

        [SetUp]
        public void SetUp()
        {
            _wrapper = new CapturingHttpClientWrapper();
            _settingsManager = new Mock<ISettingsManager>();
            _providersConfigManager = new Mock<IProvidersConfigManager>();
            _chatPersistenceService = new Mock<IChatPersistenceService>();
            _chatPersistenceService.Setup(s => s.CurrentSessionId).Returns(SessionId);
        }

        // =========================================================================
        // Models list
        // =========================================================================

        [Test]
        public async Task ListModelsRawAsync_AddsHeadersOfTheActiveProfile()
        {
            var adapter = CreateAdapter(SettingsWithProfile(7));
            SetProviders(ConfigWithHeadersProfile());

            await adapter.ListModelsRawAsync("/v1/models", "https://api.example.com", "key", CancellationToken.None);

            var request = _wrapper.Requests.Single();
            Assert.That(HeaderValue(request, "X-LMLocal-Chat-Id"), Is.EqualTo(SessionId.ToString()));
            Assert.That(HeaderValue(request, "X-Team"), Is.EqualTo("backend"));
        }

        [Test]
        public async Task ListModelsRawAsync_ExplicitHeaders_SkipTheActiveProfile()
        {
            var adapter = CreateAdapter(SettingsWithProfile(7));
            var headers = new Dictionary<string, string> { ["X-Team"] = "from-form" };

            await adapter.ListModelsRawAsync("/v1/models", "https://api.example.com", "key", CancellationToken.None, headers: headers);

            Assert.That(HeaderValue(_wrapper.Requests.Single(), "X-Team"), Is.EqualTo("from-form"));
            _providersConfigManager.Verify(m => m.GetAsync(It.IsAny<CancellationToken>()), Times.Never);
        }

        [Test]
        public async Task ListModelsRawAsync_WithoutProviderId_FindsTheProfileByConnection()
        {
            var adapter = CreateAdapter(SettingsWithProfile(null));
            SetProviders(ConfigWithHeadersProfile());

            await adapter.ListModelsRawAsync("/v1/models", "https://api.example.com", "key", CancellationToken.None);

            Assert.That(HeaderValue(_wrapper.Requests.Single(), "X-Team"), Is.EqualTo("backend"));
        }

        [Test]
        public async Task ListModelsRawAsync_OtherBaseUrl_DoesNotSendTheActiveProfileHeaders()
        {
            var adapter = CreateAdapter(SettingsWithProfile(7));
            SetProviders(ConfigWithHeadersProfile());

            await adapter.ListModelsRawAsync("/v1/models", "https://other.example.com", "other-key", CancellationToken.None);

            var request = _wrapper.Requests.Single();
            Assert.That(HeaderValue(request, "X-Team"), Is.Null);
            Assert.That(HeaderValue(request, "X-LMLocal-Chat-Id"), Is.Null);
        }

        [Test]
        public async Task ListModelsRawAsync_OtherBaseUrl_SendsTheHeadersOfTheProfileThatServesIt()
        {
            var adapter = CreateAdapter(SettingsWithProfile(7));
            var config = ConfigWithHeadersProfile();
            config.Providers.Add(new CustomProvider
            {
                Id = 8,
                ProviderType = "ollama",
                CustomBaseUrl = "https://other.example.com/",
                CustomApiKey = "other-key",
                Headers = new Dictionary<string, string> { ["X-Team"] = "other" }
            });
            SetProviders(config);

            await adapter.ListModelsRawAsync("/v1/models", "https://other.example.com", "other-key", CancellationToken.None);

            Assert.That(HeaderValue(_wrapper.Requests.Single(), "X-Team"), Is.EqualTo("other"));
        }

        [Test]
        public async Task ListModelsRawAsync_EmptyExplicitHeaders_SendNoProfileHeaders()
        {
            var adapter = CreateAdapter(SettingsWithProfile(7));
            SetProviders(ConfigWithHeadersProfile());

            await adapter.ListModelsRawAsync("/v1/models", "https://api.example.com", "key", CancellationToken.None, headers: new Dictionary<string, string>());

            Assert.That(HeaderValue(_wrapper.Requests.Single(), "X-Team"), Is.Null);
        }

        [Test]
        public async Task ListModelsRawAsync_ProfileCannotOverrideAuthorization()
        {
            var adapter = CreateAdapter(SettingsWithProfile(7));
            SetProviders(ConfigWithProfileHeaders(new Dictionary<string, string>
            {
                ["Authorization"] = "Bearer stolen",
                ["X-Team"] = "backend"
            }));

            await adapter.ListModelsRawAsync("/v1/models", "https://api.example.com", "key", CancellationToken.None);

            Assert.That(HeaderValue(_wrapper.Requests.Single(), "Authorization"), Is.EqualTo("Bearer key"));
        }

        [Test]
        public async Task ListModelsRawAsync_ProvidersConfigFailure_StillSendsTheRequest()
        {
            var adapter = CreateAdapter(SettingsWithProfile(7));
            _providersConfigManager
                .Setup(m => m.GetAsync(It.IsAny<CancellationToken>()))
                .ThrowsAsync(new IOException("broken providers.json"));

            var json = await adapter.ListModelsRawAsync("/v1/models", "https://api.example.com", "key", CancellationToken.None);

            Assert.That(json, Is.EqualTo("{}"));
            Assert.That(HeaderValue(_wrapper.Requests.Single(), "X-Team"), Is.Null);
        }

        // =========================================================================
        // Main chat
        // =========================================================================

        [Test]
        public async Task SendChatStreamingAsync_AddsHeadersOfTheActiveProfile()
        {
            _wrapper.ResponseJson = "data: {\"choices\":[{\"delta\":{\"content\":\"hi\"}}]}\ndata: [DONE]\n";
            var adapter = CreateAdapter(SettingsWithProfile(7));
            SetProviders(ConfigWithHeadersProfile());

            using (var streaming = await adapter.SendChatStreamingAsync(
                new MessageContext(new ChatMessage[0]), new ModelContext("m"), CancellationToken.None))
            {
                Assert.That(streaming, Is.Not.Null);
                Assert.That(HeaderValue(_wrapper.Requests.Single(), "X-LMLocal-Chat-Id"), Is.EqualTo(SessionId.ToString()));
            }
        }

        [Test]
        public async Task SendChatAsync_AddsHeadersOfTheActiveProfile()
        {
            _wrapper.ResponseJson = "{\"choices\":[]}";
            var adapter = CreateAdapter(SettingsWithProfile(7));
            SetProviders(ConfigWithHeadersProfile());

            await adapter.SendChatAsync(new MessageContext(new ChatMessage[0]), new ModelContext("m"), CancellationToken.None);

            Assert.That(HeaderValue(_wrapper.Requests.Single(), "X-Team"), Is.EqualTo("backend"));
        }

        [Test]
        public async Task SendChatStreamingAsync_WithProviderContext_SendsNoProfileHeaders()
        {
            _wrapper.ResponseJson = "data: [DONE]\n";
            var adapter = CreateAdapter(SettingsWithProfile(7));
            SetProviders(ConfigWithHeadersProfile());
            var provider = new ProviderContext { ProviderType = "openai", BaseUrl = "https://api.example.com", ApiKey = "key" };

            using (var streaming = await adapter.SendChatStreamingAsync(
                new MessageContext(new ChatMessage[0]), new ModelContext("m"), provider, new List<ToolDefinition>(), CancellationToken.None))
            {
                Assert.That(HeaderValue(_wrapper.Requests.Single(), "X-Team"), Is.Null);
            }

            _providersConfigManager.Verify(m => m.GetAsync(It.IsAny<CancellationToken>()), Times.Never);
        }

        [Test]
        public async Task SendChatAsync_WithProviderContext_SendsNoProfileHeaders()
        {
            _wrapper.ResponseJson = "{\"choices\":[]}";
            var adapter = CreateAdapter(SettingsWithProfile(7));
            SetProviders(ConfigWithHeadersProfile());
            var provider = new ProviderContext { ProviderType = "openai", BaseUrl = "https://api.example.com", ApiKey = "key" };

            await adapter.SendChatAsync(
                new MessageContext(new ChatMessage[0]), new ModelContext("m"), provider, new List<ToolDefinition>(), CancellationToken.None);

            Assert.That(HeaderValue(_wrapper.Requests.Single(), "X-Team"), Is.Null);
            _providersConfigManager.Verify(m => m.GetAsync(It.IsAny<CancellationToken>()), Times.Never);
        }

        // =========================================================================
        // FIM
        // =========================================================================

        [Test]
        public async Task SendCompletionAsync_UsesHeadersOfTheContext()
        {
            _wrapper.ResponseJson = "{\"choices\":[{\"text\":\"body\"}]}";
            var adapter = CreateAdapter(SettingsWithProfile(7));
            var context = new CompletionContext
            {
                ModelId = "m",
                Prompt = "p",
                BaseUrl = "https://api.example.com",
                ApiKey = "key",
                ProviderType = "openai",
                Headers = new Dictionary<string, string> { ["X-LMLocal-Chat-Id"] = "{chat_id}" }
            };

            var result = await adapter.SendCompletionAsync(context, CancellationToken.None);

            Assert.That(result, Is.EqualTo("body"));
            Assert.That(HeaderValue(_wrapper.Requests.Single(), "X-LMLocal-Chat-Id"), Is.EqualTo(SessionId.ToString()));
            _providersConfigManager.Verify(m => m.GetAsync(It.IsAny<CancellationToken>()), Times.Never);
        }

        [Test]
        public async Task SendCompletionAsync_WithoutContextHeaders_FindsTheProfileByConnection()
        {
            _wrapper.ResponseJson = "{\"choices\":[{\"text\":\"body\"}]}";
            var adapter = CreateAdapter(SettingsWithProfile(7));
            SetProviders(ConfigWithHeadersProfile());
            var context = new CompletionContext
            {
                ModelId = "m",
                Prompt = "p",
                BaseUrl = "https://api.example.com",
                ApiKey = "key",
                ProviderType = "openai"
            };

            await adapter.SendCompletionAsync(context, CancellationToken.None);

            Assert.That(HeaderValue(_wrapper.Requests.Single(), "X-Team"), Is.EqualTo("backend"));
        }

        // =========================================================================
        // helpers
        // =========================================================================

        private OpenApiAdapter CreateAdapter(AppSettings settings)
        {
            _settingsManager.Setup(s => s.Current).Returns(settings);

            var toolQueueProvider = new Mock<IToolQueueProvider>();
            toolQueueProvider.Setup(p => p.GetMainQueue()).Returns(ToolQueue.Main(new List<ToolDefinition>()));

            return new OpenApiAdapter(
                _wrapper,
                _settingsManager.Object,
                new ApiRequestBuilder(_settingsManager.Object, toolQueueProvider.Object),
                new Mock<ITemporaryHttpClientFactory>().Object,
                _providersConfigManager.Object,
                _chatPersistenceService.Object);
        }

        private void SetProviders(ProvidersConfigFile config)
        {
            _providersConfigManager
                .Setup(m => m.GetAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync(config);
        }

        private static AppSettings SettingsWithProfile(int? providerId)
        {
            return new AppSettings
            {
                Provider = "openai",
                ProviderId = providerId,
                LmStudioBaseUrl = "https://api.example.com",
                ApiKey = "key"
            };
        }

        private static ProvidersConfigFile ConfigWithHeadersProfile()
        {
            return ConfigWithProfileHeaders(new Dictionary<string, string>
            {
                ["X-LMLocal-Chat-Id"] = "{chat_id}",
                ["X-Team"] = "backend"
            });
        }

        private static ProvidersConfigFile ConfigWithProfileHeaders(Dictionary<string, string> headers)
        {
            return new ProvidersConfigFile
            {
                DefaultProviders = new List<CustomProvider>(),
                Providers = new List<CustomProvider>
                {
                    new CustomProvider
                    {
                        Id = 7,
                        ProviderType = "openai",
                        CustomBaseUrl = "https://api.example.com",
                        CustomApiKey = "key",
                        Headers = headers
                    }
                }
            };
        }

        private static string HeaderValue(CapturedRequest request, string name)
        {
            string value;
            return request.Headers.TryGetValue(name, out value) ? value : null;
        }

        private class CapturedRequest
        {
            public Dictionary<string, string> Headers { get; set; }
        }

        private class CapturingHttpClientWrapper : IHttpClientWrapper
        {
            public List<CapturedRequest> Requests { get; } = new List<CapturedRequest>();

            public string ResponseJson { get; set; } = "{}";

            public Task<HttpResponseMessage> GetAsync(string requestUri, HttpCompletionOption completionOption = HttpCompletionOption.ResponseContentRead, CancellationToken cancellationToken = default)
            {
                return SendAsync(new HttpRequestMessage(HttpMethod.Get, requestUri), completionOption, cancellationToken);
            }

            public Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, HttpCompletionOption completionOption = HttpCompletionOption.ResponseContentRead, CancellationToken cancellationToken = default)
            {
                var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var header in request.Headers)
                    headers[header.Key] = string.Join(",", header.Value);

                Requests.Add(new CapturedRequest { Headers = headers });

                var response = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(ResponseJson, Encoding.UTF8, "application/json")
                };

                return Task.FromResult(response);
            }

            public void Dispose()
            {
            }
        }
    }
}
