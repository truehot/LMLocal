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

        private Mock<IToolApprovalRules> _rules;
        private Mock<IToolApprovalJournal> _journal;
        private Mock<IChatPersistenceService> _chatPersistence;
        private Mock<IAttentionNotifier> _attention;
        private ToolApprovalService _service;
        private List<ToolApprovalJournalEntry> _entries;
        private Guid? _chatSessionId;

        [SetUp]
        public void SetUp()
        {
            _rules = new Mock<IToolApprovalRules>();
            _journal = new Mock<IToolApprovalJournal>();
            _chatPersistence = new Mock<IChatPersistenceService>();
            _attention = new Mock<IAttentionNotifier>();

            _chatSessionId = Guid.NewGuid();
            _chatPersistence.Setup(p => p.CurrentSessionId).Returns(() => _chatSessionId);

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

        private void RequireApproval(string mode = ToolApprovalModes.Ask, bool allowedByConfig = false, string serverName = ServerName)
        {
            _rules
                .Setup(r => r.GetRequirementAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new ToolApprovalRequirement
                {
                    Required = true,
                    ServerName = serverName,
                    ToolName = ToolName,
                    Mode = mode,
                    AllowedByConfig = allowedByConfig
                });
        }

        /// <summary>Starts a request and waits until the page would have received its card.</summary>
        private Task<bool> StartCard(CancellationToken ct = default(CancellationToken))
        {
            var shown = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

            var request = _service.RequestAsync(
                CallId,
                ToolName,
                ArgumentsJson,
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
            RequireApproval(mode: ToolApprovalModes.Allow);

            await _service.RequestAsync(CallId, ToolName, "{\"action\":\"run_and_save\",\"code\":\"abc\",\"args\":[\"abc\"],\"path\":\"x.cs\"}", "abc", "Creates the new file 'x.cs'.", _ => Task.CompletedTask, CancellationToken.None);

            ToolApprovalJournalEntry entry = _entries.Single();
            Assert.That(entry.CodeSha256, Is.EqualTo(AbcSha256));
            Assert.That(entry.ArgumentsJson, Is.EqualTo("{\"action\":\"run_and_save\",\"args\":[\"abc\"],\"path\":\"x.cs\"}"), "only the top-level code string is dropped; the action and the destination stay");
        }

        [Test]
        public async Task SavedScript_JournalKeepsTheHashOfTheCodeShown()
        {
            RequireApproval(mode: ToolApprovalModes.Allow);
            const string Arguments = "{\"action\":\"run\",\"path\":\"count-errors.cs\"}";

            await _service.RequestAsync(CallId, ToolName, Arguments, "abc", null, _ => Task.CompletedTask, CancellationToken.None);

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
            _rules.Verify(r => r.SetAlwaysAllowAsync(ServerName, ToolName, It.IsAny<CancellationToken>()), Times.Once);
        }

        [Test]
        public async Task Always_WithAFailingStore_StillAllowsTheCallOnce()
        {
            RequireApproval();
            _rules
                .Setup(r => r.SetAlwaysAllowAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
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
    }
}
