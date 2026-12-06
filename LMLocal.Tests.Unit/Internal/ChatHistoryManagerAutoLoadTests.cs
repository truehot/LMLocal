using System;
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

namespace LMLocal.Tests.Unit.Internal
{
    /// <summary>
    /// Startup restore of a conversation: a window continues its own session and only falls back to a copy of another window's one.
    /// </summary>
    [TestFixture]
    public class ChatHistoryManagerAutoLoadTests
    {
        private const string Key = "9c41a0e2b7f3d57d";
        private const string Vs = "17.0_9fc9171c";
        private const string Tab = "main";

        private Mock<IChatPersistenceService> _persistence;
        private ChatHistoryManager _manager;

        [SetUp]
        public void SetUp()
        {
            var settings = new Mock<ISettingsManager>();

            _persistence = new Mock<IChatPersistenceService>();
            _persistence.SetupGet(p => p.CurrentSolutionKey).Returns(Key);
            _persistence.SetupGet(p => p.CurrentVsKey).Returns(Vs);
            _persistence.SetupGet(p => p.CurrentTabId).Returns(Tab);
            _persistence
                .Setup(p => p.ReadSessionHeaderAsync(It.IsAny<ChatSessionInfo>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(true);

            _manager = new ChatHistoryManager(settings.Object, _persistence.Object, new ProviderPolicy());
        }

        private static ChatSessionInfo Session(string id, string vs = Vs, string tab = Tab)
        {
            return new ChatSessionInfo
            {
                SessionId = id,
                Vs = vs,
                TabId = tab,
                SolutionKey = Key,
                FilePath = @"C:\LMLocalChat\ChatHistory\" + Key + @"\202611\" + id + ".jsonl"
            };
        }

        private static List<ChatMessage> Conversation(string text = "hello")
        {
            return new List<ChatMessage> { new ChatMessage("user", text) };
        }

        private void SetupSessions(params ChatSessionInfo[] sessions)
        {
            _persistence
                .Setup(p => p.ListSessionsAsync(Key, It.IsAny<CancellationToken>()))
                .ReturnsAsync(sessions.ToList());
        }

        private void SetupUnreadableHeader(string sessionId)
        {
            _persistence
                .Setup(p => p.ReadSessionHeaderAsync(It.Is<ChatSessionInfo>(session => session.SessionId == sessionId), It.IsAny<CancellationToken>()))
                .ReturnsAsync(false);
        }

        private void SetupTaken(string sessionId)
        {
            _persistence
                .Setup(p => p.IsSessionTaken(It.Is<ChatSessionInfo>(session => session.SessionId == sessionId)))
                .Returns(true);
        }

        private void SetupLoad(string sessionId, bool continueSession, List<ChatMessage> messages)
        {
            _persistence
                .Setup(p => p.LoadSessionAsync(It.Is<ChatSessionInfo>(session => session.SessionId == sessionId), continueSession, It.IsAny<CancellationToken>()))
                .ReturnsAsync(messages);
        }

        [Test]
        public async Task OwnSession_IsContinuedUnderItsOwnId()
        {
            SetupSessions(Session("mine"));
            SetupLoad("mine", true, Conversation("restored"));

            var messages = await _manager.LoadLastSessionAsync();

            Assert.That(messages.Select(message => message.Content), Is.EqualTo(new object[] { "restored" }));
            Assert.That(_manager.GetHistoryCopy(), Has.Count.EqualTo(1));
            _persistence.Verify(
                p => p.StartSessionWithMessagesAsync(It.IsAny<IReadOnlyList<ChatMessage>>(), It.IsAny<CancellationToken>()),
                Times.Never,
                "a session of this window is continued, not copied");
        }

        [Test]
        public async Task OwnSession_ReadsOnlyItsOwnHeader()
        {
            SetupSessions(Session("mine"), Session("older"));
            SetupLoad("mine", true, Conversation("restored"));

            await _manager.LoadLastSessionAsync();

            _persistence.Verify(
                p => p.ReadSessionHeaderAsync(It.IsAny<ChatSessionInfo>(), It.IsAny<CancellationToken>()),
                Times.Once,
                "the walk stops at the first session with a conversation of this window");
            _persistence.Verify(
                p => p.LoadSessionByIdAsync(It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()),
                Times.Never,
                "a listed session is loaded by the path of the listing, not searched again");
            _persistence.Verify(
                p => p.IsSessionTaken(It.IsAny<string>()),
                Times.Never,
                "a listed session is checked by the path of the listing, not searched again");
        }

        [Test]
        public async Task SessionOfAnotherWindow_IsCopiedUnderANewId()
        {
            SetupSessions(Session("theirs", vs: "18.0_ce0e8ea2"));
            SetupLoad("theirs", false, Conversation("theirs"));

            var messages = await _manager.LoadLastSessionAsync();

            Assert.That(messages, Has.Count.EqualTo(1));
            _persistence.Verify(
                p => p.StartSessionWithMessagesAsync(It.IsAny<IReadOnlyList<ChatMessage>>(), It.IsAny<CancellationToken>()),
                Times.Once,
                "the conversation of another window is copied so both can continue apart");
        }

        [Test]
        public async Task WithoutASessionOfItsOwn_EveryHeaderIsRead()
        {
            SetupSessions(Session("theirs", vs: "18.0_ce0e8ea2"), Session("older", vs: "18.0_ce0e8ea2"));
            SetupLoad("theirs", false, Conversation("theirs"));

            var messages = await _manager.LoadLastSessionAsync();

            Assert.That(messages.Select(message => message.Content), Is.EqualTo(new object[] { "theirs" }));
            _persistence.Verify(
                p => p.ReadSessionHeaderAsync(It.IsAny<ChatSessionInfo>(), It.IsAny<CancellationToken>()),
                Times.Exactly(2),
                "without a session of its own the walk has to look at every header");
            _persistence.Verify(
                p => p.LoadSessionAsync(It.Is<ChatSessionInfo>(session => session.SessionId == "older"), It.IsAny<bool>(), It.IsAny<CancellationToken>()),
                Times.Never,
                "the session behind the copy is never opened");
        }

        [Test]
        public async Task TakenSession_IsSkipped()
        {
            SetupSessions(Session("mine"), Session("busy"));
            SetupTaken("mine");
            SetupLoad("busy", true, Conversation("busy session"));

            var messages = await _manager.LoadLastSessionAsync();

            Assert.That(messages.Select(message => message.Content), Is.EqualTo(new object[] { "busy session" }),
                "the next free session of this window is taken");
        }

        [Test]
        public async Task SessionWithoutAConversation_IsSkipped()
        {
            SetupSessions(Session("empty"), Session("mine"));
            SetupLoad("empty", true, new List<ChatMessage>());
            SetupLoad("mine", true, Conversation("mine"));

            var messages = await _manager.LoadLastSessionAsync();

            Assert.That(messages.Select(message => message.Content), Is.EqualTo(new object[] { "mine" }),
                "a file with only its header is not worth restoring");
        }

        [Test]
        public async Task OldSessionWithoutAnInstallation_IsCopiedInsteadOfContinued()
        {
            SetupSessions(Session("old", vs: null));
            SetupLoad("old", false, Conversation("old"));

            await _manager.LoadLastSessionAsync();

            _persistence.Verify(
                p => p.StartSessionWithMessagesAsync(It.IsAny<IReadOnlyList<ChatMessage>>(), It.IsAny<CancellationToken>()),
                Times.Once);
        }

        [Test]
        public async Task WithoutASolution_RestoresFromTheNoSolutionFolder()
        {
            _persistence.SetupGet(p => p.CurrentSolutionKey).Returns("no-solution");
            _persistence
                .Setup(p => p.ListSessionsAsync("no-solution", It.IsAny<CancellationToken>()))
                .ReturnsAsync(new List<ChatSessionInfo>
                {
                    new ChatSessionInfo { SessionId = "loose", Vs = Vs, TabId = Tab, SolutionKey = "no-solution", FilePath = @"C:\LMLocalChat\ChatHistory\no-solution\202611\loose.jsonl" }
                });
            SetupLoad("loose", true, Conversation("without a solution"));

            var messages = await _manager.LoadLastSessionAsync();

            Assert.That(messages.Select(message => message.Content), Is.EqualTo(new object[] { "without a solution" }));
            _persistence.Verify(p => p.ListSessionsAsync(Key, It.IsAny<CancellationToken>()), Times.Never);
        }

        [Test]
        public async Task SessionThatCannotBeTakenOver_IsSkipped()
        {
            SetupSessions(Session("raced"), Session("mine"));
            SetupLoad("raced", true, new List<ChatMessage>());
            SetupLoad("mine", true, Conversation("mine"));

            var messages = await _manager.LoadLastSessionAsync();

            Assert.That(messages.Select(message => message.Content), Is.EqualTo(new object[] { "mine" }),
                "a session another window took between the listing and the load gives no messages and is passed over");
        }

        [Test]
        public async Task SessionWithAnUnreadableHeader_IsNeitherContinuedNorCopied()
        {
            SetupSessions(Session("broken"), Session("mine"));
            SetupUnreadableHeader("broken");
            SetupLoad("broken", true, Conversation("broken"));
            SetupLoad("mine", true, Conversation("mine"));

            var messages = await _manager.LoadLastSessionAsync();

            Assert.That(messages.Select(message => message.Content), Is.EqualTo(new object[] { "mine" }));
            _persistence.Verify(
                p => p.LoadSessionAsync(It.Is<ChatSessionInfo>(session => session.SessionId == "broken"), It.IsAny<bool>(), It.IsAny<CancellationToken>()),
                Times.Never,
                "a file without a readable header is the same as absent");
        }

        [Test]
        public async Task SessionWithAnUnreadableHeader_IsNotCopied()
        {
            SetupSessions(Session("broken", vs: "18.0_ce0e8ea2"), Session("theirs", vs: "18.0_ce0e8ea2"));
            SetupUnreadableHeader("broken");
            SetupLoad("broken", false, Conversation("broken"));
            SetupLoad("theirs", false, Conversation("theirs"));

            var messages = await _manager.LoadLastSessionAsync();

            Assert.That(messages.Select(message => message.Content), Is.EqualTo(new object[] { "theirs" }));
            _persistence.Verify(
                p => p.LoadSessionAsync(It.Is<ChatSessionInfo>(session => session.SessionId == "broken"), It.IsAny<bool>(), It.IsAny<CancellationToken>()),
                Times.Never);
        }

        [Test]
        public async Task WindowWithAConversation_KeepsIt_AndPersistenceIsNotSwitched()
        {
            _manager.AddUserMessage("still here");
            SetupSessions(Session("mine"));
            SetupLoad("mine", true, Conversation("restored"));

            var messages = await _manager.LoadLastSessionAsync();

            Assert.That(messages.Select(message => message.Content), Is.EqualTo(new object[] { "still here" }),
                "the page gets back the conversation the window holds");
            _persistence.Verify(
                p => p.LoadSessionAsync(It.IsAny<ChatSessionInfo>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()),
                Times.Never,
                "loading another session would make later messages of this conversation go into its file");
            _persistence.Verify(
                p => p.ReadSessionHeaderAsync(It.IsAny<ChatSessionInfo>(), It.IsAny<CancellationToken>()),
                Times.Never,
                "a window that holds a conversation reads no file");
        }

        [Test]
        public async Task NoSessionsOfTheSolution_LeavesTheChatEmpty()
        {
            SetupSessions();

            var messages = await _manager.LoadLastSessionAsync();

            Assert.That(messages, Is.Empty);
            Assert.That(_manager.GetHistoryCopy(), Is.Empty);
            _persistence.Verify(
                p => p.StartSessionWithMessagesAsync(It.IsAny<IReadOnlyList<ChatMessage>>(), It.IsAny<CancellationToken>()),
                Times.Never);
        }
    }
}
