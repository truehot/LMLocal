using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Application.ChatSession.Messages;
using LMLocal.Application.Tool;
using LMLocal.Core.Models;
using Moq;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Application.Tool
{
    /// <summary>
    /// The decision taken for one tool call: which rule allows it, what the card does to the call, and what the journal
    /// records for it.
    /// </summary>
    [TestFixture]
    public class ToolApprovalServiceTests
    {
        private const string CallId = "ui_1";
        private const string ToolName = "create_issue";
        private const string ServerName = "github";
        private const string ArgumentsJson = "{\"title\":\"bug\"}";

        private const string CommandArgumentsJson = "{\"program\":\"npm\",\"args\":[\"test\"]}";
        private const string CommandApprovedArgumentsJson = "{\"program\":\"npm\",\"args\":[\"test\"],\"working_directory\":\"D:\\\\Work\\\\MyApp\"}";
        private const string WatchApprovedArgumentsJson = "{\"program\":\"npm\",\"args\":[\"test\",\"--\",\"--watch\"],\"working_directory\":\"D:\\\\Work\\\\MyApp\"}";
        private const string OtherFolderApprovedArgumentsJson = "{\"program\":\"npm\",\"args\":[\"test\"],\"working_directory\":\"D:\\\\Work\\\\MyApp\\\\packages\\\\ui\"}";

        private Mock<IToolApprovalRules> _rules;
        private Mock<IToolApprovalJournal> _journal;
        private Mock<IChatPersistenceService> _chatPersistence;
        private Mock<IAttentionNotifier> _attention;
        private ToolApprovalService _service;
        private List<ToolApprovalJournalEntry> _entries;
        private Guid? _chatSessionId;
        private int _sessionVersion;

        [SetUp]
        public void SetUp()
        {
            _rules = new Mock<IToolApprovalRules>();
            _journal = new Mock<IToolApprovalJournal>();
            _chatPersistence = new Mock<IChatPersistenceService>();
            _attention = new Mock<IAttentionNotifier>();

            _chatSessionId = Guid.NewGuid();
            _chatPersistence.Setup(p => p.CurrentSessionId).Returns(() => _chatSessionId);
            _sessionVersion = 0;
            _chatPersistence.Setup(p => p.SessionVersion).Returns(() => _sessionVersion);

            _entries = new List<ToolApprovalJournalEntry>();
            _journal
                .Setup(j => j.AppendAsync(It.IsAny<ToolApprovalJournalEntry>(), It.IsAny<CancellationToken>()))
                .Callback<ToolApprovalJournalEntry, CancellationToken>((entry, token) => _entries.Add(entry))
                .Returns(Task.CompletedTask);

            var time = new Mock<ITimeProvider>();
            time.SetupGet(t => t.UtcNow).Returns(new DateTime(2026, 11, 29, 14, 3, 12, DateTimeKind.Utc));

            _service = new ToolApprovalService(
                _rules.Object,
                _journal.Object,
                _chatPersistence.Object,
                _attention.Object,
                time.Object);
        }

        private void NotAnApprovedTool()
        {
            _rules
                .Setup(r => r.GetRequirementAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(ToolApprovalRequirement.NotRequired());
        }

        private void RequireApproval(string mode = ToolApprovalModes.Ask, bool allowedByConfig = false, string serverName = ServerName, bool exactCallOnly = false, string journal = ToolApprovalJournals.Mcp)
        {
            _rules
                .Setup(r => r.GetRequirementAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new ToolApprovalRequirement
                {
                    Required = true,
                    ServerName = serverName,
                    ToolName = ToolName,
                    Mode = mode,
                    AllowedByConfig = allowedByConfig,
                    ExactCallOnly = exactCallOnly,
                    Journal = journal
                });
        }

        /// <summary>What the check before the card produces for a script: the code the card shows and the line under it.</summary>
        private static ToolPreflightResult Script(string code, string note = null)
        {
            return new ToolPreflightResult { Code = code, CodeNote = note };
        }

        /// <summary>What the check before the card produces for a command: the command line, its folder and the arguments it runs with.</summary>
        private static ToolPreflightResult Command(string code = "npm test", string approvedArgumentsJson = CommandApprovedArgumentsJson)
        {
            return new ToolPreflightResult
            {
                Code = code,
                CodeNote = @"Folder: D:\Work\MyApp",
                ApprovedArgumentsJson = approvedArgumentsJson
            };
        }

        /// <summary>Starts a request and waits until the page would have received its card.</summary>
        private Task<bool> StartCard(CancellationToken ct = default)
        {
            return StartCard(null, ct);
        }

        /// <summary>Starts a request with the result of the check before the card and waits until the page would have received it.</summary>
        private Task<bool> StartCard(ToolPreflightResult preflight, CancellationToken ct = default)
        {
            var shown = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

            var request = _service.RequestAsync(
                CallId,
                ToolName,
                preflight == null ? ArgumentsJson : CommandArgumentsJson,
                preflight,
                message =>
                {
                    shown.TrySetResult(true);
                    return Task.CompletedTask;
                },
                ct);

            Assert.That(shown.Task.Wait(TimeSpan.FromSeconds(5)), Is.True, "the card message must be emitted");
            return request;
        }

        [Test]
        public async Task ToolWithoutRules_RunsWithoutCardOrJournalEntry()
        {
            NotAnApprovedTool();

            bool allowed = await _service.RequestAsync(CallId, "read_file_lines", ArgumentsJson, _ => Task.CompletedTask, CancellationToken.None);

            Assert.That(allowed, Is.True);
            Assert.That(_entries, Is.Empty, "a built-in tool writes nothing to the journal");
            _attention.Verify(a => a.RequestAttention(), Times.Never);
        }

        [Test]
        public async Task AllowedByConfig_RunsAndRecordsTheRule()
        {
            RequireApproval(mode: ToolApprovalModes.Ask, allowedByConfig: true);

            bool allowed = await _service.RequestAsync(CallId, ToolName, ArgumentsJson, _ => Task.CompletedTask, CancellationToken.None);

            Assert.That(allowed, Is.True);
            _attention.Verify(a => a.RequestAttention(), Times.Never, "a rule that already allows the tool shows no card");
            Assert.That(_entries.Count, Is.EqualTo(1));
            Assert.That(_entries[0].Decision, Is.EqualTo(ToolApprovalDecisions.ConfigAllow));
            Assert.That(_entries[0].ServerName, Is.EqualTo(ServerName));
            Assert.That(_entries[0].ToolName, Is.EqualTo(ToolName));
            Assert.That(_entries[0].ArgumentsJson, Is.EqualTo(ArgumentsJson));
            Assert.That(_entries[0].ChatSessionId, Is.EqualTo(_chatSessionId));
        }

        [Test]
        public async Task ModeAllow_RunsAndRecordsTheRule()
        {
            RequireApproval(mode: ToolApprovalModes.Allow);

            bool allowed = await _service.RequestAsync(CallId, ToolName, ArgumentsJson, _ => Task.CompletedTask, CancellationToken.None);

            Assert.That(allowed, Is.True);
            Assert.That(_entries.Single().Decision, Is.EqualTo(ToolApprovalDecisions.ModeAllow));
        }

        private const string AbcSha256 = "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad";

        [Test]
        public async Task InlineCode_JournalKeepsOnlyItsHash()
        {
            RequireApproval(mode: ToolApprovalModes.Allow, journal: ToolApprovalJournals.Script);

            await _service.RequestAsync(CallId, ToolName, "{\"action\":\"run_and_save\",\"code\":\"abc\",\"args\":[\"abc\"],\"path\":\"x.cs\"}", Script("abc", "Creates the new file 'x.cs'."), _ => Task.CompletedTask, CancellationToken.None);

            ToolApprovalJournalEntry entry = _entries.Single();
            Assert.That(entry.CodeSha256, Is.EqualTo(AbcSha256));
            Assert.That(entry.ArgumentsJson, Is.EqualTo("{\"action\":\"run_and_save\",\"args\":[\"abc\"],\"path\":\"x.cs\"}"), "only the top-level code string is dropped; the action and the destination stay");
        }

        [Test]
        public async Task SavedScript_JournalKeepsTheHashOfTheCodeShown()
        {
            RequireApproval(mode: ToolApprovalModes.Allow, journal: ToolApprovalJournals.Script);
            const string Arguments = "{\"action\":\"run\",\"path\":\"count-errors.cs\"}";

            await _service.RequestAsync(CallId, ToolName, Arguments, Script("abc"), _ => Task.CompletedTask, CancellationToken.None);

            ToolApprovalJournalEntry entry = _entries.Single();
            Assert.That(entry.CodeSha256, Is.EqualTo(AbcSha256));
            Assert.That(entry.ArgumentsJson, Is.EqualTo(Arguments));
        }

        [Test]
        public async Task CallWithoutCode_HasNoHash()
        {
            RequireApproval(mode: ToolApprovalModes.Allow);

            await _service.RequestAsync(CallId, ToolName, ArgumentsJson, _ => Task.CompletedTask, CancellationToken.None);

            Assert.That(_entries.Single().CodeSha256, Is.Null);
            Assert.That(_entries.Single().ArgumentsJson, Is.EqualTo(ArgumentsJson));
        }

        [Test]
        public async Task AskMode_AnswersOnce_ThenAsksAgain()
        {
            RequireApproval(mode: ToolApprovalModes.Ask);

            Task<bool> first = StartCard();
            Assert.That(_service.Resolve(CallId, ToolApprovalDecision.Once), Is.True);
            Assert.That(await first, Is.True);

            Task<bool> second = StartCard();
            Assert.That(_service.Resolve(CallId, ToolApprovalDecision.Once), Is.True);
            Assert.That(await second, Is.True);

            Assert.That(_entries[0].Decision, Is.EqualTo(ToolApprovalDecisions.UserOnce));
            Assert.That(_entries[1].Decision, Is.EqualTo(ToolApprovalDecisions.UserOnce));
            _attention.Verify(a => a.RequestAttention(), Times.Exactly(2));
        }

        [Test]
        public async Task SessionMode_AnswersOnce_AndTheNextCallIsSilent()
        {
            RequireApproval(mode: ToolApprovalModes.Session);

            Task<bool> first = StartCard();
            Assert.That(_service.Resolve(CallId, ToolApprovalDecision.Once), Is.True);
            Assert.That(await first, Is.True);

            bool second = await _service.RequestAsync(CallId, ToolName, ArgumentsJson, _ => Task.CompletedTask, CancellationToken.None);

            Assert.That(second, Is.True);
            Assert.That(_entries[0].Decision, Is.EqualTo(ToolApprovalDecisions.UserOnce));
            Assert.That(_entries[1].Decision, Is.EqualTo(ToolApprovalDecisions.SessionAllow), "allow once is remembered in this mode");
            _attention.Verify(a => a.RequestAttention(), Times.Once);
        }

        [Test]
        public async Task SessionDecision_CoversTheNextCallOfTheTool()
        {
            RequireApproval(mode: ToolApprovalModes.Ask);

            Task<bool> first = StartCard();
            Assert.That(_service.Resolve(CallId, ToolApprovalDecision.Session), Is.True);
            Assert.That(await first, Is.True);

            bool second = await _service.RequestAsync(CallId, ToolName, ArgumentsJson, _ => Task.CompletedTask, CancellationToken.None);

            Assert.That(second, Is.True);
            Assert.That(_entries[0].Decision, Is.EqualTo(ToolApprovalDecisions.UserSession));
            Assert.That(_entries[1].Decision, Is.EqualTo(ToolApprovalDecisions.SessionAllow));
        }

        [TestCase(ToolApprovalJournals.Mcp, false)]
        [TestCase(ToolApprovalJournals.Script, false)]
        [TestCase(ToolApprovalJournals.Command, true)]
        public async Task SessionDecision_ReturnToTheChatAfterAnother_AsksAgain(string journal, bool exactCallOnly)
        {
            RequireApproval(mode: ToolApprovalModes.Ask, exactCallOnly: exactCallOnly, journal: journal);

            Task<bool> first = StartCard(Command());
            _service.Resolve(CallId, ToolApprovalDecision.Session);
            Assert.That(await first, Is.True);

            // Another chat was opened and left without a tool call, so the session id is the same again.
            _sessionVersion += 2;

            Task<bool> second = StartCard(Command());
            Assert.That(second.IsCompleted, Is.False, "the permission ends when another chat is opened");
            _service.Resolve(CallId, ToolApprovalDecision.Deny);
            Assert.That(await second, Is.False);
        }

        [Test]
        public async Task SessionDecision_ChatChangedWhileTheCardWaits_EndsWithThatChat()
        {
            RequireApproval(mode: ToolApprovalModes.Ask);
            Guid? firstChat = _chatSessionId;

            Task<bool> first = StartCard();
            _chatSessionId = Guid.NewGuid();
            _sessionVersion++;
            _service.Resolve(CallId, ToolApprovalDecision.Session);
            Assert.That(await first, Is.True);

            Task<bool> inAnotherChat = StartCard();
            Assert.That(inAnotherChat.IsCompleted, Is.False, "the answer belongs to the chat of its card");
            _service.Resolve(CallId, ToolApprovalDecision.Deny);
            Assert.That(await inAnotherChat, Is.False);

            _chatSessionId = firstChat;
            _sessionVersion++;
            Task<bool> afterReturn = StartCard();
            Assert.That(afterReturn.IsCompleted, Is.False, "the chat was left, so its permission is gone");
            _service.Resolve(CallId, ToolApprovalDecision.Deny);
            Assert.That(await afterReturn, Is.False);
        }

        [Test]
        public async Task SessionDecision_DoesNotApplyToAnotherChat()
        {
            RequireApproval(mode: ToolApprovalModes.Ask);

            Task<bool> first = StartCard();
            _service.Resolve(CallId, ToolApprovalDecision.Session);
            await first;

            _chatSessionId = Guid.NewGuid();

            Task<bool> second = StartCard();
            Assert.That(second.IsCompleted, Is.False, "another chat asks again");
            _service.Resolve(CallId, ToolApprovalDecision.Once);
            Assert.That(await second, Is.True);
        }

        [Test]
        public async Task SessionDecision_DoesNotApplyToAnotherServerWithTheSameTool()
        {
            RequireApproval(mode: ToolApprovalModes.Ask);

            Task<bool> first = StartCard();
            _service.Resolve(CallId, ToolApprovalDecision.Session);
            await first;

            RequireApproval(mode: ToolApprovalModes.Ask, serverName: "gitlab");

            Task<bool> second = StartCard();
            Assert.That(second.IsCompleted, Is.False, "a permission belongs to one server");
            _service.Resolve(CallId, ToolApprovalDecision.Once);
            Assert.That(await second, Is.True);
        }

        [Test]
        public async Task Deny_StopsTheCallAndRecordsIt()
        {
            RequireApproval();

            Task<bool> request = StartCard();
            Assert.That(_service.Resolve(CallId, ToolApprovalDecision.Deny), Is.True);

            Assert.That(await request, Is.False);
            Assert.That(_entries.Single().Decision, Is.EqualTo(ToolApprovalDecisions.Denied));
        }

        [Test]
        public async Task Always_StoresThePermissionAndRecordsIt()
        {
            RequireApproval();

            Task<bool> request = StartCard();
            Assert.That(_service.Resolve(CallId, ToolApprovalDecision.Always), Is.True);

            Assert.That(await request, Is.True);
            Assert.That(_entries.Single().Decision, Is.EqualTo(ToolApprovalDecisions.UserAlways));
            _rules.Verify(r => r.SetAlwaysAllowAsync(It.Is<ToolApprovalRequirement>(q => q.ServerName == ServerName && q.ToolName == ToolName), It.IsAny<CancellationToken>()), Times.Once);
        }

        [Test]
        public async Task Always_WithAFailingStore_StillAllowsTheCallOnce()
        {
            RequireApproval();
            _rules
                .Setup(r => r.SetAlwaysAllowAsync(It.IsAny<ToolApprovalRequirement>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new InvalidOperationException("disk is read-only"));

            Task<bool> request = StartCard();
            _service.Resolve(CallId, ToolApprovalDecision.Always);

            Assert.That(await request, Is.True, "the answered call runs even when the permission cannot be stored");

            Task<bool> next = StartCard();
            Assert.That(next.IsCompleted, Is.False, "nothing was remembered, so the next call asks again");
            _service.Resolve(CallId, ToolApprovalDecision.Once);
            Assert.That(await next, Is.True);
        }

        [Test]
        public async Task Resolve_UnknownOrAnsweredCall_ReturnsFalse()
        {
            RequireApproval();

            Assert.That(_service.Resolve("ui_missing", ToolApprovalDecision.Once), Is.False);
            Assert.That(_service.Resolve(null, ToolApprovalDecision.Once), Is.False);

            Task<bool> request = StartCard();
            Assert.That(_service.Resolve(CallId, ToolApprovalDecision.Once), Is.True);
            Assert.That(_service.Resolve(CallId, ToolApprovalDecision.Deny), Is.False, "the second answer has no card to answer");

            Assert.That(await request, Is.True);
        }

        [Test]
        public void Cancel_ThrowsAndDropsThePendingCall()
        {
            RequireApproval();

            using (var cts = new CancellationTokenSource())
            {
                Task<bool> request = StartCard(cts.Token);
                cts.Cancel();

                Assert.CatchAsync<OperationCanceledException>(async () => await request);
                Assert.That(_service.Resolve(CallId, ToolApprovalDecision.Once), Is.False);
            }

            Assert.That(_entries.Single().Decision, Is.EqualTo(ToolApprovalDecisions.Canceled));
        }

        [Test]
        public async Task Resolve_DoesNotRunTheRestOfTheCallOnTheResolvingThread()
        {
            RequireApproval();

            var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _journal
                .Setup(j => j.AppendAsync(It.IsAny<ToolApprovalJournalEntry>(), It.IsAny<CancellationToken>()))
                .Returns((ToolApprovalJournalEntry entry, CancellationToken token) =>
                {
                    _entries.Add(entry);
                    return gate.Task;
                });

            Task<bool> request = StartCard();
            Assert.That(_service.Resolve(CallId, ToolApprovalDecision.Once), Is.True);

            Assert.That(request.IsCompleted, Is.False, "the round continues off the thread that answered the card");

            gate.SetResult(true);
            Assert.That(await request, Is.True);
        }

        [Test]
        public async Task ExactCallOnly_SessionAnswer_SilencesTheSameCommand()
        {
            RequireApproval(mode: ToolApprovalModes.Ask, exactCallOnly: true, journal: ToolApprovalJournals.Command);

            Task<bool> first = StartCard(Command());
            Assert.That(_service.Resolve(CallId, ToolApprovalDecision.Session), Is.True);
            Assert.That(await first, Is.True);

            bool second = await _service.RequestAsync(CallId, ToolName, CommandArgumentsJson, Command(), _ => Task.CompletedTask, CancellationToken.None);

            Assert.That(second, Is.True);
            _attention.Verify(a => a.RequestAttention(), Times.Once, "the same command in the same folder runs without a card");
            Assert.That(_entries[0].Decision, Is.EqualTo(ToolApprovalDecisions.UserSession));
            Assert.That(_entries[0].ArgumentsJson, Is.EqualTo(CommandApprovedArgumentsJson), "the journal shows the command with the full path of its folder");
            Assert.That(_entries[1].Decision, Is.EqualTo(ToolApprovalDecisions.SessionAllow));
            Assert.That(_entries[1].ArgumentsJson, Is.EqualTo(CommandApprovedArgumentsJson));
        }

        [TestCase(WatchApprovedArgumentsJson, "npm test -- --watch", TestName = "ExactCallOnly_AnotherArgument_AsksAgain")]
        [TestCase(OtherFolderApprovedArgumentsJson, "npm test", TestName = "ExactCallOnly_AnotherFolder_AsksAgain")]
        public async Task ExactCallOnly_AnotherCall_AsksAgain(string approvedArgumentsJson, string code)
        {
            RequireApproval(mode: ToolApprovalModes.Ask, exactCallOnly: true, journal: ToolApprovalJournals.Command);

            Task<bool> first = StartCard(Command());
            _service.Resolve(CallId, ToolApprovalDecision.Session);
            Assert.That(await first, Is.True);

            Task<bool> second = StartCard(Command(code, approvedArgumentsJson));

            Assert.That(second.IsCompleted, Is.False, "a permission covers one command in one folder only");
            _service.Resolve(CallId, ToolApprovalDecision.Deny);
            Assert.That(await second, Is.False);
        }

        [Test]
        public async Task ExactCallOnly_AnotherChat_AsksAgain()
        {
            RequireApproval(mode: ToolApprovalModes.Ask, exactCallOnly: true, journal: ToolApprovalJournals.Command);

            Task<bool> first = StartCard(Command());
            _service.Resolve(CallId, ToolApprovalDecision.Session);
            Assert.That(await first, Is.True);

            _chatSessionId = Guid.NewGuid();

            Task<bool> second = StartCard(Command());
            Assert.That(second.IsCompleted, Is.False, "the permission of a command belongs to one chat");
            _service.Resolve(CallId, ToolApprovalDecision.Deny);
            Assert.That(await second, Is.False);
        }

        [Test]
        public async Task ExactCallOnly_WithoutApprovedArguments_IsAnsweredOnce()
        {
            RequireApproval(mode: ToolApprovalModes.Ask, exactCallOnly: true, journal: ToolApprovalJournals.Command);

            Task<bool> first = StartCard(Command(approvedArgumentsJson: null));
            Assert.That(_service.Resolve(CallId, ToolApprovalDecision.Session), Is.True);
            Assert.That(await first, Is.True);

            Task<bool> second = StartCard(Command(approvedArgumentsJson: null));
            Assert.That(second.IsCompleted, Is.False, "without the arguments the card fixed there is nothing to remember");
            Assert.That(_service.Resolve(CallId, ToolApprovalDecision.Deny), Is.True);
            Assert.That(await second, Is.False);

            Assert.That(_entries[0].Decision, Is.EqualTo(ToolApprovalDecisions.UserOnce));
            Assert.That(_entries[1].Decision, Is.EqualTo(ToolApprovalDecisions.Denied));
        }

        [Test]
        public async Task ExactCallOnly_AlwaysAnswer_CountsAsOneCallAndIsNotStored()
        {
            RequireApproval(mode: ToolApprovalModes.Ask, exactCallOnly: true, journal: ToolApprovalJournals.Command);

            Task<bool> first = StartCard(Command());
            Assert.That(_service.Resolve(CallId, ToolApprovalDecision.Always), Is.True);
            Assert.That(await first, Is.True);
            _rules.Verify(r => r.SetAlwaysAllowAsync(It.IsAny<ToolApprovalRequirement>(), It.IsAny<CancellationToken>()), Times.Never);

            Task<bool> second = StartCard(Command());
            Assert.That(second.IsCompleted, Is.False, "a permanent permission never exists for an exact call");
            Assert.That(_service.Resolve(CallId, ToolApprovalDecision.Deny), Is.True);
            Assert.That(await second, Is.False);
            Assert.That(_entries[0].Decision, Is.EqualTo(ToolApprovalDecisions.UserOnce));
        }

        [Test]
        public async Task ExactCallOnly_ReachesTheCard()
        {
            RequireApproval(mode: ToolApprovalModes.Ask, exactCallOnly: true, journal: ToolApprovalJournals.Command);

            SessionToolApprovalMessage card = null;
            var shown = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            Task<bool> request = _service.RequestAsync(CallId, ToolName, CommandArgumentsJson, Command(), message =>
            {
                card = message as SessionToolApprovalMessage;
                shown.TrySetResult(true);
                return Task.CompletedTask;
            }, CancellationToken.None);

            Assert.That(shown.Task.Wait(TimeSpan.FromSeconds(5)), Is.True);
            Assert.That(card, Is.Not.Null);
            Assert.That(card.ExactCallOnly, Is.True);
            Assert.That(card.Code, Is.EqualTo("npm test"));
            Assert.That(card.CodeNote, Is.EqualTo(@"Folder: D:\Work\MyApp"));
            _service.Resolve(CallId, ToolApprovalDecision.Once);
            Assert.That(await request, Is.True);
        }

        [Test]
        public async Task WithoutExactCallOnly_CardOffersEveryAnswer()
        {
            RequireApproval(mode: ToolApprovalModes.Ask);

            SessionToolApprovalMessage card = null;
            var shown = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            Task<bool> request = _service.RequestAsync(CallId, ToolName, ArgumentsJson, message =>
            {
                card = message as SessionToolApprovalMessage;
                shown.TrySetResult(true);
                return Task.CompletedTask;
            }, CancellationToken.None);

            Assert.That(shown.Task.Wait(TimeSpan.FromSeconds(5)), Is.True);
            Assert.That(card.ExactCallOnly, Is.False);
            _service.Resolve(CallId, ToolApprovalDecision.Once);
            Assert.That(await request, Is.True);
        }

        [Test]
        public async Task Script_SessionAnswer_CoversEveryCode()
        {
            RequireApproval(mode: ToolApprovalModes.Ask, journal: ToolApprovalJournals.Script);

            Task<bool> first = StartCard(Script("abc"));
            _service.Resolve(CallId, ToolApprovalDecision.Session);
            Assert.That(await first, Is.True);

            bool second = await _service.RequestAsync(CallId, ToolName, ArgumentsJson, Script("other"), _ => Task.CompletedTask, CancellationToken.None);

            Assert.That(second, Is.True, "a script permission covers every script, not one code");
            Assert.That(_entries[1].Decision, Is.EqualTo(ToolApprovalDecisions.SessionAllow));
        }

        [Test]
        public async Task SessionAnswer_DoesNotAllowTheSameNamesOfAnotherSource()
        {
            RequireApproval(journal: ToolApprovalJournals.Mcp);
            Task<bool> mcp = StartCard();
            _service.Resolve(CallId, ToolApprovalDecision.Session);
            Assert.That(await mcp, Is.True);

            RequireApproval(journal: ToolApprovalJournals.Script);
            Task<bool> script = StartCard();

            Assert.That(script.IsCompleted, Is.False, "an MCP server with the name of a built-in source does not share its permissions");
            _service.Resolve(CallId, ToolApprovalDecision.Deny);
            Assert.That(await script, Is.False);
        }

        [Test]
        public async Task CommandWithoutArguments_JournalKeepsTheProgram()
        {
            RequireApproval(mode: ToolApprovalModes.Allow, exactCallOnly: true, journal: ToolApprovalJournals.Command);
            const string ModelArguments = "{\"program\":\"npm\"}";

            await _service.RequestAsync(CallId, ToolName, ModelArguments, new ToolPreflightResult { Code = "npm", CodeNote = @"Folder: D:\Work\MyApp" }, _ => Task.CompletedTask, CancellationToken.None);

            ToolApprovalJournalEntry entry = _entries.Single();
            Assert.That(entry.ArgumentsJson, Is.EqualTo(ModelArguments), "only a script drops the string the card showed; the program of a command stays");
            Assert.That(entry.CodeSha256, Is.EqualTo(ToolApprovalService.Sha256Hex("npm")));
        }
    }
}
