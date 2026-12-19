using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Application.ModelsList;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.HttpWrapper;
using LMLocal.Infrastructure.LlmApi;
using LMLocal.Infrastructure.LlmApi.Provider;
using LMLocal.Infrastructure.Providers;
using LMLocal.Infrastructure.Security;
using LMLocal.Infrastructure.Tooling;
using Moq;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure
{
    /// <summary>The anthropic-version header in chat, the models list and Test Connection, and a version from the profile winning without duplication.</summary>
    [TestFixture]
    public class MessagesRequestHeaderTests
    {
        private const string VersionHeader = "anthropic-version";
        private const string ApiVersion = "2026-10-21";

        [Test]
        public async Task SendChatStreamingAsync_AnthropicProvider_AddsVersionHeader()
        {
            var wrapper = new CapturingWrapper();
            var adapter = CreateAdapter(wrapper, Settings("anthropicmessages", "https://api.anthropic.com", 7));

            using (await adapter.SendChatStreamingAsync(new MessageContext(new ChatMessage[0]), new ModelContext("claude-sonnet-5-5"), CancellationToken.None).ConfigureAwait(false))
            {
            }

            var request = wrapper.Requests.Single();
            Assert.That(request.Url, Is.EqualTo("https://api.anthropic.com/v1/messages"));
            Assert.That(HeaderValues(request, VersionHeader), Is.EqualTo(new[] { ApiVersion }));
        }

        [Test]
        public async Task SendChatAsync_AnthropicProvider_AddsVersionHeader()
        {
            var wrapper = new CapturingWrapper();
            var adapter = CreateAdapter(wrapper, Settings("anthropicmessages", "https://api.anthropic.com", 7));

            await adapter.SendChatAsync(new MessageContext(new ChatMessage[0]), new ModelContext("claude-sonnet-5-5"), CancellationToken.None).ConfigureAwait(false);

            Assert.That(HeaderValues(wrapper.Requests.Single(), VersionHeader), Is.EqualTo(new[] { ApiVersion }));
        }

        [Test]
        public async Task SendChatStreamingAsync_SubAgentAnthropicProvider_AddsVersionHeader()
        {
            var wrapper = new CapturingWrapper();
            var adapter = CreateAdapter(wrapper, Settings("openai", "https://api.example.com", 7));
            var provider = new ProviderContext { ProviderType = "anthropicmessages", BaseUrl = "https://api.anthropic.com", ApiKey = "sk-sub" };

            using (await adapter.SendChatStreamingAsync(new MessageContext(new ChatMessage[0]), new ModelContext("claude-sonnet-5-5"), provider, null, CancellationToken.None).ConfigureAwait(false))
            {
            }

            Assert.That(HeaderValues(wrapper.Requests.Single(), VersionHeader), Is.EqualTo(new[] { ApiVersion }));
        }

        [Test]
        public async Task SendChatStreamingAsync_OtherProvider_HasNoVersionHeader()
        {
            var wrapper = new CapturingWrapper();
            var adapter = CreateAdapter(wrapper, Settings("openai", "https://api.example.com", 7));

            using (await adapter.SendChatStreamingAsync(new MessageContext(new ChatMessage[0]), new ModelContext("m"), CancellationToken.None).ConfigureAwait(false))
            {
            }

            Assert.That(HeaderValues(wrapper.Requests.Single(), VersionHeader), Is.Empty);
        }

        [Test]
        public async Task SendChatStreamingAsync_ProfileSetsVersion_UsesItAndAddsNoSecondValue()
        {
            var wrapper = new CapturingWrapper();
            var config = ConfigWithVersionHeader("2025-01-01");
            var adapter = CreateAdapter(wrapper, Settings("anthropicmessages", "https://api.anthropic.com", 7), config);

            using (await adapter.SendChatStreamingAsync(new MessageContext(new ChatMessage[0]), new ModelContext("claude-sonnet-5-5"), CancellationToken.None).ConfigureAwait(false))
            {
            }

            Assert.That(HeaderValues(wrapper.Requests.Single(), VersionHeader), Is.EqualTo(new[] { "2025-01-01" }));
        }

        [Test]
        public async Task ListModelsRawAsync_AnthropicEndpoint_AddsVersionHeader()
        {
            var wrapper = new CapturingWrapper();
            var adapter = CreateAdapter(wrapper, Settings("anthropicmessages", "https://api.anthropic.com", 7));

            await adapter.ListModelsRawAsync(ApiEndpoints.AnthropicListModels, "https://api.anthropic.com", "sk-test", CancellationToken.None).ConfigureAwait(false);

            var request = wrapper.Requests.Single();
            Assert.That(request.Url, Is.EqualTo("https://api.anthropic.com/v1/models?limit=1000"));
            Assert.That(HeaderValues(request, VersionHeader), Is.EqualTo(new[] { ApiVersion }));
        }

        [Test]
        public async Task ListModelsRawAsync_OtherEndpoint_HasNoVersionHeader()
        {
            var wrapper = new CapturingWrapper();
            var adapter = CreateAdapter(wrapper, Settings("openai", "https://api.example.com", 7));

            await adapter.ListModelsRawAsync(ApiEndpoints.ListModels, "https://api.example.com", "sk-test", CancellationToken.None).ConfigureAwait(false);

            Assert.That(HeaderValues(wrapper.Requests.Single(), VersionHeader), Is.Empty);
        }

        [Test]
        public async Task ListModelsRawAsync_AnthropicEndpointWithProfileVersion_UsesItAndAddsNoSecondValue()
        {
            var wrapper = new CapturingWrapper();
            var config = ConfigWithVersionHeader("2025-01-01");
            var adapter = CreateAdapter(wrapper, Settings("anthropicmessages", "https://api.anthropic.com", 7), config);

            await adapter.ListModelsRawAsync(ApiEndpoints.AnthropicListModels, "https://api.anthropic.com", "sk-test", CancellationToken.None).ConfigureAwait(false);

            Assert.That(HeaderValues(wrapper.Requests.Single(), VersionHeader), Is.EqualTo(new[] { "2025-01-01" }));
        }

        [Test]
        public async Task TestConnection_AnthropicProvider_UsesAnthropicModelsEndpointWithVersionHeader()
        {
            var wrapper = new CapturingWrapper();
            var adapter = CreateAdapter(wrapper, Settings("lmstudio", "http://localhost:1234", null));
            var service = new TestConnectionService(adapter, new TestConnectionErrorClassifier());

            var result = await service.TestAsync("anthropicmessages", "https://api.anthropic.com", "sk-test", null, CancellationToken.None).ConfigureAwait(false);

            Assert.That(result.Success, Is.True);
            var request = wrapper.Requests.Single();
            Assert.That(request.Url, Is.EqualTo("https://api.anthropic.com/v1/models?limit=1000"));
            Assert.That(HeaderValues(request, VersionHeader), Is.EqualTo(new[] { ApiVersion }));
        }

        private static AppSettings Settings(string provider, string baseUrl, int? providerId)
        {
            return new AppSettings
            {
                Provider = provider,
                ProviderId = providerId,
                LmStudioBaseUrl = baseUrl,
                ApiKey = "sk-test",
                StreamInactivityTimeoutSeconds = 0
            };
        }

        private static ProvidersConfigFile ConfigWithVersionHeader(string version)
        {
            return new ProvidersConfigFile
            {
                DefaultProviders = new List<CustomProvider>(),
                Providers = new List<CustomProvider>
                {
                    new CustomProvider
                    {
                        Id = 7,
                        ProviderType = "anthropicmessages",
                        CustomBaseUrl = "https://api.anthropic.com",
                        CustomApiKey = "sk-test",
                        Headers = new Dictionary<string, string> { ["Anthropic-Version"] = version }
                    }
                }
            };
        }

        private static OpenApiAdapter CreateAdapter(CapturingWrapper wrapper, AppSettings settings, ProvidersConfigFile config = null)
        {
            var settingsManager = new Mock<ISettingsManager>();
            settingsManager.Setup(s => s.Current).Returns(settings);

            var queue = new Mock<IToolQueueProvider>();
            queue.Setup(q => q.GetMainQueue()).Returns(ToolQueue.Main(new List<ToolDefinition>()));

            Mock<IProvidersConfigManager> providersConfigManager = null;
            if (config != null)
            {
                providersConfigManager = new Mock<IProvidersConfigManager>();
                providersConfigManager.Setup(m => m.GetAsync(It.IsAny<CancellationToken>())).ReturnsAsync(config);
            }

            return OpenApiAdapterTestFactory.Create(
                wrapper,
                settingsManager.Object,
                toolQueueProvider: queue.Object,
                providersConfigManager: providersConfigManager?.Object);
        }

        private static string[] HeaderValues(CapturedRequest request, string name)
        {
            return request.Headers.TryGetValue(name, out var values) ? values.ToArray() : new string[0];
        }

        private sealed class CapturedRequest
        {
            public string Url { get; set; }

            public Dictionary<string, List<string>> Headers { get; set; }
        }

        private sealed class CapturingWrapper : IHttpClientWrapper
        {
            public List<CapturedRequest> Requests { get; } = new List<CapturedRequest>();

            public Task<HttpResponseMessage> GetAsync(string requestUri, HttpCompletionOption completionOption = HttpCompletionOption.ResponseContentRead, CancellationToken cancellationToken = default)
            {
                return SendAsync(new HttpRequestMessage(HttpMethod.Get, requestUri), completionOption, cancellationToken);
            }

            public Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, HttpCompletionOption completionOption = HttpCompletionOption.ResponseContentRead, CancellationToken cancellationToken = default)
            {
                var headers = new Dictionary<string, List<string>>(System.StringComparer.OrdinalIgnoreCase);
                foreach (var header in request.Headers)
                    headers[header.Key] = header.Value.ToList();

                Requests.Add(new CapturedRequest
                {
                    Url = request.RequestUri?.ToString(),
                    Headers = headers
                });

                var response = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("{\"stop_reason\":\"end_turn\",\"content\":[]}", Encoding.UTF8, "application/json")
                };

                return Task.FromResult(response);
            }

            public void Dispose()
            {
            }
        }
    }
}
