using System.Threading;
using System.Threading.Tasks;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Application.Chat;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.LlmApi.Provider;
using Moq;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Internal
{
    /// <summary>The skill text goes to the model, the typed text stays with the message for the UI and the history.</summary>
    [TestFixture]
    public class ChatHistoryManagerSkillTests
    {
        private const string TypedText = "/ui-design make the dialog";
        private const string SkillText = "Skill \"ui-design\" (folder: C:\\repo\\.lmlocal\\skills\\ui-design)\n\nHow UI is built here\n\nmake the dialog";

        [Test]
        public void AddUserMessage_SkillCall_KeepsTheTypedTextApartFromThePrompt()
        {
            var persistence = new Mock<IChatPersistenceService>();
            var manager = CreateManager(persistence.Object);

            manager.AddUserMessage(SkillText, displayText: TypedText, skillName: "ui-design");

            var message = manager.GetHistoryCopy()[0];

            Assert.That(message.Content, Is.EqualTo(SkillText));
            Assert.That(message.DisplayText, Is.EqualTo(TypedText));
            Assert.That(message.SkillName, Is.EqualTo("ui-design"));

            persistence.Verify(
                p => p.SaveLastMessageAsync(
                    It.Is<ChatMessage>(m => m.DisplayText == TypedText && m.SkillName == "ui-design"),
                    It.IsAny<CancellationToken>()),
                Times.Once);
        }

        [Test]
        public void AddUserMessage_WithTheActiveDocument_PutsTheDocumentBeforeTheSkillAndTheTask()
        {
            var manager = CreateManager();

            manager.AddUserMessage(SkillText, "the active document", null, TypedText, "ui-design");

            var message = manager.GetHistoryCopy()[0];

            Assert.That(message.Content, Is.EqualTo("the active document\n\n" + SkillText));
        }

        [Test]
        public void AddUserMessage_PlainMessage_CarriesNoDisplayText()
        {
            var manager = CreateManager();

            manager.AddUserMessage("hello");

            var message = manager.GetHistoryCopy()[0];

            Assert.That(message.DisplayText, Is.Null);
            Assert.That(message.SkillName, Is.Null);
        }

        [Test]
        public void BuildUserMessages_ModelReceivesTheWholeSkillText()
        {
            var manager = CreateManager();
            manager.AddUserMessage(SkillText, null, null, TypedText, "ui-design");

            var messages = manager.BuildUserMessagesWithHistory();

            Assert.That((string)messages[messages.Count - 1].Content, Is.EqualTo(SkillText));
        }

        [Test]
        public async Task TruncateLastExchange_ComparesTheTypedTextNotTheSkillText()
        {
            var persistence = new Mock<IChatPersistenceService>();
            var manager = CreateManager(persistence.Object);
            manager.AddUserMessage(SkillText, null, null, TypedText, "ui-design");

            var outcome = await manager.TruncateLastExchangeAsync(false, TypedText).ConfigureAwait(false);

            Assert.That(outcome.Outcome, Is.EqualTo(TruncateLastExchangeOutcome.Replaced));
        }

        [Test]
        public async Task TruncateLastExchange_SkillTextInsteadOfTheTypedText_IsOutOfSync()
        {
            var persistence = new Mock<IChatPersistenceService>();
            var manager = CreateManager(persistence.Object);
            manager.AddUserMessage(SkillText, null, null, TypedText, "ui-design");

            var outcome = await manager.TruncateLastExchangeAsync(false, SkillText).ConfigureAwait(false);

            Assert.That(outcome.Outcome, Is.EqualTo(TruncateLastExchangeOutcome.OutOfSync));
        }

        private static ChatHistoryManager CreateManager(IChatPersistenceService persistence = null)
        {
            var settings = new Mock<ISettingsManager>();
            settings.Setup(s => s.SystemPrompt).Returns("sys");

            return new ChatHistoryManager(
                settings.Object,
                persistence ?? new Mock<IChatPersistenceService>().Object,
                new ProviderPolicy());
        }
    }
}
