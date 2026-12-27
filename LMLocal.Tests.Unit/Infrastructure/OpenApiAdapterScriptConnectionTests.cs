using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.HttpWrapper;
using LMLocal.Infrastructure.LlmApi;
using LMLocal.Infrastructure.Providers;
using Moq;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure
{
    /// <summary>Tests of an explicit provider connection: its headers reach the request, and the list of models without a chat connection sends no chat key, takes no address of the chat and never asks the profiles of the chat for headers.</summary>
    [TestFixture]
    public class OpenApiAdapterScriptConnectionTests
    {
        private const string CompletionJson =
            "{\"id\":\"c\",\"object\":\"chat.completion\",\"created\":1,\"model\":\"m\",\"choices\":[{\"index\":0,\"message\":{\"role\":\"assistant\",\"content\":\"ok\"},\"finish_reason\":\"stop\"}],\"usage\":{\"prompt_tokens\":1,\"completion_tokens\":1,\"total_tokens\":2}}";

        private Mock<IHttpClientWrapper> _http;
        private Mock<ISettingsManager> _settings;
        private Mock<IProvidersConfigManager> _providers;
        private List<HttpRequestMessage> _requests;

        [SetUp]
        public void SetUp()
        {
            _requests = new List<HttpRequestMessage>();

            _http = new Mock<IHttpClientWrapper>();
            _http
                .Setup(h => h.SendAsync(It.IsAny<HttpRequestMessage>(), It.IsAny<HttpCompletionOption>(), It.IsAny<CancellationToken>()))
                .Returns((HttpRequestMessage request, HttpCompletionOption option, CancellationToken token) =>
                {
                    _requests.Add(request);
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(request.Method == HttpMethod.Get ? "{\"data\":[]}" : CompletionJson)
                    });
                });

            _settings = new Mock<ISettingsManager>();
            _settings.Setup(s => s.Current).Returns(new AppSettings { ApiKey = "sk-chat", LmStudioBaseUrl = "http://chat-host:1234" });

            _providers = new Mock<IProvidersConfigManager>();
            _providers.Setup(p => p.GetAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new ProvidersConfigFile
            {
                Providers = new List<CustomProvider>
                {
                    new CustomProvider
                    {
                        ProviderType = "lmstudio",
                        CustomBaseUrl = "http://localhost:1234",
                        Headers = new Dictionary<string, string> { ["X-Profile"] = "chat" }
                    }
                }
            });
        }

        private OpenApiAdapter CreateAdapter()
        {
            return OpenApiAdapterTestFactory.Create(_http.Object, _settings.Object, providersConfigManager: _providers.Object);
        }

        private static bool HasHeader(HttpRequestMessage request, string name)
        {
            return request.Headers.TryGetValues(name, out IEnumerable<string> values) && values != null;
        }

        [Test]
        public void ListModels_WithoutChatConnection_ThrowsForAnEmptyAddress()
        {
            Assert.ThrowsAsync<InvalidOperationException>(async () =>
                await CreateAdapter().ListModelsForScriptsAsync("/v1/models", "", "k", CancellationToken.None));
        }

        [Test]
        public async Task ListModels_WithoutChatConnection_SendsNoChatKeyAndNoChatProfileHeaders()
        {
            await CreateAdapter().ListModelsForScriptsAsync("/v1/models", "http://localhost:1234", "", CancellationToken.None);

            HttpRequestMessage request = _requests.Single();
            Assert.That(request.RequestUri, Is.EqualTo(new Uri("http://localhost:1234/v1/models")));
            Assert.That(request.Headers.Authorization, Is.Null, "the chat key must not go to another server");
            Assert.That(HasHeader(request, "X-Profile"), Is.False, "the headers of a chat profile are not used");
        }

        [Test]
        public async Task ListModels_WithChatConnection_StillTakesTheChatKeyAndProfileHeaders()
        {
            await CreateAdapter().ListModelsRawAsync("/v1/models", "http://localhost:1234", "", CancellationToken.None);

            HttpRequestMessage request = _requests.Single();
            Assert.That(request.Headers.Authorization, Is.Not.Null);
            Assert.That(request.Headers.Authorization.Parameter, Is.EqualTo("sk-chat"));
            Assert.That(HasHeader(request, "X-Profile"), Is.True);
        }

        [Test]
        public async Task ListModels_WithoutChatConnection_UsesOnlyTheHeadersPassedIn()
        {
            await CreateAdapter().ListModelsForScriptsAsync(
                "/v1/models",
                "http://localhost:1234",
                "sk-script",
                CancellationToken.None,
                new Dictionary<string, string> { ["X-Title"] = "scripts" });

            HttpRequestMessage request = _requests.Single();
            Assert.That(request.Headers.Authorization.Parameter, Is.EqualTo("sk-script"));
            Assert.That(HasHeader(request, "X-Title"), Is.True);
            Assert.That(HasHeader(request, "X-Profile"), Is.False, "a foreign profile's headers are never sent");
        }

        [Test]
        public async Task SendChat_WithExplicitConnection_SendsItsHeaders()
        {
            var provider = new ProviderContext
            {
                ProviderType = "lmstudio",
                BaseUrl = "http://localhost:1234",
                ApiKey = "sk-script",
                Headers = new Dictionary<string, string> { ["X-Title"] = "scripts" }
            };

            await CreateAdapter().SendChatAsync(
                new MessageContext(new List<ChatMessage>(), "system"),
                new ModelContext("model"),
                provider,
                new List<ToolDefinition>(),
                CancellationToken.None);

            HttpRequestMessage request = _requests.Single();
            Assert.That(request.Headers.Authorization.Parameter, Is.EqualTo("sk-script"));
            Assert.That(HasHeader(request, "X-Title"), Is.True);
            Assert.That(HasHeader(request, "X-Profile"), Is.False);
        }

        [Test]
        public async Task SendChat_WithExplicitConnectionWithoutHeaders_SendsNoProfileHeaders()
        {
            var provider = new ProviderContext
            {
                ProviderType = "lmstudio",
                BaseUrl = "http://localhost:1234",
                ApiKey = "sk-script"
            };

            await CreateAdapter().SendChatAsync(
                new MessageContext(new List<ChatMessage>(), "system"),
                new ModelContext("model"),
                provider,
                new List<ToolDefinition>(),
                CancellationToken.None);

            HttpRequestMessage request = _requests.Single();
            Assert.That(request.RequestUri, Is.EqualTo(new Uri("http://localhost:1234/v1/chat/completions")));
            Assert.That(HasHeader(request, "X-Profile"), Is.False);
        }
    }
}
