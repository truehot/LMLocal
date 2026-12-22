using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Application.Chat;
using LMLocal.Application.ChatSession;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.LlmApi.Provider;
using Moq;
using NUnit.Framework;

namespace LMLocal.Tests.Unit
{
    [TestFixture]
    public class ChatHistoryServiceTests
    {
        private static ChatHistoryService CreateService(
            Mock<IChatHistoryManager> historyManager,
            Mock<IHistoryCompactor> compactor,
            Mock<ISessionManager> session)
        {
            return new ChatHistoryService(historyManager.Object, compactor.Object, session.Object);
        }

        [Test]
        public async Task ResetHistory_WhenSessionRunning_ReturnsFalse()
        {
            var mockHistoryManager = new Mock<IChatHistoryManager>();
            var mockCompactor = new Mock<IHistoryCompactor>();
            var mockSession = new Mock<ISessionManager>();

            mockSession.SetupGet(s => s.IsSessionRunning).Returns(true);

            var service = CreateService(mockHistoryManager, mockCompactor, mockSession);

            var reset = await service.ResetHistoryAsync("none").ConfigureAwait(false);

            Assert.That(reset, Is.False);
            mockHistoryManager.Verify(h => h.Clear(), Times.Never);
        }

        [Test]
        public async Task ResetHistory_WhenSessionIsFinishing_WaitsAndClears()
        {
            var mockHistoryManager = new Mock<IChatHistoryManager>();
            var mockSession = new Mock<ISessionManager>();
            var sessionEnd = new TaskCompletionSource<bool>();

            mockSession.SetupGet(s => s.IsSessionRunning).Returns(true);
            mockSession.Setup(s => s.WaitForSessionEndAsync()).Returns(sessionEnd.Task);

            var service = CreateService(mockHistoryManager, new Mock<IHistoryCompactor>(), mockSession);

            var reset = service.ResetHistoryAsync("none");
            mockHistoryManager.Verify(h => h.Clear(), Times.Never);

            sessionEnd.SetResult(true);

            Assert.That(await reset.ConfigureAwait(false), Is.True);
            mockHistoryManager.Verify(h => h.Clear(), Times.Once);
        }

        [Test]
        public async Task ResetHistory_Default_ClearsHistory()
        {
            var mockHistoryManager = new Mock<IChatHistoryManager>();
            var mockCompactor = new Mock<IHistoryCompactor>();
            var mockSession = new Mock<ISessionManager>();

            mockSession.SetupGet(s => s.IsSessionRunning).Returns(false);

            var service = CreateService(mockHistoryManager, mockCompactor, mockSession);

            var reset = await service.ResetHistoryAsync("none").ConfigureAwait(false);

            Assert.That(reset, Is.True);
            mockHistoryManager.Verify(h => h.Clear(), Times.Once);
        }

        [Test]
        public async Task ResetHistory_LastPrompt_CallsMoveLastExchange()
        {
            var mockHistoryManager = new Mock<IChatHistoryManager>();
            var mockCompactor = new Mock<IHistoryCompactor>();
            var mockSession = new Mock<ISessionManager>();

            mockSession.SetupGet(s => s.IsSessionRunning).Returns(false);

            var service = CreateService(mockHistoryManager, mockCompactor, mockSession);

            var reset = await service.ResetHistoryAsync("last-prompt").ConfigureAwait(false);

            Assert.That(reset, Is.True);
            mockHistoryManager.Verify(h => h.MoveLastExchangeToNewSessionAsync(), Times.Once);
            mockHistoryManager.Verify(h => h.Clear(), Times.Never);
        }

        [Test]
        public async Task ResetHistory_LastExchange_CallsConsolidateLastExchange()
        {
            var mockHistoryManager = new Mock<IChatHistoryManager>();
            var mockCompactor = new Mock<IHistoryCompactor>();
            var mockSession = new Mock<ISessionManager>();

            mockSession.SetupGet(s => s.IsSessionRunning).Returns(false);

            var service = CreateService(mockHistoryManager, mockCompactor, mockSession);

            var reset = await service.ResetHistoryAsync("last-exchange").ConfigureAwait(false);

            Assert.That(reset, Is.True);
            mockHistoryManager.Verify(h => h.ConsolidateLastExchangeAsync(), Times.Once);
            mockHistoryManager.Verify(h => h.Clear(), Times.Never);
        }

        [Test]
        public async Task SummarizeAndCompact_SessionRunning_ReturnsFalse()
        {
            var mockHistoryManager = new Mock<IChatHistoryManager>();
            var mockCompactor = new Mock<IHistoryCompactor>();
            var mockSession = new Mock<ISessionManager>();

            mockSession.SetupGet(s => s.IsSessionRunning).Returns(true);

            var service = CreateService(mockHistoryManager, mockCompactor, mockSession);

            var result = await service.SummarizeAndCompactAsync("model1").ConfigureAwait(false);

            Assert.That(result.Success, Is.False);
        }

        [Test]
        public async Task SummarizeAndCompact_NoModel_ReturnsFailure()
        {
            var mockHistoryManager = new Mock<IChatHistoryManager>();
            var mockCompactor = new Mock<IHistoryCompactor>();
            var mockSession = new Mock<ISessionManager>();

            mockSession.SetupGet(s => s.IsSessionRunning).Returns(false);

            var service = CreateService(mockHistoryManager, mockCompactor, mockSession);

            var result = await service.SummarizeAndCompactAsync(null).ConfigureAwait(false);

            Assert.That(result.Success, Is.False);
        }

        [Test]
        public async Task SummarizeAndCompact_EmptyHistory_ReturnsTrue()
        {
            var mockHistoryManager = new Mock<IChatHistoryManager>();
            var mockCompactor = new Mock<IHistoryCompactor>();
            var mockSession = new Mock<ISessionManager>();

            mockSession.SetupGet(s => s.IsSessionRunning).Returns(false);
            mockHistoryManager.Setup(h => h.GetHistoryCopy()).Returns(new List<ChatMessage>());

            var service = CreateService(mockHistoryManager, mockCompactor, mockSession);

            var result = await service.SummarizeAndCompactAsync("model1").ConfigureAwait(false);

            Assert.That(result.Success, Is.True);
            Assert.That(result.Usage, Is.Null, "an empty history has no summary to report");
            mockHistoryManager.Verify(h => h.Clear(), Times.Once);
        }

        [Test]
        public async Task SummarizeAndCompact_Success_AddsPairWithTokensAndModel()
        {
            var mockHistoryManager = new Mock<IChatHistoryManager>();
            var mockCompactor = new Mock<IHistoryCompactor>();
            var mockSession = new Mock<ISessionManager>();

            mockSession.SetupGet(s => s.IsSessionRunning).Returns(false);

            mockHistoryManager.Setup(h => h.GetHistoryCopy()).Returns(new List<ChatMessage>
            {
                new ChatMessage("user", "hello"),
                new ChatMessage("assistant", "hi")
            });

            mockCompactor.Setup(c => c.SummarizeAsync(It.IsAny<IReadOnlyList<ChatMessage>>(), "model1", It.IsAny<CancellationToken>()))
                .ReturnsAsync(new SummaryResult(
                    "compacted summary",
                    new TokenUsageMetadata { PromptTokens = 900, CompletionTokens = 80, TotalTokens = 1000, ReasoningTokens = 40, CachedTokens = 200 },
                    1500));

            var service = CreateService(mockHistoryManager, mockCompactor, mockSession);

            var result = await service.SummarizeAndCompactAsync("model1").ConfigureAwait(false);

            Assert.That(result.Success, Is.True);
            Assert.That(result.Usage.TotalTokens, Is.EqualTo(1000));
            Assert.That(result.DurationMs, Is.EqualTo(1500));
            mockHistoryManager.Verify(h => h.ClearAndSaveMessagesAsync(
                It.Is<IEnumerable<ChatMessage>>(messages =>
                    messages != null &&
                    messages.Count() == 2 &&
                    messages.ElementAt(0).Role == "user" &&
                    messages.ElementAt(1).Role == "assistant" &&
                    (string)messages.ElementAt(1).Content == "compacted summary" &&
                    messages.ElementAt(1).ModelId == "model1")),
                Times.Once);
            mockHistoryManager.Verify(h => h.Clear(), Times.Never);
        }

        [Test]
        public async Task SummarizeAndCompact_Success_WithRealHistoryManager_WritesOneSession()
        {
            var mockSettings = new Mock<ISettingsManager>();
            mockSettings.Setup(s => s.SystemPrompt).Returns("sys");
            var persistence = new Mock<IChatPersistenceService>();
            persistence
                .Setup(p => p.StartSessionWithMessagesAsync(It.IsAny<IReadOnlyList<ChatMessage>>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(true);
            var manager = new ChatHistoryManager(mockSettings.Object, persistence.Object, new ProviderPolicy());
            manager.AddUserMessage("hello");
            manager.AddAssistantMessage("hi");

            var mockCompactor = new Mock<IHistoryCompactor>();
            mockCompactor.Setup(c => c.SummarizeAsync(It.IsAny<IReadOnlyList<ChatMessage>>(), "model1", It.IsAny<CancellationToken>()))
                .ReturnsAsync(new SummaryResult("compacted summary", null, 10));

            var service = new ChatHistoryService(manager, mockCompactor.Object, IdleSession().Object);

            var result = await service.SummarizeAndCompactAsync("model1").ConfigureAwait(false);

            Assert.That(result.Success, Is.True);
            persistence.Verify(
                p => p.StartSessionWithMessagesAsync(It.IsAny<IReadOnlyList<ChatMessage>>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()),
                Times.Once,
                "the summary is written as exactly one new session");
            var history = manager.GetHistoryCopy();
            Assert.That(history, Has.Count.EqualTo(2));
            Assert.That(history[1].ModelId, Is.EqualTo("model1"));
        }

        [Test]
        public async Task SummarizeAndCompact_Success_WhenPersistenceReturnsFalse_IsStillSuccess()
        {
            var mockSettings = new Mock<ISettingsManager>();
            mockSettings.Setup(s => s.SystemPrompt).Returns("sys");
            var persistence = new Mock<IChatPersistenceService>();
            persistence
                .Setup(p => p.StartSessionWithMessagesAsync(It.IsAny<IReadOnlyList<ChatMessage>>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(false);
            var manager = new ChatHistoryManager(mockSettings.Object, persistence.Object, new ProviderPolicy());
            manager.AddUserMessage("hello");

            var mockCompactor = new Mock<IHistoryCompactor>();
            mockCompactor.Setup(c => c.SummarizeAsync(It.IsAny<IReadOnlyList<ChatMessage>>(), "model1", It.IsAny<CancellationToken>()))
                .ReturnsAsync(new SummaryResult("compacted summary", null, 10));

            var service = new ChatHistoryService(manager, mockCompactor.Object, IdleSession().Object);

            var result = await service.SummarizeAndCompactAsync("model1").ConfigureAwait(false);

            Assert.That(result.Success, Is.True, "the history in memory is already the summary, the log does not decide it");
            Assert.That(manager.GetHistoryCopy(), Has.Count.EqualTo(2));
        }

        private static Mock<IChatHistoryManager> HistoryWithTwoMessages()
        {
            var mockHistoryManager = new Mock<IChatHistoryManager>();
            mockHistoryManager.Setup(h => h.GetHistoryCopy()).Returns(new List<ChatMessage>
            {
                new ChatMessage("user", "hello"),
                new ChatMessage("assistant", "hi")
            });
            return mockHistoryManager;
        }

        private static Mock<ISessionManager> IdleSession()
        {
            var mockSession = new Mock<ISessionManager>();
            mockSession.SetupGet(s => s.IsSessionRunning).Returns(false);
            return mockSession;
        }

        [Test]
        public async Task SummarizeAndCompact_Cancelled_LateSummaryIsNotApplied()
        {
            var mockHistoryManager = HistoryWithTwoMessages();
            var mockCompactor = new Mock<IHistoryCompactor>();
            var started = new TaskCompletionSource<bool>();
            var release = new TaskCompletionSource<SummaryResult>();
            CancellationToken token = CancellationToken.None;

            mockCompactor.Setup(c => c.SummarizeAsync(It.IsAny<IReadOnlyList<ChatMessage>>(), "model1", It.IsAny<CancellationToken>()))
                .Returns((IReadOnlyList<ChatMessage> history, string modelId, CancellationToken ct) =>
                {
                    token = ct;
                    started.TrySetResult(true);
                    return release.Task;
                });

            var service = CreateService(mockHistoryManager, mockCompactor, IdleSession());

            var summarize = service.SummarizeAndCompactAsync("model1");
            await started.Task.ConfigureAwait(false);

            service.CancelSummarize();
            Assert.That(token.IsCancellationRequested, Is.True, "CancelSummarize must cancel the token given to SummarizeAsync");

            release.SetResult(new SummaryResult("compacted summary", null, 0));
            var result = await summarize.ConfigureAwait(false);

            Assert.That(result.Success, Is.False);
            mockHistoryManager.Verify(h => h.Clear(), Times.Never);
            mockHistoryManager.Verify(h => h.ClearAndSaveMessagesAsync(It.IsAny<IEnumerable<ChatMessage>>()), Times.Never);
        }

        [TestCase(null)]
        [TestCase("  ")]
        public async Task SummarizeAndCompact_EmptySummary_LeavesHistoryUnchanged(string summary)
        {
            var mockHistoryManager = HistoryWithTwoMessages();
            var mockCompactor = new Mock<IHistoryCompactor>();

            mockCompactor.Setup(c => c.SummarizeAsync(It.IsAny<IReadOnlyList<ChatMessage>>(), "model1", It.IsAny<CancellationToken>()))
                .ReturnsAsync(summary == null ? null : new SummaryResult(summary, null, 0));

            var service = CreateService(mockHistoryManager, mockCompactor, IdleSession());

            var result = await service.SummarizeAndCompactAsync("model1").ConfigureAwait(false);

            Assert.That(result.Success, Is.False);
            mockHistoryManager.Verify(h => h.Clear(), Times.Never);
            mockHistoryManager.Verify(h => h.ClearAndSaveMessagesAsync(It.IsAny<IEnumerable<ChatMessage>>()), Times.Never);
        }

        [Test]
        public async Task SummarizeAndCompact_SummarizeThrows_LeavesHistoryUnchanged()
        {
            var mockHistoryManager = HistoryWithTwoMessages();
            var mockCompactor = new Mock<IHistoryCompactor>();

            mockCompactor.Setup(c => c.SummarizeAsync(It.IsAny<IReadOnlyList<ChatMessage>>(), "model1", It.IsAny<CancellationToken>()))
                .ThrowsAsync(new InvalidOperationException("provider failed"));

            var service = CreateService(mockHistoryManager, mockCompactor, IdleSession());

            var result = await service.SummarizeAndCompactAsync("model1").ConfigureAwait(false);

            Assert.That(result.Success, Is.False);
            mockHistoryManager.Verify(h => h.Clear(), Times.Never);
            mockHistoryManager.Verify(h => h.ClearAndSaveMessagesAsync(It.IsAny<IEnumerable<ChatMessage>>()), Times.Never);
        }

        [Test]
        public void CancelSummarize_WhenNothingIsRunning_DoesNothing()
        {
            var service = CreateService(new Mock<IChatHistoryManager>(), new Mock<IHistoryCompactor>(), IdleSession());

            Assert.DoesNotThrow(() => service.CancelSummarize());
        }
    }
}
