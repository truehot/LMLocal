using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.HttpWrapper;
using LMLocal.Infrastructure.LlmApi;
using LMLocal.Infrastructure.Tooling;
using Moq;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure
{
    /// <summary>
    /// Checks the API key of an explicit provider connection: an empty key sends no Authorization header, a missing key uses the main chat key.
    /// </summary>
    [TestFixture]
    public class OpenApiAdapterProviderApiKeyTests
    {
        private CapturingHttpClientWrapper _wrapper;
        private Mock<ISettingsManager> _settingsManager;

        [SetUp]
        public void SetUp()
        {
            _wrapper = new CapturingHttpClientWrapper();
            _settingsManager = new Mock<ISettingsManager>();
            _settingsManager.Setup(s => s.Current).Returns(new AppSettings
            {
                Provider = "openai",
                LmStudioBaseUrl = "https://api.example.com",
                ApiKey = "settings-key"
            });
        }

        [Test]
        public async Task SendChatAsync_EmptyApiKey_SendsNoAuthorizationHeader()
        {
            var adapter = CreateAdapter();
            var provider = new ProviderContext { ProviderType = "openai", BaseUrl = "https://api.example.com", ApiKey = string.Empty };

            await adapter.SendChatAsync(
                new MessageContext(new ChatMessage[0]), new ModelContext("m"), provider, new List<ToolDefinition>(), CancellationToken.None);

            Assert.That(AuthorizationHeader(), Is.Null);
        }

        [Test]
        public async Task SendChatAsync_NullApiKey_UsesTheSettingsKey()
        {
            var adapter = CreateAdapter();
            var provider = new ProviderContext { ProviderType = "openai", BaseUrl = "https://api.example.com", ApiKey = null };

            await adapter.SendChatAsync(
                new MessageContext(new ChatMessage[0]), new ModelContext("m"), provider, new List<ToolDefinition>(), CancellationToken.None);

            Assert.That(AuthorizationHeader(), Is.EqualTo("Bearer settings-key"));
        }

        [Test]
        public async Task SendChatAsync_OwnApiKey_WinsOverTheSettingsKey()
        {
            var adapter = CreateAdapter();
            var provider = new ProviderContext { ProviderType = "openai", BaseUrl = "https://api.example.com", ApiKey = "own-key" };

            await adapter.SendChatAsync(
                new MessageContext(new ChatMessage[0]), new ModelContext("m"), provider, new List<ToolDefinition>(), CancellationToken.None);

            Assert.That(AuthorizationHeader(), Is.EqualTo("Bearer own-key"));
        }

        private OpenApiAdapter CreateAdapter()
        {
            var toolQueueProvider = new Mock<IToolQueueProvider>();
            toolQueueProvider.Setup(p => p.GetMainQueue()).Returns(ToolQueue.Main(new List<ToolDefinition>()));

            return OpenApiAdapterTestFactory.Create(
                _wrapper,
                _settingsManager.Object,
                toolQueueProvider: toolQueueProvider.Object);
        }

        private string AuthorizationHeader()
        {
            if (_wrapper.Requests.Count == 0)
                return null;

            string value;
            return _wrapper.Requests[_wrapper.Requests.Count - 1].Headers.TryGetValue("Authorization", out value) ? value : null;
        }

        private class CapturedRequest
        {
            public Dictionary<string, string> Headers { get; set; }
        }

        private class CapturingHttpClientWrapper : IHttpClientWrapper
        {
            public List<CapturedRequest> Requests { get; } = new List<CapturedRequest>();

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
                    Content = new StringContent("{\"choices\":[]}", Encoding.UTF8, "application/json")
                };

                return Task.FromResult(response);
            }

            public void Dispose()
            {
            }
        }
    }
}
