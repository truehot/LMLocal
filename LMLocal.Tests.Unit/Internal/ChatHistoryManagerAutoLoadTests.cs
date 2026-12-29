using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Application.Chat;
using LMLocal.Core.Common;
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

        private Mock<ISettingsManager> _settings;
        private Mock<IChatPersistenceService> _persistence;
        private ChatHistoryManager _manager;

        [SetUp]
        public void SetUp()
        {
            _settings = new Mock<ISettingsManager>();
            SetupSettings();

            _persistence = new Mock<IChatPersistenceService>();
            _persistence.SetupGet(p => p.CurrentSolutionKey).Returns(Key);
            _persistence.SetupGet(p => p.CurrentVsKey).Returns(Vs);
            _persistence.SetupGet(p => p.CurrentTabId).Returns(Tab);
            _persistence.SetupGet(p => p.CurrentSolution).Returns(new SolutionListing
            {
                Key = Key,
                Name = "LMLocal",
                Path = @"D:\Work\lmlocal\LMLocal.sln"
            });
            _persistence
                .Setup(p => p.ReadSessionHeaderAsync(It.IsAny<ChatSessionInfo>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(true);
            _persistence
                .Setup(p => p.TryStartCopyAsync(It.IsAny<IReadOnlyList<ChatMessage>>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .Returns((IReadOnlyList<ChatMessage> messages, string solutionKey, CancellationToken token) =>
                    Task.FromResult(solutionKey == _persistence.Object.CurrentSolutionKey));

            _manager = new ChatHistoryManager(_settings.Object, _persistence.Object, new ProviderPolicy());
        }

        private void SetupSettings(bool loggingEnabled = true, bool keepChat = false)
        {
            _settings.Setup(s => s.Current).Returns(new AppSettings
            {
                EnableChatLogging = loggingEnabled,
                KeepChatOnSolutionChange = keepChat
            });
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
                p => p.TryStartCopyAsync(It.IsAny<IReadOnlyList<ChatMessage>>(), It.IsAny<string>(), It.IsAny<CancellationToken>()),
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
                p => p.TryStartCopyAsync(It.IsAny<IReadOnlyList<ChatMessage>>(), Key, It.IsAny<CancellationToken>()),
                Times.Once,
                "the conversation of another window is copied so both can continue apart");
        }

        [Test]
        public async Task OwnSessionOlderThanAForeignOne_IsContinued_AndTheForeignOneIsNeverOpened()
        {
            SetupSessions(Session("theirs", vs: "18.0_ce0e8ea2"), Session("mine"));
            SetupLoad("mine", true, Conversation("mine"));

            var messages = await _manager.LoadLastSessionAsync();

            Assert.That(messages.Select(message => message.Content), Is.EqualTo(new object[] { "mine" }));
            Assert.That(_manager.GetHistoryCopy(), Has.Count.EqualTo(1));
            _persistence.Verify(
                p => p.LoadSessionAsync(It.Is<ChatSessionInfo>(session => session.SessionId == "theirs"), It.IsAny<bool>(), It.IsAny<CancellationToken>()),
                Times.Never,
                "a newer session of another window is not read when this window has its own");
            _persistence.Verify(
                p => p.TryStartCopyAsync(It.IsAny<IReadOnlyList<ChatMessage>>(), It.IsAny<string>(), It.IsAny<CancellationToken>()),
                Times.Never);
        }

        [Test]
        public async Task NewestForeignSession_WhenTaken_CopiesTheNextOne()
        {
            SetupSessions(Session("newest", vs: "18.0_ce0e8ea2"), Session("next", vs: "18.0_ce0e8ea2"));
            SetupTaken("newest");
            SetupLoad("next", false, Conversation("next"));

            var messages = await _manager.LoadLastSessionAsync();

            Assert.That(messages.Select(message => message.Content), Is.EqualTo(new object[] { "next" }));
            _persistence.Verify(
                p => p.LoadSessionAsync(It.Is<ChatSessionInfo>(session => session.SessionId == "newest"), It.IsAny<bool>(), It.IsAny<CancellationToken>()),
                Times.Never,
                "a session taken by another window is not opened");
        }

        [Test]
        public async Task SessionWithOnlyToolMessages_IsSkipped()
        {
            SetupSessions(Session("theirs", vs: "18.0_ce0e8ea2"));
            SetupLoad("theirs", false, new List<ChatMessage> { new ChatMessage("tool", "result", "c1") });

            var messages = await _manager.LoadLastSessionAsync();

            Assert.That(messages, Is.Empty);
            Assert.That(_manager.GetHistoryCopy(), Is.Empty);
            _persistence.Verify(
                p => p.TryStartCopyAsync(It.IsAny<IReadOnlyList<ChatMessage>>(), It.IsAny<string>(), It.IsAny<CancellationToken>()),
                Times.Never,
                "the tool steps of a crashed run are not a conversation");
        }

        [Test]
        public async Task ListSessionsThrows_LeavesTheChatEmpty()
        {
            _persistence
                .Setup(p => p.ListSessionsAsync(Key, It.IsAny<CancellationToken>()))
                .ThrowsAsync(new InvalidOperationException("the history folder is locked"));

            var messages = await _manager.LoadLastSessionAsync();

            Assert.That(messages, Is.Empty);
            Assert.That(_manager.GetHistoryCopy(), Is.Empty);
        }

        [TestCase(Vs, true, TestName = "UserMessageTypedWhileTheOwnSessionIsRead_IsKept_InASessionOfItsOwn")]
        [TestCase("18.0_ce0e8ea2", false, TestName = "UserMessageTypedWhileAForeignSessionIsRead_IsKept_InASessionOfItsOwn")]
        public async Task UserMessageTypedWhileTheSessionIsRead_IsKept_InASessionOfItsOwn(string vs, bool continued)
        {
            SetupSessions(Session("old", vs: vs));
            SetupLoadDuringWhichTheUserTypes("old", continued);

            var messages = await _manager.LoadLastSessionAsync();

            Assert.That(_manager.GetHistoryCopy().Select(message => message.Content), Is.EqualTo(new object[] { "typed" }),
                "the conversation the user started while the file was read is kept");
            Assert.That(messages.Select(message => message.Content), Is.EqualTo(new object[] { "typed" }),
                "the page gets the conversation the history holds");
            _persistence.Verify(
                p => p.StartSessionWithMessagesAsync(
                    It.Is<IReadOnlyList<ChatMessage>>(m => m.Count == 1 && (string)m[0].Content == "typed"), true, It.IsAny<CancellationToken>()),
                Times.Once,
                "the new conversation is not written into the file of the old one");
        }

        [Test]
        public async Task UserMessageTypedWhileTheSessionIsRead_WhenNothingIsRestored_IsReturned()
        {
            SetupSessions(Session("theirs", vs: "18.0_ce0e8ea2"));
            SetupLoadDuringWhichTheUserTypes("theirs", false);
            _persistence
                .Setup(p => p.TryStartCopyAsync(It.IsAny<IReadOnlyList<ChatMessage>>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(false);

            var messages = await _manager.LoadLastSessionAsync();

            Assert.That(messages.Select(message => message.Content), Is.EqualTo(new object[] { "typed" }));
            VerifyNoSessionStarted("the current session was not replaced, so the message is already in its own file");
        }

        [Test]
        public async Task RestoredSession_StartsNoOtherSession()
        {
            SetupSessions(Session("mine"));
            SetupLoad("mine", true, Conversation("mine"));

            await _manager.LoadLastSessionAsync();

            VerifyNoSessionStarted("the restored session goes on");
        }

        [Test]
        public async Task SecondRestoreStartedDuringTheFirst_GetsTheRestoredChat_AndStartsNoSession()
        {
            var read = new TaskCompletionSource<List<ChatMessage>>();
            SetupSessions(Session("mine"));
            _persistence
                .Setup(p => p.LoadSessionAsync(It.Is<ChatSessionInfo>(session => session.SessionId == "mine"), true, It.IsAny<CancellationToken>()))
                .Returns(read.Task);

            Task<List<ChatMessage>> first = _manager.LoadLastSessionAsync();
            Task<List<ChatMessage>> second = _manager.LoadLastSessionAsync();
            read.SetResult(Conversation("mine"));

            Assert.That((await first).Select(message => message.Content), Is.EqualTo(new object[] { "mine" }));
            Assert.That((await second).Select(message => message.Content), Is.EqualTo(new object[] { "mine" }));
            _persistence.Verify(
                p => p.LoadSessionAsync(It.IsAny<ChatSessionInfo>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()),
                Times.Once,
                "the second restore waits for the first one");
            VerifyNoSessionStarted("the restored chat is not a new one");
        }

        [Test]
        public async Task UserMessageTypedDuringARestoreThatFails_IsReturned()
        {
            _persistence
                .Setup(p => p.ListSessionsAsync(Key, It.IsAny<CancellationToken>()))
                .Callback(() => _manager.AddUserMessage("typed"))
                .ThrowsAsync(new InvalidOperationException("the history folder is locked"));

            var messages = await _manager.LoadLastSessionAsync();

            Assert.That(messages.Select(message => message.Content), Is.EqualTo(new object[] { "typed" }),
                "the page gets the conversation the history holds");
        }

        /// <summary>
        /// The user sends a message while the session is being read.
        /// </summary>
        private void SetupLoadDuringWhichTheUserTypes(string sessionId, bool continueSession)
        {
            _persistence
                .Setup(p => p.LoadSessionAsync(It.Is<ChatSessionInfo>(session => session.SessionId == sessionId), continueSession, It.IsAny<CancellationToken>()))
                .Callback(() => _manager.AddUserMessage("typed"))
                .ReturnsAsync(Conversation(sessionId));
        }

        [TestCase(OtherKey, TestName = "SessionToCopy_WhenAnotherSolutionOpensMeanwhile_IsNotRestored")]
        [TestCase(ChatLogConstants.NoSolutionKey, TestName = "SessionToCopy_WhenTheSolutionClosesMeanwhile_IsNotRestored")]
        public async Task SessionToCopy_WhenTheSolutionChangesMeanwhile_IsNotRestored(string keyAfterTheRead)
        {
            SetupSessions(Session("theirs", vs: "18.0_ce0e8ea2"));
            SetupCopyDuringWhichTheSolutionChanges("theirs", keyAfterTheRead);

            var messages = await _manager.LoadLastSessionAsync();

            Assert.That(messages, Is.Empty);
            Assert.That(_manager.GetHistoryCopy(), Is.Empty, "the chat of the previous solution must not become a chat of the one open now");
        }

        [Test]
        public async Task OldChatWithoutASolution_WhenASolutionOpensMeanwhile_IsNotRestored()
        {
            _persistence.SetupGet(p => p.CurrentSolutionKey).Returns(ChatLogConstants.NoSolutionKey);
            _persistence
                .Setup(p => p.ListSessionsAsync(ChatLogConstants.NoSolutionKey, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new List<ChatSessionInfo> { Session("imported", vs: null) });
            SetupCopyDuringWhichTheSolutionChanges("imported", Key);

            var messages = await _manager.LoadLastSessionAsync();

            Assert.That(messages, Is.Empty);
            Assert.That(_manager.GetHistoryCopy(), Is.Empty, "an imported chat must not move into the solution that opens while Visual Studio starts");
        }

        /// <summary>
        /// The solution changes while the session is being read.
        /// </summary>
        private void SetupCopyDuringWhichTheSolutionChanges(string sessionId, string keyAfterTheRead)
        {
            _persistence
                .Setup(p => p.LoadSessionAsync(It.Is<ChatSessionInfo>(session => session.SessionId == sessionId), false, It.IsAny<CancellationToken>()))
                .Callback(() => _persistence.SetupGet(p => p.CurrentSolutionKey).Returns(keyAfterTheRead))
                .ReturnsAsync(Conversation(sessionId));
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
                p => p.TryStartCopyAsync(It.IsAny<IReadOnlyList<ChatMessage>>(), Key, It.IsAny<CancellationToken>()),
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
                p => p.TryStartCopyAsync(It.IsAny<IReadOnlyList<ChatMessage>>(), It.IsAny<string>(), It.IsAny<CancellationToken>()),
                Times.Never);
        }

        private const string OtherKey = "2b6c1d0a9e8f7a61";

        /// <summary>
        /// Another solution is open: the chat on screen has to be replaced with the last conversation of it.
        /// </summary>
        private void SetupOpenSolution(string key, string name)
        {
            _persistence.SetupGet(p => p.CurrentSolutionKey).Returns(key);
            _persistence.SetupGet(p => p.CurrentSolution).Returns(new SolutionListing
            {
                Key = key,
                Name = name,
                Path = @"D:\Work\" + name + @"\" + name + ".sln"
            });
        }

        private void SetupSessionKey(string key)
        {
            _persistence.SetupGet(p => p.CurrentSessionSolutionKey).Returns(key);
        }

        private void SetupRestoredChatWithoutASolution()
        {
            _persistence.SetupGet(p => p.CurrentSolutionKey).Returns(ChatLogConstants.NoSolutionKey);
            _persistence
                .Setup(p => p.ListSessionsAsync(ChatLogConstants.NoSolutionKey, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new List<ChatSessionInfo>
                {
                    new ChatSessionInfo
                    {
                        SessionId = "loose",
                        Vs = Vs,
                        TabId = Tab,
                        SolutionKey = ChatLogConstants.NoSolutionKey,
                        FilePath = @"C:\LMLocalChat\ChatHistory\no-solution\202611\loose.jsonl"
                    }
                });
            _persistence
                .Setup(p => p.StartSessionWithMessagesAsync(It.IsAny<IReadOnlyList<ChatMessage>>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(true);
            SetupLoad("loose", true, Conversation("without a solution"));
            SetupSessionKey(ChatLogConstants.NoSolutionKey);
        }

        private void VerifyNoSessionStarted(string because = "the chat needs no new session")
        {
            _persistence.Verify(
                p => p.StartSessionWithMessagesAsync(It.IsAny<IReadOnlyList<ChatMessage>>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()),
                Times.Never,
                because);
        }

        [TestCase(true, false, TestName = "KeepsChatInOpenSolution_OfAnEmptyChat_IsFalseWithHistoryOnAndSettingOff")]
        [TestCase(true, true, TestName = "KeepsChatInOpenSolution_OfAnEmptyChat_IsFalseWithHistoryOnAndSettingOn")]
        [TestCase(false, false, TestName = "KeepsChatInOpenSolution_OfAnEmptyChat_IsFalseWithoutHistory")]
        public void KeepsChatInOpenSolution_OfAnEmptyChat_IsFalse(bool loggingEnabled, bool keepChat)
        {
            SetupSettings(loggingEnabled, keepChat);

            Assert.That(_manager.KeepsChatInOpenSolution(), Is.False, "an empty chat gets the last conversation of the opened solution");
        }

        [TestCase(true, false, TestName = "KeepsChatInOpenSolution_OfAChatStartedInTheOpenSolution_IsTrueWithHistoryOnAndSettingOff")]
        [TestCase(true, true, TestName = "KeepsChatInOpenSolution_OfAChatStartedInTheOpenSolution_IsTrueWithHistoryOnAndSettingOn")]
        [TestCase(false, false, TestName = "KeepsChatInOpenSolution_OfAChatStartedInTheOpenSolution_IsTrueWithoutHistory")]
        public void KeepsChatInOpenSolution_OfAChatStartedInTheOpenSolution_IsTrue(bool loggingEnabled, bool keepChat)
        {
            SetupSettings(loggingEnabled, keepChat);
            SetupSessionKey(Key);
            _manager.AddUserMessage("hello");

            Assert.That(_manager.KeepsChatInOpenSolution(), Is.True, "closing A and opening it again keeps the chat");
        }

        [Test]
        public void KeepsChatInOpenSolution_WhenTheSolutionIsClosedAgain_IsTrue()
        {
            _persistence.SetupGet(p => p.CurrentSolution).Returns((SolutionListing)null);
            _persistence.SetupGet(p => p.CurrentSolutionKey).Returns(ChatLogConstants.NoSolutionKey);
            SetupSessionKey(Key);
            _manager.AddUserMessage("hello");

            Assert.That(_manager.KeepsChatInOpenSolution(), Is.True, "a late open event must not clear the chat of a closed solution");
        }

        [TestCase(true, false, false, TestName = "KeepsChatInOpenSolution_OfAChatStartedInAnotherSolution_IsFalseWithHistoryOnAndSettingOff")]
        [TestCase(true, true, true, TestName = "KeepsChatInOpenSolution_OfAChatStartedInAnotherSolution_IsTrueWithHistoryOnAndSettingOn")]
        [TestCase(false, false, true, TestName = "KeepsChatInOpenSolution_OfAChatStartedInAnotherSolution_IsTrueWithoutHistory")]
        public void KeepsChatInOpenSolution_OfAChatStartedInAnotherSolution(bool loggingEnabled, bool keepChat, bool expected)
        {
            SetupSettings(loggingEnabled, keepChat);
            SetupSessionKey(OtherKey);
            _manager.AddUserMessage("hello");

            Assert.That(_manager.KeepsChatInOpenSolution(), Is.EqualTo(expected));
        }

        [TestCase(true, false, false, TestName = "KeepsChatInOpenSolution_OfAChatWithoutASolutionTheUserWroteIn_IsFalseWithHistoryOnAndSettingOff")]
        [TestCase(true, true, true, TestName = "KeepsChatInOpenSolution_OfAChatWithoutASolutionTheUserWroteIn_IsTrueWithHistoryOnAndSettingOn")]
        [TestCase(false, false, true, TestName = "KeepsChatInOpenSolution_OfAChatWithoutASolutionTheUserWroteIn_IsTrueWithoutHistory")]
        public void KeepsChatInOpenSolution_OfAChatWithoutASolutionTheUserWroteIn(bool loggingEnabled, bool keepChat, bool expected)
        {
            SetupSettings(loggingEnabled, keepChat);
            SetupSessionKey(ChatLogConstants.NoSolutionKey);
            _manager.AddUserMessage("hello");

            Assert.That(_manager.KeepsChatInOpenSolution(), Is.EqualTo(expected), "a chat without a solution stays only when the setting is on");
        }

        [TestCase(true, false, TestName = "KeepsChatInOpenSolution_OfARestoredChatWithoutASolution_IsFalseWithHistoryOnAndSettingOff")]
        [TestCase(true, true, TestName = "KeepsChatInOpenSolution_OfARestoredChatWithoutASolution_IsFalseWithHistoryOnAndSettingOn")]
        [TestCase(false, false, TestName = "KeepsChatInOpenSolution_OfARestoredChatWithoutASolution_IsFalseWithoutHistory")]
        public async Task KeepsChatInOpenSolution_OfARestoredChatWithoutASolution_IsFalse(bool loggingEnabled, bool keepChat)
        {
            SetupSettings(loggingEnabled, keepChat);
            SetupRestoredChatWithoutASolution();
            await _manager.LoadLastSessionAsync();

            SetupOpenSolution(Key, "LMLocal");

            Assert.That(_manager.KeepsChatInOpenSolution(), Is.False, "an imported chat of another project does not move into the opened solution");
        }

        [TestCase(true, false, false, TestName = "KeepsChatInOpenSolution_OfARestoredChatTheUserWroteIn_IsFalseWithHistoryOnAndSettingOff")]
        [TestCase(true, true, true, TestName = "KeepsChatInOpenSolution_OfARestoredChatTheUserWroteIn_IsTrueWithHistoryOnAndSettingOn")]
        [TestCase(false, false, true, TestName = "KeepsChatInOpenSolution_OfARestoredChatTheUserWroteIn_IsTrueWithoutHistory")]
        public async Task KeepsChatInOpenSolution_OfARestoredChatTheUserWroteIn(bool loggingEnabled, bool keepChat, bool expected)
        {
            SetupSettings(loggingEnabled, keepChat);
            SetupRestoredChatWithoutASolution();
            await _manager.LoadLastSessionAsync();

            _manager.AddUserMessage("my question");
            SetupOpenSolution(Key, "LMLocal");

            Assert.That(_manager.KeepsChatInOpenSolution(), Is.EqualTo(expected));
        }

        [Test]
        public async Task KeepsChatInOpenSolution_OfAChatStartedWhileAnotherWasRestored_IsTrueWithSettingOn()
        {
            SetupSettings(keepChat: true);
            SetupRestoredChatWithoutASolution();
            SetupLoadDuringWhichTheUserTypes("loose", true);
            await _manager.LoadLastSessionAsync();

            SetupOpenSolution(Key, "LMLocal");

            Assert.That(_manager.KeepsChatInOpenSolution(), Is.True, "the user started this chat, it was not restored");
        }

        [TestCase(true, false, false, TestName = "KeepsChatInOpenSolution_OfARestoredChatAskedAgain_IsFalseWithHistoryOnAndSettingOff")]
        [TestCase(true, true, true, TestName = "KeepsChatInOpenSolution_OfARestoredChatAskedAgain_IsTrueWithHistoryOnAndSettingOn")]
        [TestCase(false, false, true, TestName = "KeepsChatInOpenSolution_OfARestoredChatAskedAgain_IsTrueWithoutHistory")]
        public async Task KeepsChatInOpenSolution_OfARestoredChatAskedAgain(bool loggingEnabled, bool keepChat, bool expected)
        {
            SetupSettings(loggingEnabled, keepChat);
            SetupRestoredChatWithoutASolution();
            await _manager.LoadLastSessionAsync();

            await _manager.ReplaceHistoryWithNewSessionAsync(new[]
            {
                new ChatMessage("user", "hello"),
                new ChatMessage("assistant", "hi")
            });

            SetupOpenSolution(Key, "LMLocal");

            Assert.That(_manager.KeepsChatInOpenSolution(), Is.EqualTo(expected), "a chat that was asked again is kept only when the setting is on");
        }

        [Test]
        public void KeepsChatInOpenSolution_OfAnUnsavedChatStartedInAnotherSolution_IsTrue()
        {
            _persistence.SetupGet(p => p.IsSessionUnsaved).Returns(true);
            SetupSessionKey(OtherKey);
            _manager.AddUserMessage("hello");

            Assert.That(_manager.KeepsChatInOpenSolution(), Is.True, "a chat that is not on disk is not replaced");
        }

        [Test]
        public void BelongsToAnotherSolution_IsFalseWithoutHistory()
        {
            SetupSessionKey(OtherKey);

            Assert.That(_manager.BelongsToAnotherSolution(), Is.False);
        }

        [Test]
        public void BelongsToAnotherSolution_IsFalseWithoutAnOpenSolution()
        {
            _persistence.SetupGet(p => p.CurrentSolution).Returns((SolutionListing)null);
            SetupSessionKey(Key);
            _manager.AddUserMessage("hello");

            Assert.That(_manager.BelongsToAnotherSolution(), Is.False, "the chat keeps running with no solution open");
        }

        [Test]
        public void BelongsToAnotherSolution_IsFalseForTheOpenSolution()
        {
            SetupSessionKey(Key);
            _manager.AddUserMessage("hello");

            Assert.That(_manager.BelongsToAnotherSolution(), Is.False);
        }

        [TestCase(true, false, TestName = "BelongsToAnotherSolution_OfTheOpenSolution_IsFalseWithHistoryOnAndSettingOff")]
        [TestCase(true, true, TestName = "BelongsToAnotherSolution_OfTheOpenSolution_IsFalseWithHistoryOnAndSettingOn")]
        [TestCase(false, false, TestName = "BelongsToAnotherSolution_OfTheOpenSolution_IsFalseWithoutHistory")]
        public void BelongsToAnotherSolution_OfTheOpenSolution_IsFalseInEveryMode(bool loggingEnabled, bool keepChat)
        {
            SetupSettings(loggingEnabled, keepChat);
            SetupSessionKey(Key);
            _manager.AddUserMessage("hello");

            Assert.That(_manager.BelongsToAnotherSolution(), Is.False);
        }

        [TestCase(true, false, true, TestName = "BelongsToAnotherSolution_OfAChatWithoutASolution_IsTrueWithHistoryOnAndSettingOff")]
        [TestCase(true, true, false, TestName = "BelongsToAnotherSolution_OfAChatWithoutASolution_IsFalseWithHistoryOnAndSettingOn")]
        [TestCase(false, false, false, TestName = "BelongsToAnotherSolution_OfAChatWithoutASolution_IsFalseWithoutHistory")]
        public void BelongsToAnotherSolution_OfAChatWithoutASolution(bool loggingEnabled, bool keepChat, bool expected)
        {
            SetupSettings(loggingEnabled, keepChat);
            SetupSessionKey(ChatLogConstants.NoSolutionKey);
            _manager.AddUserMessage("hello");

            Assert.That(_manager.BelongsToAnotherSolution(), Is.EqualTo(expected), "a chat without a solution is refused only when history is saved and the setting is off");
        }

        [TestCase(true, false, true, TestName = "BelongsToAnotherSolution_OfAChatStartedInAnotherSolution_IsTrueWithHistoryOnAndSettingOff")]
        [TestCase(true, true, false, TestName = "BelongsToAnotherSolution_OfAChatStartedInAnotherSolution_IsFalseWithHistoryOnAndSettingOn")]
        [TestCase(false, false, false, TestName = "BelongsToAnotherSolution_OfAChatStartedInAnotherSolution_IsFalseWithoutHistory")]
        public void BelongsToAnotherSolution_OfAChatStartedInAnotherSolution(bool loggingEnabled, bool keepChat, bool expected)
        {
            SetupSettings(loggingEnabled, keepChat);
            SetupSessionKey(OtherKey);
            _manager.AddUserMessage("hello");

            Assert.That(_manager.BelongsToAnotherSolution(), Is.EqualTo(expected));
        }

        [Test]
        public void BelongsToAnotherSolution_IsFalseForAChatNotOnDisk()
        {
            _persistence.SetupGet(p => p.IsSessionUnsaved).Returns(true);
            SetupSessionKey(OtherKey);
            _manager.AddUserMessage("hello");

            Assert.That(_manager.BelongsToAnotherSolution(), Is.False, "the unsaved chat is written in the open solution, not refused");
        }

        [Test]
        public async Task EnsureSessionSaved_OfAChatWithoutASolution_StartsNoSession()
        {
            SetupSessionKey(ChatLogConstants.NoSolutionKey);
            _manager.AddUserMessage("hello");

            await _manager.EnsureSessionSavedAsync();
            await _manager.EnsureSessionSavedAsync();

            VerifyNoSessionStarted("a chat without a solution keeps its own session");
            Assert.That(_manager.GetHistoryCopy(), Has.Count.EqualTo(1), "the history stays as it is");
        }

        [Test]
        public async Task EnsureSessionSaved_OfAChatKeptFromAnotherSolution_StartsNoSession()
        {
            SetupSettings(keepChat: true);
            SetupSessionKey(OtherKey);
            _manager.AddUserMessage("hello");

            await _manager.EnsureSessionSavedAsync();

            VerifyNoSessionStarted("the kept chat continues in its own session");
        }

        [Test]
        public async Task EnsureSessionSaved_OfAnUnsavedSession_StartsASessionOfTheOpenSolution()
        {
            SetupSessionKey(Key);
            _persistence.SetupGet(p => p.IsSessionUnsaved).Returns(true);
            _manager.AddUserMessage("hello");

            await _manager.EnsureSessionSavedAsync();

            _persistence.Verify(
                p => p.StartSessionWithMessagesAsync(It.Is<IReadOnlyList<ChatMessage>>(m => m.Count == 1), false, It.IsAny<CancellationToken>()),
                Times.Once);
        }

        [Test]
        public async Task EnsureSessionSaved_OfAnUnsavedSessionWithoutAnOpenSolution_KeepsTheChatFolder()
        {
            _persistence.SetupGet(p => p.CurrentSolution).Returns((SolutionListing)null);
            _persistence.SetupGet(p => p.CurrentSolutionKey).Returns(ChatLogConstants.NoSolutionKey);
            _persistence.SetupGet(p => p.IsSessionUnsaved).Returns(true);
            SetupSessionKey(ChatLogConstants.NoSolutionKey);
            _manager.AddUserMessage("hello");

            await _manager.EnsureSessionSavedAsync();

            _persistence.Verify(
                p => p.StartSessionWithMessagesAsync(It.Is<IReadOnlyList<ChatMessage>>(m => m.Count == 1), true, It.IsAny<CancellationToken>()),
                Times.Once,
                "the unsaved chat stays in its folder while no solution is open");
        }

        [Test]
        public async Task EnsureSessionSaved_OfTheOpenSolution_DoesNothing()
        {
            SetupSessionKey(Key);
            _manager.AddUserMessage("hello");

            await _manager.EnsureSessionSavedAsync();

            VerifyNoSessionStarted();
        }

        [Test]
        public async Task EnsureSessionSaved_OfAnotherSolution_DoesNothing()
        {
            SetupSessionKey(OtherKey);
            _manager.AddUserMessage("hello");

            await _manager.EnsureSessionSavedAsync();

            VerifyNoSessionStarted("the chat of another solution is refused, not copied");
        }

        [Test]
        public async Task EnsureSessionSaved_OfAnEmptyChat_DoesNothing()
        {
            SetupSessionKey(ChatLogConstants.NoSolutionKey);

            await _manager.EnsureSessionSavedAsync();

            VerifyNoSessionStarted();
        }

        [Test]
        public async Task EnsureSessionSaved_WithoutAnOpenSolution_DoesNothing()
        {
            _persistence.SetupGet(p => p.CurrentSolution).Returns((SolutionListing)null);
            _persistence.SetupGet(p => p.CurrentSolutionKey).Returns(ChatLogConstants.NoSolutionKey);
            SetupSessionKey(ChatLogConstants.NoSolutionKey);
            _manager.AddUserMessage("hello");

            await _manager.EnsureSessionSavedAsync();

            VerifyNoSessionStarted("a chat without a solution stays in its folder while no solution is open");
        }
    }
}
