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
    /// <summary>Who decides about the tools of a request: the adapter reads the setting and the main chat queue, the protocol only formats what it is given.</summary>
    [TestFixture]
    public class OpenApiAdapterToolsTests
    {
        private class CapturingHandler : HttpMessageHandler
        {
            public string Body { get; private set; }

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                Body = request.Content?.ReadAsStringAsync().GetAwaiter().GetResult();
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}", Encoding.UTF8, "application/json") });
            }
        }

        private static Mock<IToolQueueProvider> Queue(params string[] names)
        {
            var definitions = new List<ToolDefinition>();
            foreach (var name in names)
                definitions.Add(new ToolDefinition { Name = name });

            var mock = new Mock<IToolQueueProvider>();
            mock.Setup(p => p.GetMainQueue()).Returns(ToolQueue.Main(definitions));
            return mock;
        }

        private static Mock<ISettingsManager> Settings(bool enableTools)
        {
            var mock = new Mock<ISettingsManager>();
            mock.Setup(s => s.Current).Returns(new AppSettings { EnableAiTools = enableTools, LmStudioBaseUrl = "http://localhost:1234" });
            return mock;
        }

        [Test]
        public async Task SendChatStreamingAsync_ToolsDisabled_RequestHasNoTools()
        {
            var handler = new CapturingHandler();
            var queue = Queue("read_file_lines");
            var adapter = OpenApiAdapterTestFactory.Create(
                new TestHttpClientWrapper(new HttpClient(handler)),
                Settings(enableTools: false).Object,
                toolQueueProvider: queue.Object);

            using (await adapter.SendChatStreamingAsync(new MessageContext(new ChatMessage[0]), new ModelContext("m"), CancellationToken.None))
            {
            }

            Assert.That(handler.Body, Does.Not.Contain("\"tools\""));
            queue.Verify(q => q.GetMainQueue(), Times.Never);
        }

        [Test]
        public async Task SendChatStreamingAsync_ToolsEnabled_RequestCarriesMainQueue()
        {
            var handler = new CapturingHandler();
            var queue = Queue("read_file_lines");
            var adapter = OpenApiAdapterTestFactory.Create(
                new TestHttpClientWrapper(new HttpClient(handler)),
                Settings(enableTools: true).Object,
                toolQueueProvider: queue.Object);

            using (await adapter.SendChatStreamingAsync(new MessageContext(new ChatMessage[0]), new ModelContext("m"), CancellationToken.None))
            {
            }

            Assert.That(handler.Body, Does.Contain("\"tools\""));
            Assert.That(handler.Body, Does.Contain("read_file_lines"));
        }

        [Test]
        public async Task SendChatAsync_MainChat_RequestHasNoToolsEvenWhenEnabled()
        {
            var handler = new CapturingHandler();
            var queue = Queue("read_file_lines");
            var adapter = OpenApiAdapterTestFactory.Create(
                new TestHttpClientWrapper(new HttpClient(handler)),
                Settings(enableTools: true).Object,
                toolQueueProvider: queue.Object);

            await adapter.SendChatAsync(new MessageContext(new ChatMessage[0]), new ModelContext("m"), CancellationToken.None);

            Assert.That(handler.Body, Does.Not.Contain("\"tools\""));
            queue.Verify(q => q.GetMainQueue(), Times.Never);
        }

        [Test]
        public async Task SendChatStreamingAsync_SubAgent_RequestCarriesOnlyItsTools()
        {
            var handler = new CapturingHandler();
            var queue = Queue("main_tool");
            var adapter = OpenApiAdapterTestFactory.Create(
                new TestHttpClientWrapper(new HttpClient(handler)),
                Settings(enableTools: true).Object,
                toolQueueProvider: queue.Object);

            var tools = new List<ToolDefinition> { new ToolDefinition { Name = "subagent_tool" } };
            var provider = new ProviderContext { ProviderType = "lmstudio", BaseUrl = "http://localhost:1234" };

            using (await adapter.SendChatStreamingAsync(new MessageContext(new ChatMessage[0]), new ModelContext("m"), provider, tools, CancellationToken.None))
            {
            }

            Assert.That(handler.Body, Does.Contain("subagent_tool"));
            Assert.That(handler.Body, Does.Not.Contain("main_tool"));
            queue.Verify(q => q.GetMainQueue(), Times.Never);
        }
    }
}
