using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Application.Chat;
using LMLocal.Application.ChatSessionStream;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.LlmApi.Provider;
using LMLocal.Infrastructure.ModelsConfig;
using LMLocal.Infrastructure.Streaming;
using LMLocal.Infrastructure.Tooling;
using Moq;

namespace LMLocal.Tests.Unit.Infrastructure
{
    /// <summary>Runs real streaming rounds over the adapter with scripted SSE answers; shared by the protocol tests.</summary>
    internal sealed class ProtocolRoundFixture
    {
        /// <summary>Answers each HTTP request with the next scripted body and keeps the request bodies for assertions.</summary>
        public sealed class SequenceHandler : HttpMessageHandler
        {
            private readonly Queue<string> _streams;
            private readonly List<string> _bodies = new List<string>();

            public SequenceHandler(params string[] streams)
            {
                _streams = new Queue<string>(streams);
            }

            public IReadOnlyList<string> Bodies => _bodies;

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                _bodies.Add(request.Content == null ? null : await request.Content.ReadAsStringAsync().ConfigureAwait(false));
                string body = _streams.Count > 0 ? _streams.Dequeue() : string.Empty;

                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(body, Encoding.UTF8, "text/event-stream")
                };
            }
        }

        private sealed class RealProcessorFactory : IStreamProcessorFactory
        {
            private readonly ISettingsManager _settingsManager;

            public RealProcessorFactory(ISettingsManager settingsManager)
            {
                _settingsManager = settingsManager;
            }

            public IStreamProcessor Create(string modelId)
            {
                return new StreamProcessor(new TokenSpeedCalculator(10), _settingsManager);
            }
        }

        private readonly Mock<IToolQueueProvider> _queue;

        public AppSettings Settings { get; }

        public SequenceHandler Handler { get; }

        public ChatHistoryManager History { get; }

        public StreamingRoundService Service { get; }

        private ProtocolRoundFixture(string provider, string baseUrl, string[] streams)
        {
            Handler = new SequenceHandler(streams);

            Settings = new AppSettings
            {
                Provider = provider,
                LmStudioBaseUrl = baseUrl,
                ApiKey = "sk-test",
                ProviderId = 7,
                EnableAiTools = true,
                StreamInactivityTimeoutSeconds = 0
            };

            var settingsManager = new Mock<ISettingsManager>();
            settingsManager.Setup(s => s.Current).Returns(Settings);
            settingsManager.Setup(s => s.BatchIntervalMs).Returns(1);
            settingsManager.Setup(s => s.SystemPrompt).Returns("You are helpful.");

            var persistence = new Mock<IChatPersistenceService>();
            persistence.Setup(p => p.SaveLastMessageAsync(It.IsAny<ChatMessage>(), It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
            persistence.Setup(p => p.SaveMessagesAsync(It.IsAny<IEnumerable<ChatMessage>>(), It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
            persistence.Setup(p => p.StartSessionWithMessagesAsync(It.IsAny<IReadOnlyList<ChatMessage>>(), It.IsAny<bool>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);

            History = new ChatHistoryManager(settingsManager.Object, persistence.Object, new ProviderPolicy());

            _queue = new Mock<IToolQueueProvider>();
            SetTools("read_file_lines", "find_files");

            var adapter = OpenApiAdapterTestFactory.Create(
                new TestHttpClientWrapper(new HttpClient(Handler)),
                settingsManager.Object,
                toolQueueProvider: _queue.Object);

            var modelsConfig = new Mock<IModelsConfigManager>();
            modelsConfig.Setup(m => m.GetAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new ModelsConfigFile { Models = new List<ModelDefinition>() });

            Service = new StreamingRoundService(
                adapter,
                settingsManager.Object,
                new RealProcessorFactory(settingsManager.Object),
                modelsConfig.Object,
                _queue.Object);
        }

        /// <summary>Creates a fixture that serves the given provider and base URL with the scripted streams in order.</summary>
        public static ProtocolRoundFixture Create(string provider, string baseUrl, params string[] streams)
        {
            return new ProtocolRoundFixture(provider, baseUrl, streams);
        }

        /// <summary>Changes the tools the main chat sends, which changes the request prefix as well.</summary>
        public void SetTools(params string[] names)
        {
            var definitions = new List<ToolDefinition>();
            foreach (var name in names)
                definitions.Add(new ToolDefinition { Name = name });

            _queue.Setup(q => q.GetMainQueue()).Returns(ToolQueue.Main(definitions));
        }
    }
}
