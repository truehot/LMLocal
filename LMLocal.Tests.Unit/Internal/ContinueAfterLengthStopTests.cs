using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Application.Chat;
using LMLocal.Application.ChatSession;
using LMLocal.Application.ChatSessionStream;
using LMLocal.Application.SubAgents;
using LMLocal.Application.Tool;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.LlmApi;
using LMLocal.Infrastructure.LlmApi.Provider;
using LMLocal.Infrastructure.LlmApi.Responses;
using LMLocal.Infrastructure.ModelsConfig;
using Moq;
using NUnit.Framework;

namespace LMLocal.Tests.Unit
{
    /// <summary>
    /// Continue after two length stops, on the real history, calibration, rounds, orchestrator and compactor; only the model is faked.
    /// </summary>
    [TestFixture]
    public class ContinueAfterLengthStopTests
    {
        private const string FirstPart = "FIRST PART ";

        private static readonly string Question = "QUESTION " + new string('q', 3600);

        private Queue<StreamCompletionResult> _rounds;
        private List<List<ChatMessage>> _requests;
        private string _summaryInput;
        private ChatHistoryManager _history;
        private ContextCalibration _calibration;
        private ChatSessionOrchestrator _orchestrator;

        [SetUp]
        public void SetUp()
        {
            _rounds = new Queue<StreamCompletionResult>();
            _requests = new List<List<ChatMessage>>();
            _summaryInput = null;
            _calibration = new ContextCalibration();

            var settings = new Mock<ISettingsManager>();
            settings.Setup(s => s.Current).Returns(new AppSettings { EnableHistoryCompaction = true, Provider = "lmstudio" });
            settings.Setup(s => s.SystemPrompt).Returns("system");
            settings.Setup(s => s.BatchIntervalMs).Returns(100);

            var persistence = new Mock<IChatPersistenceService>();
            persistence
                .Setup(p => p.StartSessionWithMessagesAsync(It.IsAny<IReadOnlyList<ChatMessage>>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(true);
            _history = new ChatHistoryManager(settings.Object, persistence.Object, new ProviderPolicy());

            var client = new Mock<IOpenApiAdapter>();
            client
                .Setup(c => c.SendChatStreamingAsync(It.IsAny<MessageContext>(), It.IsAny<ModelContext>(), It.IsAny<CancellationToken>()))
                .Returns<MessageContext, ModelContext, CancellationToken>((context, model, ct) =>
                {
                    _requests.Add(context.Input.ToList());
                    return Task.FromResult(new StreamingResponse(
                        new MemoryStream(),
                        new System.Net.Http.HttpResponseMessage(),
                        new System.Net.Http.HttpRequestMessage(),
                        new System.Net.Http.StringContent("")));
                });
            client
                .Setup(c => c.SendChatAsync(It.IsAny<MessageContext>(), It.IsAny<ModelContext>(), It.IsAny<CancellationToken>()))
                .Returns<MessageContext, ModelContext, CancellationToken>((context, model, ct) =>
                {
                    _summaryInput = (string)context.Input[1].Content;
                    return Task.FromResult(new ChatCompletionResult { Text = "SUMMARY", FinishReason = "stop" });
                });

            var processor = new Mock<IStreamProcessor>();
            processor
                .Setup(p => p.ProcessStreamAsync(
                    It.IsAny<Stream>(),
                    It.IsAny<ISseParser>(),
                    It.IsAny<CancellationToken>(),
                    It.IsAny<Func<TextStreamChunk, TokenGenerationStats, Task>>(),
                    It.IsAny<int>()))
                .Returns(() => Task.FromResult(_rounds.Dequeue()));
            var processors = new Mock<IStreamProcessorFactory>();
            processors.Setup(f => f.Create(It.IsAny<string>())).Returns(processor.Object);

            var models = new Mock<IModelsConfigManager>();
            models
                .Setup(m => m.GetAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync(new ModelsConfigFile { Models = new List<ModelDefinition>() });

            var rounds = new StreamingRoundService(client.Object, settings.Object, processors.Object, models.Object);
            var activeModel = new Mock<IActiveModelContext>().Object;

            _orchestrator = new ChatSessionOrchestrator(
                new ChatStreamService(rounds, _history, _calibration, settings.Object),
                new HistoryCompactor(_history, client.Object, settings.Object, activeModel, _calibration, models.Object),
                _history,
                new ChatToolRoundRunner(
                    new Mock<IToolExecutionManager>().Object,
                    new Mock<IToolRoundSnapshots>().Object,
                    new Mock<ISubAgentsParallelPolicy>().Object,
                    new Mock<ISubAgentsParallelRunner>().Object,
                    new Mock<IToolApprovalService>().Object,
                    null),
                new ChatUsageWriter(new Mock<IUsageRecorder>().Object, settings.Object, activeModel),
                new Mock<IProjectInstructionsProvider>().Object,
                new LastExchangeReplacer(_history, new Mock<IToolRoundSnapshots>().Object));
        }

        private static StreamCompletionResult Round(string text, string finishReason, int promptTokens, int completionTokens)
        {
            return new StreamCompletionResult
            {
                ContentResponse = text,
                FinishReason = finishReason,
                ToolCalls = new List<ToolCallRecord>(),
                TokenUsage = new TokenUsageMetadata { PromptTokens = promptTokens, CompletionTokens = completionTokens }
            };
        }

        private Task SendAsync(string prompt)
        {
            return _orchestrator.RunSessionAsync(
                new GenerateStreamContext { Prompt = prompt, ModelId = "m" }, message => Task.CompletedTask, CancellationToken.None);
        }

        [TestCase("")]
        [TestCase("second part")]
        public async Task SecondLengthStop_CompactsTheFirstPartAndFinishesTheAnswer(string secondPart)
        {
            _rounds.Enqueue(Round(FirstPart + new string('f', 12000), "length", 910, 3010));
            _rounds.Enqueue(Round(secondPart, "length", 3920, 176));
            _rounds.Enqueue(Round("the rest", "stop", 950, 10));

            await SendAsync(Question);
            Assert.That(_requests, Has.Count.EqualTo(1), "one length stop does not tell the window yet");

            await SendAsync(string.Empty);

            Assert.That(_calibration.ErrorContextLength, Is.EqualTo(4096));
            Assert.That(_summaryInput, Does.Contain(FirstPart), "the first part must reach the summary");
            Assert.That(_requests, Has.Count.EqualTo(3), "the round must be retried once");

            var retried = _requests[2].Where(m => m.Role != "system").Select(m => (string)m.Content).ToList();
            Assert.That(retried, Is.EqualTo(new[] { Question, "Progress so far: SUMMARY" }),
                "the retry must carry the progress behind the question");
            Assert.That(_history.GetHistoryCopy().Last().Content, Is.EqualTo("the rest"));
        }
    }
}
