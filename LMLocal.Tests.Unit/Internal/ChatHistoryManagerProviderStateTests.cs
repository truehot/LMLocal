using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Application.Chat;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.LlmApi.Provider;
using Moq;
using NUnit.Framework;

namespace LMLocal.Tests.Unit
{
    /// <summary>When the history keeps the provider state of an answer and when it drops it.</summary>
    [TestFixture]
    public class ChatHistoryManagerProviderStateTests
    {
        private static ChatHistoryManager CreateManager()
        {
            var settings = new Mock<ISettingsManager>();
            settings.Setup(s => s.SystemPrompt).Returns("sys");
            settings.Setup(s => s.Current).Returns(new AppSettings());

            var persistence = new Mock<IChatPersistenceService>();
            persistence
                .Setup(p => p.StartSessionWithMessagesAsync(It.IsAny<IReadOnlyList<ChatMessage>>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(true);

            return new ChatHistoryManager(settings.Object, persistence.Object, new ProviderPolicy());
        }

        private static ProviderState CreateState()
        {
            return new ProviderState("source", "[{\"type\":\"message\"}]");
        }

        [Test]
        public void SetNextAssistantMetadata_ProviderStateGoesToTheNextCommittedMessageOnly()
        {
            var manager = CreateManager();
            var state = CreateState();

            manager.SetNextAssistantMetadata("think", state);
            manager.AddAssistantMessage("answer A", null);
            manager.AddAssistantMessage("answer B", null);

            var assistants = manager.GetHistoryCopy().Where(m => m.Role == "assistant").ToList();
            Assert.That(assistants[0].ProviderState, Is.SameAs(state));
            Assert.That(assistants[0].ReasoningContent, Is.EqualTo("think"));
            Assert.That(assistants[1].ProviderState, Is.Null);
        }

        [Test]
        public void ProviderState_ReachesPendingToolCallMessageOnFlush()
        {
            var manager = CreateManager();
            var state = CreateState();
            var toolCalls = new List<ToolCallRecord> { new ToolCallRecord { CallId = "c1", FunctionName = "f", ArgumentsJson = "{}" } };

            manager.SetNextAssistantMetadata("think tools", state);
            manager.SetPendingAssistant(null, toolCalls);
            manager.AddToolExecutionResultMessages(new[] { new ChatMessage("tool", "result", "c1") });

            var assistant = manager.GetHistoryCopy().Single(m => m.Role == "assistant");
            Assert.That(assistant.ProviderState, Is.SameAs(state));
        }

        [Test]
        public void ProviderState_SurvivesTheTextStrippedByASubAgentToolCallRound()
        {
            var manager = CreateManager();
            var state = CreateState();
            var toolCalls = new List<ToolCallRecord> { new ToolCallRecord { CallId = "c1", FunctionName = "f", ArgumentsJson = "{}" } };

            manager.SetNextAssistantMetadata(null, state);
            manager.SetPendingAssistant("some text", toolCalls);
            manager.SetPendingAssistant(null, toolCalls);
            manager.AddToolExecutionResultMessages(new[] { new ChatMessage("tool", "result", "c1") });

            var assistant = manager.GetHistoryCopy().Single(m => m.Role == "assistant");
            Assert.That(assistant.Content, Is.Null);
            Assert.That(assistant.ProviderState, Is.SameAs(state));
        }

        [Test]
        public void DiscardPendingAssistant_DropsProviderState()
        {
            var manager = CreateManager();

            manager.SetNextAssistantMetadata(null, CreateState());
            manager.DiscardPendingAssistant();
            manager.AddAssistantMessage("answer", null);

            Assert.That(manager.GetHistoryCopy()[0].ProviderState, Is.Null);
        }

        [Test]
        public void DiscardLastAssistantFromFailedRound_DropsProviderState()
        {
            var manager = CreateManager();

            manager.SetNextAssistantMetadata(null, CreateState());
            manager.DiscardLastAssistantFromFailedRound();
            manager.AddAssistantMessage("answer", null);

            Assert.That(manager.GetHistoryCopy()[0].ProviderState, Is.Null);
        }

        [Test]
        public async Task ReplaceHistoryWithNewSessionAsync_DropsProviderStateWithoutEditingTheCallerMessages()
        {
            var manager = CreateManager();
            var state = CreateState();
            manager.AddUserMessage("question");
            manager.SetNextAssistantMetadata(null, state);
            manager.AddAssistantMessage("answer", null);

            var snapshot = manager.GetHistoryCopy();
            var originalAssistant = snapshot.Single(m => m.Role == "assistant");

            await manager.ReplaceHistoryWithNewSessionAsync(snapshot).ConfigureAwait(false);

            var storedAssistant = manager.GetHistoryCopy().Single(m => m.Role == "assistant");
            Assert.That(storedAssistant.ProviderState, Is.Null);
            Assert.That(originalAssistant.ProviderState, Is.SameAs(state), "the caller's message must not be edited");
        }

        [Test]
        public async Task ReplaceHistoryAndPersistAsync_DropsProviderState()
        {
            var manager = CreateManager();
            var state = CreateState();
            manager.AddUserMessage("question");
            manager.SetNextAssistantMetadata(null, state);
            manager.AddAssistantMessage("recent answer", null);

            var recent = manager.GetHistoryCopy().Where(m => m.Role == "assistant").ToList();
            var originalAssistant = recent[0];

            var replaced = await manager
                .ReplaceHistoryAndPersistAsync("summary", recent, expectedSize: 2, summaryModelId: "m")
                .ConfigureAwait(false);

            Assert.That(replaced, Is.True);
            var storedAssistant = manager.GetHistoryCopy()
                .Single(m => m.Role == "assistant" && (string)m.Content == "recent answer");
            Assert.That(storedAssistant.ProviderState, Is.Null);
            Assert.That(originalAssistant.ProviderState, Is.SameAs(state));
        }

        [Test]
        public async Task MoveLastExchangeToNewSessionAsync_DropsProviderState()
        {
            var manager = CreateManager();
            manager.AddUserMessage("first");
            manager.AddAssistantMessage("first answer", null);
            manager.AddUserMessage("last");
            manager.SetNextAssistantMetadata(null, CreateState());
            manager.AddAssistantMessage("last answer", null);

            await manager.MoveLastExchangeToNewSessionAsync().ConfigureAwait(false);

            var assistant = manager.GetHistoryCopy().Single(m => m.Role == "assistant");
            Assert.That((string)assistant.Content, Is.EqualTo("last answer"));
            Assert.That(assistant.ProviderState, Is.Null);
        }

        [Test]
        public async Task ConsolidateLastExchangeAsync_DropsProviderState()
        {
            var manager = CreateManager();
            manager.AddUserMessage("last");
            manager.SetNextAssistantMetadata(null, CreateState());
            manager.AddAssistantMessage("last answer", null);

            await manager.ConsolidateLastExchangeAsync().ConfigureAwait(false);

            var assistant = manager.GetHistoryCopy().Single(m => m.Role == "assistant");
            Assert.That((string)assistant.Content, Is.EqualTo("last answer"));
            Assert.That(assistant.ProviderState, Is.Null);
        }

        [Test]
        public async Task TruncateLastExchangeAsync_KeepsProviderStateOfTheSurvivingHistory()
        {
            var manager = CreateManager();
            var state = CreateState();
            manager.AddUserMessage("first");
            manager.SetNextAssistantMetadata(null, state);
            manager.AddAssistantMessage("first answer", null);
            manager.AddUserMessage("second");
            manager.AddAssistantMessage("second answer", null);

            var outcome = await manager.TruncateLastExchangeAsync(true).ConfigureAwait(false);

            Assert.That(outcome.Outcome, Is.EqualTo(TruncateLastExchangeOutcome.Replaced));
            var firstAnswer = manager.GetHistoryCopy().First(m => m.Role == "assistant");
            Assert.That((string)firstAnswer.Content, Is.EqualTo("first answer"));
            Assert.That(firstAnswer.ProviderState, Is.SameAs(state));
        }
    }
}
