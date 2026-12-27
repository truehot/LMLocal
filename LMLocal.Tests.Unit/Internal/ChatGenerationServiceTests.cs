using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Application.Autocompletions;
using LMLocal.Application.Chat;
using LMLocal.Application.ChatSessionStream;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.LlmApi;
using LMLocal.Infrastructure.LlmApi.Responses;
using LMLocal.Infrastructure.ModelsConfig;
using Moq;
using NUnit.Framework;

namespace LMLocal.Tests.Unit
{
    [TestFixture]
    public class ChatGenerationServiceTests
    {
        private Mock<IOpenApiAdapter> _clientMock;
        private Mock<IChatHistoryManager> _historyMock;
        private Mock<IHistoryCompactor> _compactorMock;
        private Mock<ISettingsManager> _settingsMock;
        private Mock<IStreamProcessor> _mockProcessor;
        private Mock<IStreamProcessorFactory> _mockFactory;
        private Mock<IModelsConfigManager> _modelsConfigMock;
        private ChatStreamService _service;

        [SetUp]
        public void SetUp()
        {
            _clientMock = new Mock<IOpenApiAdapter>();
            _historyMock = new Mock<IChatHistoryManager>();
            _compactorMock = new Mock<IHistoryCompactor>();
            _settingsMock = new Mock<ISettingsManager>();
            _settingsMock.Setup(s => s.WindowSeconds).Returns(5);
            _settingsMock.Setup(s => s.BatchIntervalMs).Returns(100);
            _settingsMock.Setup(s => s.Current).Returns(new AppSettings());

            var activeModelContext = new ActiveModelContext();
            _mockProcessor = new Mock<IStreamProcessor>();
            // Ensure the processor returns a non-null completion result to avoid NullReference during awaits in service code
            _mockProcessor.Setup(p => p.ProcessStreamAsync(It.IsAny<System.IO.Stream>(), It.IsAny<ISseParser>(), It.IsAny<CancellationToken>(), It.IsAny<Func<TextStreamChunk, TokenGenerationStats, Task>>(), It.IsAny<int>()))
                .ReturnsAsync(new StreamCompletionResult { ContentResponse = "", StopReason = StreamStopReason.Completed });

            _mockFactory = new Mock<IStreamProcessorFactory>();
            _mockFactory.Setup(f => f.Create(It.IsAny<string>())).Returns(_mockProcessor.Object);

            _modelsConfigMock = new Mock<IModelsConfigManager>();
            _modelsConfigMock
                .Setup(m => m.GetAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync(new ModelsConfigFile { Models = new List<ModelDefinition>() });

            var roundService = new StreamingRoundService(_clientMock.Object, _settingsMock.Object, _mockFactory.Object, _modelsConfigMock.Object);
            _service = new ChatStreamService(roundService, _historyMock.Object, new ContextCalibration(), _settingsMock.Object);
        }


        private class BlockingStream : Stream
        {
            private readonly SemaphoreSlim _sem = new SemaphoreSlim(0, 1);

            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => 0;
            public override long Position { get => 0; set => throw new NotSupportedException(); }

            public override void Flush() { }
            public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

            public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            {
                try
                {
                    await _sem.WaitAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }

                return 0;
            }

            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

            public void ReleaseAndClose()
            {
                try { _sem.Release(); } catch { }
            }

            protected override void Dispose(bool disposing)
            {
                try { _sem.Release(); } catch { }
                base.Dispose(disposing);
            }

            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
        }

        private class FakeClient : IOpenApiAdapter
        {
            private readonly Stream _stream;
            public FakeClient(Stream s) => _stream = s;

            public Task<string> ListModelsRawAsync(string endpoint, string baseUrl, string apiKey, CancellationToken cancellationToken, string certificatePath = null, IReadOnlyDictionary<string, string> headers = null)
                => Task.FromResult(string.Empty);

            public Task<string> ListModelsForScriptsAsync(string endpoint, string baseUrl, string apiKey, CancellationToken cancellationToken, IReadOnlyDictionary<string, string> headers = null)
                => Task.FromResult(string.Empty);

            public Task<StreamingResponse> SendChatStreamingAsync(MessageContext messageContext, ModelContext modelContext, CancellationToken cancellationToken)
            {
                var response = new System.Net.Http.HttpResponseMessage();
                var request = new System.Net.Http.HttpRequestMessage();
                var content = new System.Net.Http.StringContent("", System.Text.Encoding.UTF8, "application/json");
                var streaming = new StreamingResponse(_stream, response, request, content);
                return Task.FromResult(streaming);
            }

            public Task<StreamingResponse> SendChatStreamingAsync(MessageContext messageContext, ModelContext modelContext, ProviderContext provider, IReadOnlyList<ToolDefinition> tools, CancellationToken cancellationToken)
                => SendChatStreamingAsync(messageContext, modelContext, cancellationToken);

            public Task<ChatCompletionResult> SendChatAsync(MessageContext messageContext, ModelContext modelContext, CancellationToken cancellationToken)
                => Task.FromResult<ChatCompletionResult>(null);

            public Task<ChatCompletionResult> SendChatAsync(MessageContext messageContext, ModelContext modelContext, ProviderContext provider, IReadOnlyList<ToolDefinition> tools, CancellationToken cancellationToken)
                => Task.FromResult<ChatCompletionResult>(null);

            public Task<string> SendCompletionAsync(CompletionContext context, CancellationToken cancellationToken)
                => Task.FromResult(string.Empty);
        }

        private class DummyHistory : IChatHistoryManager
        {
            public void AddUserMessage(string text, string activeDocumentContent = null, IReadOnlyList<string> imageDataUrls = null, string displayText = null, string skillName = null) { }
            public void AddAssistantMessage(string text, IReadOnlyList<ToolCallRecord> toolCalls, string modelId = null) { }
            public void Clear() { }
            public IReadOnlyList<ChatMessage> GetHistoryCopy() => new List<ChatMessage>();
            public Task<bool> ReplaceHistoryAndPersistAsync(string summary, IEnumerable<ChatMessage> recent, int expectedSize, string summaryModelId) => Task.FromResult(true);
            public bool ReplaceHistoryInMemory(IReadOnlyList<ChatMessage> messages, int expectedSize) => true;
            public List<ChatMessage> BuildUserMessagesWithHistory(string additionalSystemPrompt = null) => new List<ChatMessage>();
            public void AddToolExecutionResultMessages(IEnumerable<ChatMessage> messages) { }
            public Task<List<ChatMessage>> LoadLastSessionAsync() => Task.FromResult(new List<ChatMessage>());
            public void EnsureHistoryNormalized() { }
            public void SetPendingAssistant(string text, IReadOnlyList<ToolCallRecord> toolCalls, string modelId = null) { }
            public void DiscardPendingAssistant() { }
            public void SetNextAssistantMetadata(string reasoning, ProviderState providerState) { }
            public void DiscardLastAssistantFromFailedRound() { }
            public Task<bool> ReplaceHistoryWithNewSessionAsync(IEnumerable<ChatMessage> messages) => Task.FromResult(true);
            public Task<TruncateLastExchangeOutcome> TruncateLastExchangeAsync(bool keepUserMessage, string expectedPrompt = null) => Task.FromResult(TruncateLastExchangeOutcome.Replaced);
            public Task MoveLastExchangeToNewSessionAsync() => Task.CompletedTask;
            public Task ConsolidateLastExchangeAsync() => Task.CompletedTask;
            public Task<List<ChatSessionSummary>> GetChatSessionsAsync(string solutionKey) => Task.FromResult(new List<ChatSessionSummary>());
            public Task<List<ChatMessage>> LoadSessionByIdAsync(string sessionId) => Task.FromResult(new List<ChatMessage>());
            public Task ClearAndSaveMessagesAsync(IEnumerable<ChatMessage> messages) => Task.CompletedTask;
            public bool KeepsChatInOpenSolution() => false;
            public bool BelongsToAnotherSolution() => false;
            public Task EnsureSessionSavedAsync() => Task.CompletedTask;

            public System.Guid? CurrentSessionId => null;

            public void EnsureChatDateLine() { }

            public void EnsureProjectInstructions(LMLocal.Application.Abstractions.Ports.IProjectInstructionsProvider provider) { }

            public LMLocal.Application.Abstractions.Ports.ProjectInstructions GetProjectInstructionsInfo(LMLocal.Application.Abstractions.Ports.IProjectInstructionsProvider provider) => null;
        }

        private class DummyCompactor : IHistoryCompactor
        {
            public Task<AfterAnswerCompaction> PrepareAfterAnswerAsync(string modelId, CancellationToken ct) => Task.FromResult<AfterAnswerCompaction>(null);
            public Task<SummaryResult> CompactAfterAnswerAsync(AfterAnswerCompaction plan, CancellationToken ct) => Task.FromResult<SummaryResult>(null);
            public bool IsCompactionEnabled() => false;
            public int? GetKnownContext() => null;
            public Task<(CompactionOutcome Outcome, IReadOnlyList<ChatMessage> Messages)> CompactForcedAsync(string modelId, int attempt, CancellationToken ct) => Task.FromResult((CompactionOutcome.NothingChanged, (IReadOnlyList<ChatMessage>)null));
            public Task<SummaryResult> SummarizeAsync(IReadOnlyList<ChatMessage> history, string modelId, CancellationToken ct) => Task.FromResult<SummaryResult>(null);
        }

        [Test]
        public async Task GenerateStreamAsync_StopExecution_Completes()
        {
            var blocking = new BlockingStream();
            var client = new FakeClient(blocking);
            var history = new DummyHistory();

            var settingsMock = new Mock<ISettingsManager>();
            settingsMock.Setup(s => s.WindowSeconds).Returns(5);
            settingsMock.Setup(s => s.BatchIntervalMs).Returns(100);
            settingsMock.Setup(s => s.Current).Returns(new AppSettings());

            var mockProcessor = new Mock<IStreamProcessor>();
            // Ensure the processor returns a non-null completion result to avoid NullReference during awaits in service code
            mockProcessor.Setup(p => p.ProcessStreamAsync(It.IsAny<System.IO.Stream>(), It.IsAny<ISseParser>(), It.IsAny<CancellationToken>(), It.IsAny<Func<TextStreamChunk, TokenGenerationStats, Task>>(), It.IsAny<int>()))
                .ReturnsAsync(new StreamCompletionResult { ContentResponse = "", StopReason = StreamStopReason.Completed });

            var mockFactory = new Mock<IStreamProcessorFactory>();
            mockFactory.Setup(f => f.Create(It.IsAny<string>())).Returns(mockProcessor.Object);

            var modelsConfigMock = new Mock<IModelsConfigManager>();
            modelsConfigMock
                .Setup(m => m.GetAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync(new ModelsConfigFile { Models = new List<ModelDefinition>() });

            var roundService = new StreamingRoundService(client, settingsMock.Object, mockFactory.Object, modelsConfigMock.Object);
            var svc = new ChatStreamService(roundService, history, new ContextCalibration(), settingsMock.Object);

            var context = new GenerateStreamContext
            {
                Prompt = "hi",
                ActiveDocumentContent = null,
                AdditionalPrompt = "stop_extra",
                ModelId = null
            };

            var cts = new CancellationTokenSource();
            var genTask = svc.GenerateStreamAsync(context, null, (c, s) => Task.CompletedTask, completion => Task.CompletedTask, cts.Token);

            await Task.Delay(50);

            cts.Cancel();

            blocking.ReleaseAndClose();

            var completed = await Task.WhenAny(genTask, Task.Delay(3000)) == genTask;
            Assert.That(completed, Is.True, "GenerateStreamAsync should complete after cancellation");
            Assert.That(genTask.IsFaulted, Is.False, genTask.Exception?.ToString());
        }

        [Test]
        public async Task GenerateStreamAsync_AddsUserMessage_AndAssistantMessage()
        {
            var messages = new List<ChatMessage>();
            _historyMock.Setup(h => h.BuildUserMessagesWithHistory(It.IsAny<string>())).Returns(messages);

            var mockStream = new MemoryStream();
            var mockResponse = new System.Net.Http.HttpResponseMessage();
            var mockRequest = new System.Net.Http.HttpRequestMessage();
            var mockContent = new System.Net.Http.StringContent("");
            var streamingResponse = new StreamingResponse(mockStream, mockResponse, mockRequest, mockContent);
            _clientMock.Setup(c => c.SendChatStreamingAsync(It.IsAny<MessageContext>(), It.IsAny<ModelContext>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(streamingResponse);

            _historyMock.Setup(h => h.AddUserMessage(It.IsAny<string>(), null, null, null, null));

            Task onChunk(TextStreamChunk chunk, TokenGenerationStats t) => Task.CompletedTask;

            var context = new GenerateStreamContext
            {
                Prompt = "prompt",
                ActiveDocumentContent = null,
                AdditionalPrompt = "extra",
                ModelId = null
            };

            await _service.GenerateStreamAsync(context, null, onChunk, completion => Task.CompletedTask, CancellationToken.None);

            _historyMock.Verify(h => h.AddUserMessage("prompt", null, null, null, null), Times.Once);
        }

        [Test]
        public async Task GenerateStreamAsync_ToolRound_AddsToolResultsNotUserMessage()
        {
            var messages = new List<ChatMessage>();
            _historyMock.Setup(h => h.BuildUserMessagesWithHistory(It.IsAny<string>())).Returns(messages);

            var mockStream = new MemoryStream();
            var mockResponse = new System.Net.Http.HttpResponseMessage();
            var mockRequest = new System.Net.Http.HttpRequestMessage();
            var mockContent = new System.Net.Http.StringContent("");
            var streamingResponse = new StreamingResponse(mockStream, mockResponse, mockRequest, mockContent);
            _clientMock.Setup(c => c.SendChatStreamingAsync(It.IsAny<MessageContext>(), It.IsAny<ModelContext>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(streamingResponse);

            var toolResults = new List<ToolResultMessage>
            {
                new ToolResultMessage { ToolCallId = "c1", Result = "result1" },
                new ToolResultMessage { ToolCallId = "c2", Result = "result2" }
            };

            var context = new GenerateStreamContext
            {
                Prompt = "ignored_for_tool_round",
                ActiveDocumentContent = null,
                AdditionalPrompt = null,
                ModelId = null
            };

            Task onChunk(TextStreamChunk chunk, TokenGenerationStats t) => Task.CompletedTask;
            await _service.GenerateStreamAsync(context, toolResults, onChunk, completion => Task.CompletedTask, CancellationToken.None);

            // Tool round: BuildUserMessagesWithHistory called (AdditionalPrompt = null)
            _historyMock.Verify(h => h.BuildUserMessagesWithHistory(null), Times.Once);

            // Tool round: AddToolExecutionResultMessages called (not AddUserMessage)
            _historyMock.Verify(h => h.AddToolExecutionResultMessages(It.IsAny<IEnumerable<ChatMessage>>()), Times.Once);
            _historyMock.Verify(h => h.AddUserMessage(It.IsAny<string>(), It.IsAny<string>(), null, null, null), Times.Never);

            // Assistant message saved with result
            _historyMock.Verify(h => h.AddAssistantMessage(It.IsAny<string>(), It.IsAny<IReadOnlyList<ToolCallRecord>>(), It.IsAny<string>()), Times.Once);
        }

        [Test]
        public async Task GenerateStreamAsync_SavesAssistantWithToolCalls_WhenProcessorReturnsThem()
        {
            var messages = new List<ChatMessage>();
            _historyMock.Setup(h => h.BuildUserMessagesWithHistory(It.IsAny<string>())).Returns(messages);

            var mockStream = new MemoryStream();
            var mockResponse = new System.Net.Http.HttpResponseMessage();
            var mockRequest = new System.Net.Http.HttpRequestMessage();
            var mockContent = new System.Net.Http.StringContent("");
            var streamingResponse = new StreamingResponse(mockStream, mockResponse, mockRequest, mockContent);
            _clientMock.Setup(c => c.SendChatStreamingAsync(It.IsAny<MessageContext>(), It.IsAny<ModelContext>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(streamingResponse);

            var toolCalls = new List<ToolCallRecord>
            {
                new ToolCallRecord { CallId = "c1", FunctionName = "find", ArgumentsJson = "{}" }
            };
            _mockProcessor.Setup(p => p.ProcessStreamAsync(It.IsAny<Stream>(), It.IsAny<ISseParser>(), It.IsAny<CancellationToken>(),
                    It.IsAny<Func<TextStreamChunk, TokenGenerationStats, Task>>(), It.IsAny<int>()))
                .ReturnsAsync(new StreamCompletionResult { ContentResponse = "using tool", ToolCalls = toolCalls.AsReadOnly() });

            var context = new GenerateStreamContext { Prompt = "find files", ModelId = null };
            Task onChunk(TextStreamChunk chunk, TokenGenerationStats t) => Task.CompletedTask;

            await _service.GenerateStreamAsync(context, null, onChunk, completion => Task.CompletedTask, CancellationToken.None);

            // Assistant with tool calls is pending (not yet committed)
            _historyMock.Verify(h => h.SetPendingAssistant(
                "using tool",
                It.Is<IReadOnlyList<ToolCallRecord>>(tc => tc.Count == 1 && tc[0].FunctionName == "find"),
                It.IsAny<string>()),
                Times.Once);
            _historyMock.Verify(h => h.AddAssistantMessage(
                It.IsAny<string>(),
                It.IsAny<IReadOnlyList<ToolCallRecord>>(),
                It.IsAny<string>()),
                Times.Never);
        }

        [Test]
        public async Task GenerateStreamAsync_ExtraContentOnToolCalls_ReachesSetPendingAssistant()
        {
            // Gemini signature must survive the whole round: StreamCompletionResult.ToolCalls →
            // SetPendingAssistant (which flushes into AddAssistantMessage on the next tool round).
            var messages = new List<ChatMessage>();
            _historyMock.Setup(h => h.BuildUserMessagesWithHistory(It.IsAny<string>())).Returns(messages);

            var mockStream = new MemoryStream();
            var mockResponse = new System.Net.Http.HttpResponseMessage();
            var mockRequest = new System.Net.Http.HttpRequestMessage();
            var mockContent = new System.Net.Http.StringContent("");
            var streamingResponse = new StreamingResponse(mockStream, mockResponse, mockRequest, mockContent);
            _clientMock.Setup(c => c.SendChatStreamingAsync(It.IsAny<MessageContext>(), It.IsAny<ModelContext>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(streamingResponse);

            var toolCalls = new List<ToolCallRecord>
            {
                new ToolCallRecord
                {
                    CallId = "c1",
                    FunctionName = "check_flight",
                    ArgumentsJson = "{\"flight\":\"AA100\"}",
                    ExtraContentJson = "{\"google\":{\"thought_signature\":\"sigA\"}}"
                }
            };
            _mockProcessor.Setup(p => p.ProcessStreamAsync(It.IsAny<Stream>(), It.IsAny<ISseParser>(), It.IsAny<CancellationToken>(),
                    It.IsAny<Func<TextStreamChunk, TokenGenerationStats, Task>>(), It.IsAny<int>()))
                .ReturnsAsync(new StreamCompletionResult { ContentResponse = "using tool", ToolCalls = toolCalls.AsReadOnly() });

            var context = new GenerateStreamContext { Prompt = "check flight", ModelId = null };
            Task onChunk(TextStreamChunk chunk, TokenGenerationStats t) => Task.CompletedTask;

            await _service.GenerateStreamAsync(context, null, onChunk, completion => Task.CompletedTask, CancellationToken.None);

            _historyMock.Verify(h => h.SetPendingAssistant(
                "using tool",
                It.Is<IReadOnlyList<ToolCallRecord>>(tc =>
                    tc.Count == 1 &&
                    tc[0].ExtraContentJson == "{\"google\":{\"thought_signature\":\"sigA\"}}"),
                It.IsAny<string>()),
                Times.Once);
        }

        [Test]
        public async Task GenerateStreamAsync_WasCancelled_DoesNotSaveAssistantMessage()
        {
            var messages = new List<ChatMessage>();
            _historyMock.Setup(h => h.BuildUserMessagesWithHistory(It.IsAny<string>())).Returns(messages);

            var mockStream = new MemoryStream();
            var mockResponse = new System.Net.Http.HttpResponseMessage();
            var mockRequest = new System.Net.Http.HttpRequestMessage();
            var mockContent = new System.Net.Http.StringContent("");
            var streamingResponse = new StreamingResponse(mockStream, mockResponse, mockRequest, mockContent);
            _clientMock.Setup(c => c.SendChatStreamingAsync(It.IsAny<MessageContext>(), It.IsAny<ModelContext>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(streamingResponse);

            // Processor returns StopReason = StreamStopReason.Cancelled — simulating user hitting Stop
            _mockProcessor.Setup(p => p.ProcessStreamAsync(It.IsAny<Stream>(), It.IsAny<ISseParser>(), It.IsAny<CancellationToken>(),
                    It.IsAny<Func<TextStreamChunk, TokenGenerationStats, Task>>(), It.IsAny<int>()))
                .ReturnsAsync(new StreamCompletionResult
                {
                    ContentResponse = "partial response",
                    StopReason = StreamStopReason.Cancelled,
                    ToolCalls = new List<ToolCallRecord>
                    {
                        new ToolCallRecord { CallId = "c1", FunctionName = "search", ArgumentsJson = "{}" }
                    }.AsReadOnly()
                });

            var context = new GenerateStreamContext { Prompt = "query", ModelId = null };
            Task onChunk(TextStreamChunk chunk, TokenGenerationStats t) => Task.CompletedTask;

            var onCompleteCalled = false;
            await _service.GenerateStreamAsync(context, null, onChunk, completion =>
            {
                onCompleteCalled = true;
                Assert.That(completion.WasCancelled, Is.True);
                return Task.CompletedTask;
            }, CancellationToken.None);

            Assert.That(onCompleteCalled, Is.True, "onComplete should still be invoked even when cancelled");

            // Core assertion: assistant message must NOT be saved to history when cancelled
            _historyMock.Verify(h => h.AddAssistantMessage(
                    It.IsAny<string>(),
                    It.IsAny<IReadOnlyList<ToolCallRecord>>(),
                    It.IsAny<string>()),
                Times.Never);
            _historyMock.Verify(h => h.SetPendingAssistant(
                    It.IsAny<string>(),
                    It.IsAny<IReadOnlyList<ToolCallRecord>>(),
                    It.IsAny<string>()),
                Times.Never);

            // User message is added before the streaming call, so it's already in history
            _historyMock.Verify(h => h.AddUserMessage(It.IsAny<string>(), It.IsAny<string>(), null, null, null), Times.Once);
        }

        [Test]
        public async Task GenerateStreamAsync_WithError_DoesNotSaveAssistantMessage()
        {
            var messages = new List<ChatMessage>();
            _historyMock.Setup(h => h.BuildUserMessagesWithHistory(It.IsAny<string>())).Returns(messages);

            var mockStream = new MemoryStream();
            var mockResponse = new System.Net.Http.HttpResponseMessage();
            var mockRequest = new System.Net.Http.HttpRequestMessage();
            var mockContent = new System.Net.Http.StringContent("");
            var streamingResponse = new StreamingResponse(mockStream, mockResponse, mockRequest, mockContent);
            _clientMock.Setup(c => c.SendChatStreamingAsync(It.IsAny<MessageContext>(), It.IsAny<ModelContext>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(streamingResponse);

            // Processor returns ErrorMessage — simulating SSE error event
            _mockProcessor.Setup(p => p.ProcessStreamAsync(It.IsAny<Stream>(), It.IsAny<ISseParser>(), It.IsAny<CancellationToken>(),
                    It.IsAny<Func<TextStreamChunk, TokenGenerationStats, Task>>(), It.IsAny<int>()))
                .ReturnsAsync(new StreamCompletionResult
                {
                    ContentResponse = "partial content",
                    ErrorMessage = "Rate limit exceeded",
                    ErrorType = "server_error",
                    ErrorCode = "rate_limit_exceeded",
                    StopReason = StreamStopReason.Completed,
                    ToolCalls = new List<ToolCallRecord>().AsReadOnly()
                });

            var context = new GenerateStreamContext { Prompt = "query", ModelId = null };
            Task onChunk(TextStreamChunk chunk, TokenGenerationStats t) => Task.CompletedTask;

            var onCompleteCalled = false;
            await _service.GenerateStreamAsync(context, null, onChunk, completion =>
            {
                onCompleteCalled = true;
                Assert.That(completion.ErrorMessage, Is.EqualTo("Rate limit exceeded"));
                return Task.CompletedTask;
            }, CancellationToken.None);

            Assert.That(onCompleteCalled, Is.True);

            // Core assertion: assistant message must NOT be saved to history when error
            _historyMock.Verify(h => h.AddAssistantMessage(
                    It.IsAny<string>(),
                    It.IsAny<IReadOnlyList<ToolCallRecord>>(),
                    It.IsAny<string>()),
                Times.Never);
            _historyMock.Verify(h => h.SetPendingAssistant(
                    It.IsAny<string>(),
                    It.IsAny<IReadOnlyList<ToolCallRecord>>(),
                    It.IsAny<string>()),
                Times.Never);
        }

        [Test]
        public async Task GenerateStreamAsync_IncompleteFinishReason_DoesNotScheduleTools()
        {
            var messages = new List<ChatMessage>();
            _historyMock.Setup(h => h.BuildUserMessagesWithHistory(It.IsAny<string>())).Returns(messages);

            var mockStream = new MemoryStream();
            var mockResponse = new System.Net.Http.HttpResponseMessage();
            var mockRequest = new System.Net.Http.HttpRequestMessage();
            var mockContent = new System.Net.Http.StringContent("");
            var streamingResponse = new StreamingResponse(mockStream, mockResponse, mockRequest, mockContent);
            _clientMock.Setup(c => c.SendChatStreamingAsync(It.IsAny<MessageContext>(), It.IsAny<ModelContext>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(streamingResponse);

            // Processor returns an incomplete generation ("length") with tool calls that must NOT be scheduled
            _mockProcessor.Setup(p => p.ProcessStreamAsync(It.IsAny<Stream>(), It.IsAny<ISseParser>(), It.IsAny<CancellationToken>(),
                    It.IsAny<Func<TextStreamChunk, TokenGenerationStats, Task>>(), It.IsAny<int>()))
                .ReturnsAsync(new StreamCompletionResult
                {
                    ContentResponse = "partial response",
                    FinishReason = "length",
                    ToolCalls = new List<ToolCallRecord>
                    {
                        new ToolCallRecord { CallId = "c1", FunctionName = "search", ArgumentsJson = "{}" }
                    }.AsReadOnly()
                });

            var context = new GenerateStreamContext { Prompt = "query", ModelId = null };
            Task onChunk(TextStreamChunk chunk, TokenGenerationStats t) => Task.CompletedTask;

            var onCompleteCalled = false;
            await _service.GenerateStreamAsync(context, null, onChunk, completion =>
            {
                onCompleteCalled = true;
                Assert.That(completion.FinishReason, Is.EqualTo("length"));
                return Task.CompletedTask;
            }, CancellationToken.None);

            Assert.That(onCompleteCalled, Is.True);

            // Incomplete generation: tool round must NOT be scheduled
            _historyMock.Verify(h => h.SetPendingAssistant(
                    It.IsAny<string>(),
                    It.IsAny<IReadOnlyList<ToolCallRecord>>(),
                    It.IsAny<string>()),
                Times.Never);

            // The partial content (with the note appended) is saved as a single assistant message
            _historyMock.Verify(h => h.AddAssistantMessage(
                    It.Is<string>(s => s.Contains("partial response")),
                    It.Is<IReadOnlyList<ToolCallRecord>>(tc => tc == null),
                    It.IsAny<string>()),
                Times.Once);
        }

        [Test]
        public async Task GenerateStreamAsync_UsesModelsConfigProfile_ForReasoningAndContext()
        {
            var messages = new List<ChatMessage>();
            _historyMock.Setup(h => h.BuildUserMessagesWithHistory(It.IsAny<string>())).Returns(messages);

            // Profile matching current provider (lmstudio, default profile id null).
            _modelsConfigMock
                .Setup(m => m.GetAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync(new ModelsConfigFile
                {
                    Models = new List<ModelDefinition>
                    {
                        new ModelDefinition
                        {
                            Id = 1,
                            ModelId = "test-model",
                            ProviderType = "lmstudio",
                            ProviderId = null,
                            ReasoningEffort = "high",
                            ContextLength = 98765,
                            MaxTokens = 4321,
                            Enabled = true
                        }
                    }
                });

            _settingsMock.Setup(s => s.Current).Returns(new AppSettings { Provider = "lmstudio", ProviderId = null });

            var mockStream = new MemoryStream();
            var mockResponse = new System.Net.Http.HttpResponseMessage();
            var mockRequest = new System.Net.Http.HttpRequestMessage();
            var mockContent = new System.Net.Http.StringContent("");
            var streamingResponse = new StreamingResponse(mockStream, mockResponse, mockRequest, mockContent);

            ModelContext captured = null;
            _clientMock
                .Setup(c => c.SendChatStreamingAsync(It.IsAny<MessageContext>(), It.IsAny<ModelContext>(), It.IsAny<CancellationToken>()))
                .Callback<MessageContext, ModelContext, CancellationToken>((mc, modelCtx, ct) => captured = modelCtx)
                .ReturnsAsync(streamingResponse);

            var context = new GenerateStreamContext { Prompt = "hi", ModelId = "test-model" };
            Task onChunk(TextStreamChunk chunk, TokenGenerationStats t) => Task.CompletedTask;

            await _service.GenerateStreamAsync(context, null, onChunk, completion => Task.CompletedTask, CancellationToken.None);

            Assert.That(captured, Is.Not.Null);
            Assert.That(captured.ModelId, Is.EqualTo("test-model"));
            Assert.That(captured.Reasoning, Is.EqualTo("high"));
            Assert.That(captured.ContextLength, Is.EqualTo(98765));
            Assert.That(captured.MaxOutputTokens, Is.EqualTo(4321), "main-chat request carries no MaxOutputTokens, so the profile maxTokens must win");
        }

        [Test]
        public async Task GenerateStreamAsync_CompletedRound_PassesModelIdToHistory()
        {
            var messages = new List<ChatMessage>();
            _historyMock.Setup(h => h.BuildUserMessagesWithHistory(It.IsAny<string>())).Returns(messages);

            var streamingResponse = new StreamingResponse(
                new MemoryStream(),
                new System.Net.Http.HttpResponseMessage(),
                new System.Net.Http.HttpRequestMessage(),
                new System.Net.Http.StringContent(""));
            _clientMock.Setup(c => c.SendChatStreamingAsync(It.IsAny<MessageContext>(), It.IsAny<ModelContext>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(streamingResponse);

            _mockProcessor.Setup(p => p.ProcessStreamAsync(It.IsAny<Stream>(), It.IsAny<ISseParser>(), It.IsAny<CancellationToken>(),
                    It.IsAny<Func<TextStreamChunk, TokenGenerationStats, Task>>(), It.IsAny<int>()))
                .ReturnsAsync(new StreamCompletionResult { ContentResponse = "final answer", FinishReason = "stop" });

            var context = new GenerateStreamContext { Prompt = "hi", ModelId = "qwen-7b" };
            Task onChunk(TextStreamChunk chunk, TokenGenerationStats t) => Task.CompletedTask;

            await _service.GenerateStreamAsync(context, null, onChunk, completion => Task.CompletedTask, CancellationToken.None);

            // Every committed assistant message records the model that produced it.
            _historyMock.Verify(h => h.AddAssistantMessage(
                    "final answer",
                    It.IsAny<IReadOnlyList<ToolCallRecord>>(),
                    "qwen-7b"),
                Times.Once);
        }

        private ProviderState RunRoundAndCaptureProviderState(StreamCompletionResult streamResult)
        {
            ProviderState captured = new ProviderState("not-called", null);
            _historyMock.Setup(h => h.BuildUserMessagesWithHistory(It.IsAny<string>())).Returns(new List<ChatMessage>());
            _historyMock
                .Setup(h => h.SetNextAssistantMetadata(It.IsAny<string>(), It.IsAny<ProviderState>()))
                .Callback<string, ProviderState>((reasoning, state) => captured = state);

            var streamingResponse = new StreamingResponse(
                new MemoryStream(),
                new System.Net.Http.HttpResponseMessage(),
                new System.Net.Http.HttpRequestMessage(),
                new System.Net.Http.StringContent(string.Empty));
            _clientMock
                .Setup(c => c.SendChatStreamingAsync(It.IsAny<MessageContext>(), It.IsAny<ModelContext>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(streamingResponse);

            _mockProcessor
                .Setup(p => p.ProcessStreamAsync(It.IsAny<Stream>(), It.IsAny<ISseParser>(), It.IsAny<CancellationToken>(),
                    It.IsAny<Func<TextStreamChunk, TokenGenerationStats, Task>>(), It.IsAny<int>()))
                .ReturnsAsync(streamResult);

            _service.GenerateStreamAsync(
                    new GenerateStreamContext { Prompt = "hi", ModelId = null },
                    null,
                    (chunk, stats) => Task.CompletedTask,
                    completion => Task.CompletedTask,
                    CancellationToken.None)
                .GetAwaiter().GetResult();

            return captured;
        }

        private static ProviderState CreateProviderState()
        {
            return new ProviderState("source", "[{\"type\":\"message\"}]");
        }

        [Test]
        public void GenerateStreamAsync_CompletedRound_PassesProviderStateToHistory()
        {
            var state = CreateProviderState();

            var captured = RunRoundAndCaptureProviderState(new StreamCompletionResult
            {
                ContentResponse = "answer",
                FinishReason = "stop",
                ProviderState = state
            });

            Assert.That(captured, Is.SameAs(state));
        }

        [Test]
        public void GenerateStreamAsync_ToolCallRound_PassesProviderStateToHistory()
        {
            var state = CreateProviderState();

            var captured = RunRoundAndCaptureProviderState(new StreamCompletionResult
            {
                FinishReason = "tool_calls",
                ProviderState = state,
                ToolCalls = new List<ToolCallRecord>
                {
                    new ToolCallRecord { CallId = "c1", FunctionName = "find", ArgumentsJson = "{}" }
                }.AsReadOnly()
            });

            Assert.That(captured, Is.SameAs(state));
        }

        [Test]
        public void GenerateStreamAsync_Cancelled_DoesNotKeepProviderState()
        {
            var captured = RunRoundAndCaptureProviderState(new StreamCompletionResult
            {
                ContentResponse = "partial",
                StopReason = StreamStopReason.Cancelled,
                ProviderState = CreateProviderState()
            });

            Assert.That(captured, Is.Null);
        }

        [Test]
        public void GenerateStreamAsync_Error_DoesNotKeepProviderState()
        {
            var captured = RunRoundAndCaptureProviderState(new StreamCompletionResult
            {
                ContentResponse = "partial",
                ErrorMessage = "boom",
                StopReason = StreamStopReason.Error,
                ProviderState = CreateProviderState()
            });

            Assert.That(captured, Is.Null);
        }

        [Test]
        public void GenerateStreamAsync_Truncated_DoesNotKeepProviderState()
        {
            var captured = RunRoundAndCaptureProviderState(new StreamCompletionResult
            {
                ContentResponse = "partial",
                FinishReason = "length",
                ProviderState = CreateProviderState()
            });

            Assert.That(captured, Is.Null);
        }

        [Test]
        public void GenerateStreamAsync_InvalidToolCall_DoesNotKeepProviderState()
        {
            var captured = RunRoundAndCaptureProviderState(new StreamCompletionResult
            {
                FinishReason = "tool_calls",
                ProviderState = CreateProviderState(),
                ToolCalls = new List<ToolCallRecord>
                {
                    new ToolCallRecord { CallId = "c1", FunctionName = "find", ArgumentsJson = "{}", IsInvalid = true }
                }.AsReadOnly()
            });

            Assert.That(captured, Is.Null);
        }
    }
}
