using System.Collections.Generic;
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
using LMLocal.Infrastructure.LlmApi.Protocols.ChatCompletions;
using LMLocal.Infrastructure.LlmApi.Protocols.OpenAiResponses;
using LMLocal.Infrastructure.Tooling;
using Moq;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure
{
    /// <summary>How the adapter sends each call: response read mode, endpoint of the provider, and what the streaming response carries.</summary>
    [TestFixture]
    public class OpenApiAdapterRequestTests
    {
        private string _url;
        private HttpCompletionOption? _completionOption;
        private AppSettings _settings;

        [SetUp]
        public void SetUp()
        {
            _url = null;
            _completionOption = null;
            _settings = new AppSettings { Provider = "lmstudio", LmStudioBaseUrl = "http://localhost:1234" };
        }

        private OpenApiAdapter CreateAdapter(IToolQueueProvider toolQueueProvider = null)
        {
            var wrapper = new Mock<IHttpClientWrapper>();
            wrapper
                .Setup(w => w.SendAsync(It.IsAny<HttpRequestMessage>(), It.IsAny<HttpCompletionOption>(), It.IsAny<CancellationToken>()))
                .Callback<HttpRequestMessage, HttpCompletionOption, CancellationToken>((request, option, token) =>
                {
                    _url = request.RequestUri.ToString();
                    _completionOption = option;
                })
                .ReturnsAsync(() => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}", Encoding.UTF8, "application/json") });

            var settingsManager = new Mock<ISettingsManager>();
            settingsManager.Setup(s => s.Current).Returns(_settings);

            return OpenApiAdapterTestFactory.Create(wrapper.Object, settingsManager.Object, toolQueueProvider: toolQueueProvider);
        }

        private static MessageContext EmptyMessages()
        {
            return new MessageContext(new ChatMessage[0]);
        }

        [Test]
        public async Task SendChatStreamingAsync_ReadsHeadersOnly()
        {
            using (await CreateAdapter().SendChatStreamingAsync(EmptyMessages(), new ModelContext("m"), CancellationToken.None))
            {
            }

            Assert.That(_completionOption, Is.EqualTo(HttpCompletionOption.ResponseHeadersRead), "a buffered stream reaches the chat only when the answer is complete");
        }

        [Test]
        public async Task SendChatStreamingAsync_SubAgent_ReadsHeadersOnly()
        {
            var provider = new ProviderContext { ProviderType = "openai", BaseUrl = "https://api.example.com", ApiKey = "sk-sub" };

            using (await CreateAdapter().SendChatStreamingAsync(EmptyMessages(), new ModelContext("m"), provider, null, CancellationToken.None))
            {
            }

            Assert.That(_completionOption, Is.EqualTo(HttpCompletionOption.ResponseHeadersRead));
        }

        [Test]
        public async Task SendChatAsync_ReadsHeadersOnly()
        {
            await CreateAdapter().SendChatAsync(EmptyMessages(), new ModelContext("m"), CancellationToken.None);

            Assert.That(_completionOption, Is.EqualTo(HttpCompletionOption.ResponseHeadersRead));
        }

        [Test]
        public async Task ListModelsRawAsync_ReadsHeadersOnly()
        {
            await CreateAdapter().ListModelsRawAsync("/v1/models", "http://localhost:1234", null, CancellationToken.None);

            Assert.That(_completionOption, Is.EqualTo(HttpCompletionOption.ResponseHeadersRead));
        }

        [Test]
        public async Task SendCompletionAsync_ReadsWholeContent()
        {
            var context = new CompletionContext { ModelId = "m", Prompt = "int ", BaseUrl = "http://localhost:1234", ProviderType = "lmstudio" };

            await CreateAdapter().SendCompletionAsync(context, CancellationToken.None);

            Assert.That(_completionOption, Is.EqualTo(HttpCompletionOption.ResponseContentRead));
        }

        [TestCase("gemini", "deepseek", "https://api.example.com/chat/completions")]
        [TestCase("deepseek", "gemini", "https://api.example.com/v1beta/openai/chat/completions")]
        [TestCase("gemini", "openai", "https://api.example.com/v1/chat/completions")]
        public async Task SendChatStreamingAsync_SubAgent_UsesTheEndpointOfItsOwnProvider(string mainProvider, string subAgentProvider, string expectedUrl)
        {
            _settings.Provider = mainProvider;
            var provider = new ProviderContext { ProviderType = subAgentProvider, BaseUrl = "https://api.example.com", ApiKey = "sk-sub" };

            using (await CreateAdapter().SendChatStreamingAsync(EmptyMessages(), new ModelContext("m"), provider, null, CancellationToken.None))
            {
            }

            Assert.That(_url, Is.EqualTo(expectedUrl));
        }

        [Test]
        public async Task SendChatAsync_SubAgent_UsesTheEndpointOfItsOwnProvider()
        {
            _settings.Provider = "gemini";
            var provider = new ProviderContext { ProviderType = "deepseek", BaseUrl = "https://api.example.com", ApiKey = "sk-sub" };

            await CreateAdapter().SendChatAsync(EmptyMessages(), new ModelContext("m"), provider, null, CancellationToken.None);

            Assert.That(_url, Is.EqualTo("https://api.example.com/chat/completions"));
        }

        [Test]
        public async Task SendChatStreamingAsync_SubAgentWithoutProviderType_UsesTheSettingsProvider()
        {
            _settings.Provider = "deepseek";
            var provider = new ProviderContext { BaseUrl = "https://api.example.com" };

            using (await CreateAdapter().SendChatStreamingAsync(EmptyMessages(), new ModelContext("m"), provider, null, CancellationToken.None))
            {
            }

            Assert.That(_url, Is.EqualTo("https://api.example.com/chat/completions"));
        }

        [Test]
        public async Task SendChatStreamingAsync_ResponseCarriesParserAndReasoningEchoSize()
        {
            _settings.EnableAiTools = true;
            var queue = new Mock<IToolQueueProvider>();
            queue.Setup(q => q.GetMainQueue()).Returns(ToolQueue.Main(new List<ToolDefinition> { new ToolDefinition { Name = "read_file_lines" } }));
            var messages = new MessageContext(new[] { new ChatMessage("assistant", "answer") { ReasoningContent = "think" } });

            using (var streaming = await CreateAdapter(queue.Object).SendChatStreamingAsync(messages, new ModelContext("m", echoReasoning: true), CancellationToken.None))
            {
                Assert.That(streaming.Parser, Is.InstanceOf<ChatCompletionsSseParser>());
                Assert.That(streaming.ReasoningEchoChars, Is.EqualTo(5));
            }
        }

        [Test]
        public async Task SendChatStreamingAsync_ResponsesProvider_UsesResponsesEndpointAndParser()
        {
            _settings.Provider = "openairesponses";
            _settings.LmStudioBaseUrl = "https://api.openai.com";

            using (var streaming = await CreateAdapter().SendChatStreamingAsync(EmptyMessages(), new ModelContext("m"), CancellationToken.None))
            {
                Assert.That(_url, Is.EqualTo("https://api.openai.com/v1/responses"));
                Assert.That(streaming.Parser, Is.InstanceOf<ResponsesSseParser>());
            }
        }

        [TestCase("openai", "openairesponses", "https://api.example.com/v1/responses")]
        [TestCase("openairesponses", "openai", "https://api.example.com/v1/chat/completions")]
        public async Task SendChatStreamingAsync_SubAgent_UsesTheProtocolOfItsOwnProvider(string mainProvider, string subAgentProvider, string expectedUrl)
        {
            _settings.Provider = mainProvider;
            var provider = new ProviderContext { ProviderType = subAgentProvider, BaseUrl = "https://api.example.com", ApiKey = "sk-sub" };

            using (var streaming = await CreateAdapter().SendChatStreamingAsync(EmptyMessages(), new ModelContext("m"), provider, null, CancellationToken.None))
            {
                Assert.That(_url, Is.EqualTo(expectedUrl));
                Assert.That(streaming.Parser, subAgentProvider == "openairesponses"
                    ? Is.InstanceOf<ResponsesSseParser>()
                    : Is.InstanceOf<ChatCompletionsSseParser>());
            }
        }
    }
}
