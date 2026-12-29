using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Application.Chat;
using LMLocal.Infrastructure.LlmApi.Provider;
using Moq;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Internal
{
    /// <summary>
    /// The id of a request lives on the user message of that request: the replacement of the last exchange reports the
    /// id of the replaced request and a kept prompt belongs to the request that answers it now.
    /// </summary>
    [TestFixture]
    public class ChatHistoryManagerRequestIdTests
    {
        private ChatHistoryManager _manager;

        [SetUp]
        public void SetUp()
        {
            var settings = new Mock<ISettingsManager>();
            settings.Setup(s => s.SystemPrompt).Returns("sys");

            var persistence = new Mock<IChatPersistenceService>();
            persistence
                .Setup(p => p.StartSessionWithMessagesAsync(It.IsAny<IReadOnlyList<LMLocal.Core.Models.ChatMessage>>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(true);

            _manager = new ChatHistoryManager(settings.Object, persistence.Object, new ProviderPolicy());
        }

        [Test]
        public void AddUserMessage_WithRequestId_KeepsItOnTheUserMessage()
        {
            _manager.AddUserMessage("hello", null, null, null, null, "request-1");

            var user = _manager.GetHistoryCopy().Single(m => m.Role == "user");

            Assert.That(user.RequestId, Is.EqualTo("request-1"));
        }

        [Test]
        public void AddUserMessage_WithoutRequestId_LeavesItEmpty()
        {
            _manager.AddUserMessage("hello");

            Assert.That(_manager.GetHistoryCopy().Single(m => m.Role == "user").RequestId, Is.Null);
        }

        [Test]
        public async Task TruncateLastExchange_Answer_ReturnsTheIdOfTheReplacedRequest_AndThePromptGetsTheNewOne()
        {
            _manager.AddUserMessage("first", null, null, null, null, "request-old");
            _manager.AddAssistantMessage("answer", null);

            var result = await _manager.TruncateLastExchangeAsync(true, "first", "request-new").ConfigureAwait(false);

            Assert.That(result.Outcome, Is.EqualTo(TruncateLastExchangeOutcome.Replaced));
            Assert.That(result.ReplacedRequestId, Is.EqualTo("request-old"));

            var history = _manager.GetHistoryCopy();
            Assert.That(history.Count, Is.EqualTo(1), "the answer of the replaced request is gone");
            Assert.That(history[0].RequestId, Is.EqualTo("request-new"),
                "the prompt that stays belongs to the request that answers it now");
        }

        [Test]
        public async Task TruncateLastExchange_Edit_ReturnsTheIdOfTheReplacedRequest_AndDropsThePrompt()
        {
            _manager.AddUserMessage("old prompt", null, null, null, null, "request-old");
            _manager.AddAssistantMessage("answer", null);

            var result = await _manager.TruncateLastExchangeAsync(false, "old prompt", "request-new").ConfigureAwait(false);

            Assert.That(result.Outcome, Is.EqualTo(TruncateLastExchangeOutcome.Replaced));
            Assert.That(result.ReplacedRequestId, Is.EqualTo("request-old"));
            Assert.That(_manager.GetHistoryCopy(), Is.Empty);
        }

        [Test]
        public void CheckLastExchange_ReportsTheRequest_AndChangesNothing()
        {
            _manager.AddUserMessage("first", null, null, null, null, "request-old");
            _manager.AddAssistantMessage("answer", null);

            var result = _manager.CheckLastExchange("first");

            Assert.That(result.Outcome, Is.EqualTo(TruncateLastExchangeOutcome.Replaced));
            Assert.That(result.ReplacedRequestId, Is.EqualTo("request-old"));

            var history = _manager.GetHistoryCopy();
            Assert.That(history.Count, Is.EqualTo(2));
            Assert.That(history[0].RequestId, Is.EqualTo("request-old"));
        }

        [Test]
        public void CheckLastExchange_RefusesLikeTheReplacement()
        {
            Assert.That(_manager.CheckLastExchange("first").Outcome, Is.EqualTo(TruncateLastExchangeOutcome.NothingToReplace));

            _manager.AddUserMessage("first", null, null, null, null, "request-old");

            var result = _manager.CheckLastExchange("another prompt");

            Assert.That(result.Outcome, Is.EqualTo(TruncateLastExchangeOutcome.OutOfSync));
            Assert.That(result.ReplacedRequestId, Is.Null);
        }

        [Test]
        public async Task TruncateLastExchange_WithoutARequestId_ReturnsNull()
        {
            _manager.AddUserMessage("first");
            _manager.AddAssistantMessage("answer", null);

            var result = await _manager.TruncateLastExchangeAsync(true, "first", "request-new").ConfigureAwait(false);

            Assert.That(result.Outcome, Is.EqualTo(TruncateLastExchangeOutcome.Replaced));
            Assert.That(result.ReplacedRequestId, Is.Null,
                "a chat of an earlier version does not know which request changed the files");
        }

        [Test]
        public async Task TruncateLastExchange_Refused_KeepsTheRequestIdOfThePrompt()
        {
            _manager.AddUserMessage("first", null, null, null, null, "request-old");
            _manager.AddAssistantMessage("answer", null);

            var result = await _manager.TruncateLastExchangeAsync(false, "another prompt", "request-new").ConfigureAwait(false);

            Assert.That(result.Outcome, Is.EqualTo(TruncateLastExchangeOutcome.OutOfSync));
            Assert.That(result.ReplacedRequestId, Is.Null);
            Assert.That(_manager.GetHistoryCopy().Single(m => m.Role == "user").RequestId, Is.EqualTo("request-old"),
                "a refused replacement changes nothing");
        }

        [Test]
        public async Task ConsolidateLastExchange_NewPromptCarriesTheRequestIdOfTheStep()
        {
            _manager.AddUserMessage("first", null, null, null, null, "request-old");
            _manager.AddAssistantMessage("answer", null);

            await _manager.ConsolidateLastExchangeAsync().ConfigureAwait(false);

            var history = _manager.GetHistoryCopy();
            Assert.That(history[0].Role, Is.EqualTo("user"));
            Assert.That(history[0].RequestId, Is.EqualTo("request-old"),
                "the consolidated prompt stands for the request whose answer is kept, so that answer can still discard its changes");
        }
    }
}
