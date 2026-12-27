using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Application.Chat;
using LMLocal.Application.ChatSession;
using LMLocal.Application.ChatSession.Messages;
using LMLocal.Application.ChatSessionStream;
using LMLocal.Application.SubAgents;
using LMLocal.Application.Tool;
using LMLocal.Application.Usage;
using LMLocal.Core.Models;
using Moq;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Internal
{
    /// <summary>
    /// The approval of a tool call inside one round of the main chat: where the card lands, what a refusal does to the
    /// call and what the model is told about it.
    /// </summary>
    [TestFixture]
    public class ChatSessionOrchestratorApprovalTests
    {
        private Mock<IChatStreamService> _chatService;
        private Mock<IToolExecutionManager> _toolManager;
        private Mock<IHistoryCompactor> _compactor;
        private Mock<IToolRoundSnapshots> _snapshots;
        private Mock<IToolApprovalService> _approval;
        private List<SessionMessage> _messages;
        private List<List<ToolResultMessage>> _rounds;
        private ToolCallRecord[] _streamedCalls;

        [SetUp]
        public void SetUp()
        {
            _chatService = new Mock<IChatStreamService>();
            _toolManager = new Mock<IToolExecutionManager>();
            _compactor = new Mock<IHistoryCompactor>();
            _snapshots = new Mock<IToolRoundSnapshots>();
            _approval = new Mock<IToolApprovalService>();
            _messages = new List<SessionMessage>();
            _rounds = new List<List<ToolResultMessage>>();
            _streamedCalls = null;
            _preflight = null;

            _toolManager.Setup(t => t.GetProcessingMessage(It.IsAny<ToolCallRecord>())).Returns("processing");
        }

        private Mock<IToolPreflight> _preflight;

        private ChatSessionOrchestrator CreateOrchestrator()
        {
            return new OrchestratorTestBuilder
            {
                ChatService = _chatService,
                ToolManager = _toolManager,
                Compactor = _compactor,
                Snapshots = _snapshots,
                ApprovalService = _approval,
                Preflight = _preflight
            }.Build();
        }

        [Test]
        public async Task Preflight_RejectedCall_GoesBackWithoutCardOrRun()
        {
            SetupOneToolRound("csharp_script");
            ToolRuns();
            _preflight = new Mock<IToolPreflight>();
            _preflight
                .Setup(p => p.CheckAsync("csharp_script", It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new ToolPreflightResult { RejectedResult = "does not compile", RejectedMessage = "Script not run" });

            await RunSessionAsync();

            _approval.Verify(a => a.RequestAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Func<SessionMessage, Task>>(), It.IsAny<CancellationToken>()), Times.Never);
            _approval.Verify(a => a.RequestAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<ToolPreflightResult>(), It.IsAny<Func<SessionMessage, Task>>(), It.IsAny<CancellationToken>()), Times.Never);
            _toolManager.Verify(t => t.ExecuteToolAsync(It.IsAny<ToolCallRecord>(), It.IsAny<CancellationToken>(), It.IsAny<IProgress<ToolActivityEvent>>(), It.IsAny<ToolExecutionBudget>(), It.IsAny<UsageCallContext>()), Times.Never);
            Assert.That(_rounds[1].Single().Result, Is.EqualTo("does not compile"));
        }

        [Test]
        public async Task Preflight_Code_IsShownOnTheCard()
        {
            SetupOneToolRound("csharp_script");
            ToolRuns();
            _preflight = new Mock<IToolPreflight>();
            _preflight
                .Setup(p => p.CheckAsync("csharp_script", It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new ToolPreflightResult { Code = "Console.WriteLine(1);" });
            _approval
                .Setup(a => a.RequestAsync(It.IsAny<string>(), "csharp_script", It.IsAny<string>(), It.Is<ToolPreflightResult>(p => p.Code == "Console.WriteLine(1);"), It.IsAny<Func<SessionMessage, Task>>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(true);

            await RunSessionAsync();

            _approval.Verify(a => a.RequestAsync(It.IsAny<string>(), "csharp_script", It.IsAny<string>(), It.Is<ToolPreflightResult>(p => p.Code == "Console.WriteLine(1);"), It.IsAny<Func<SessionMessage, Task>>(), It.IsAny<CancellationToken>()), Times.Once);
            _toolManager.Verify(t => t.ExecuteToolAsync(It.IsAny<ToolCallRecord>(), It.IsAny<CancellationToken>(), It.IsAny<IProgress<ToolActivityEvent>>(), It.IsAny<ToolExecutionBudget>(), It.IsAny<UsageCallContext>()), Times.Once);
        }

        [TestCase(null, "{\"a\":1}")]
        [TestCase("{\"a\":2}", "{\"a\":2}")]
        public async Task Preflight_ApprovedArguments_AreWhatRuns(string approved, string expected)
        {
            SetupOneToolRound("run_command");
            ToolRuns();
            _preflight = new Mock<IToolPreflight>();
            _preflight
                .Setup(p => p.CheckAsync("run_command", It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new ToolPreflightResult { Code = "npm install", ApprovedArgumentsJson = approved });
            _approval
                .Setup(a => a.RequestAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<ToolPreflightResult>(), It.IsAny<Func<SessionMessage, Task>>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(true);

            await RunSessionAsync();

            _toolManager.Verify(
                t => t.ExecuteToolAsync(It.Is<ToolCallRecord>(c => c.CallId == "call1" && c.FunctionName == "run_command" && c.ArgumentsJson == expected), It.IsAny<CancellationToken>(), It.IsAny<IProgress<ToolActivityEvent>>(), It.IsAny<ToolExecutionBudget>(), It.IsAny<UsageCallContext>()),
                Times.Once);
        }

        [Test]
        public async Task Preflight_CodeNote_IsShownOnTheCard()
        {
            SetupOneToolRound("csharp_script");
            ToolRuns();
            _preflight = new Mock<IToolPreflight>();
            _preflight
                .Setup(p => p.CheckAsync("csharp_script", It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new ToolPreflightResult { Code = "Console.WriteLine(1);", CodeNote = "Replaces the existing file 'x.cs'." });
            _approval
                .Setup(a => a.RequestAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<ToolPreflightResult>(), It.IsAny<Func<SessionMessage, Task>>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(true);

            await RunSessionAsync();

            _approval.Verify(
                a => a.RequestAsync(It.IsAny<string>(), "csharp_script", It.IsAny<string>(), It.Is<ToolPreflightResult>(p => p.Code == "Console.WriteLine(1);" && p.CodeNote == "Replaces the existing file 'x.cs'."), It.IsAny<Func<SessionMessage, Task>>(), It.IsAny<CancellationToken>()),
                Times.Once);
        }

        [Test]
        public async Task Preflight_Code_GoesToTheChatUnderItsCall()
        {
            SetupOneToolRound("csharp_script");
            ToolRuns();
            _preflight = new Mock<IToolPreflight>();
            _preflight
                .Setup(p => p.CheckAsync("csharp_script", It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new ToolPreflightResult { Code = "Console.WriteLine(1);" });
            _approval
                .Setup(a => a.RequestAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<ToolPreflightResult>(), It.IsAny<Func<SessionMessage, Task>>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(true);

            await RunSessionAsync();

            var toolMessages = _messages.OfType<SessionToolCallMessage>().ToList();
            var start = toolMessages.Single(m => m.Type == SessionMessageType.StreamToolCall);
            var code = toolMessages.Single(m => m.Type == SessionMessageType.StreamToolCode);
            var end = toolMessages.Single(m => m.Type == SessionMessageType.StreamToolEnd);
            Assert.That(code.CallId, Is.EqualTo(start.CallId));
            Assert.That(code.FunctionName, Is.EqualTo("csharp_script"));
            Assert.That(code.Code, Is.EqualTo("Console.WriteLine(1);"));
            Assert.That(toolMessages.IndexOf(code), Is.GreaterThan(toolMessages.IndexOf(start)).And.LessThan(toolMessages.IndexOf(end)));
        }

        [Test]
        public async Task Preflight_RejectedCallWithCode_StillShowsTheCode()
        {
            SetupOneToolRound("csharp_script");
            ToolRuns();
            _preflight = new Mock<IToolPreflight>();
            _preflight
                .Setup(p => p.CheckAsync("csharp_script", It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new ToolPreflightResult { RejectedResult = "does not compile", RejectedMessage = "Script not run", Code = "Console.WriteLine(" });

            await RunSessionAsync();

            var code = _messages.OfType<SessionToolCallMessage>().Single(m => m.Type == SessionMessageType.StreamToolCode);
            Assert.That(code.Code, Is.EqualTo("Console.WriteLine("));
        }

        [Test]
        public async Task DeniedCommand_IsNotExecuted()
        {
            SetupOneToolRound("run_command");
            ToolRuns();
            _preflight = new Mock<IToolPreflight>();
            _preflight
                .Setup(p => p.CheckAsync("run_command", It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new ToolPreflightResult { Code = "npx eslint src --fix", CodeNote = "Folder: C:\\Work\\site\\web" });
            _approval
                .Setup(a => a.RequestAsync(It.IsAny<string>(), "run_command", It.IsAny<string>(), It.Is<ToolPreflightResult>(p => p.Code == "npx eslint src --fix"), It.IsAny<Func<SessionMessage, Task>>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(false);

            await RunSessionAsync();

            _toolManager.Verify(t => t.ExecuteToolAsync(It.IsAny<ToolCallRecord>(), It.IsAny<CancellationToken>(), It.IsAny<IProgress<ToolActivityEvent>>(), It.IsAny<ToolExecutionBudget>(), It.IsAny<UsageCallContext>()), Times.Never);
            Assert.That(_rounds[1].Single().Result, Is.EqualTo("User denied the tool call."));
        }

        [Test]
        public async Task ToolWithoutPreflightCode_SendsNoCode()
        {
            SetupOneToolRound("create_issue");
            ToolRuns();
            _approval
                .Setup(a => a.RequestAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Func<SessionMessage, Task>>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(true);

            await RunSessionAsync();

            Assert.That(_messages.OfType<SessionToolCallMessage>().Any(m => m.Type == SessionMessageType.StreamToolCode), Is.False);
        }

        [Test]
        public async Task Preflight_Result_ReachesTheApprovalService()
        {
            SetupOneToolRound("run_command");
            ToolRuns();
            _preflight = new Mock<IToolPreflight>();
            _preflight
                .Setup(p => p.CheckAsync("run_command", It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new ToolPreflightResult { Code = "npm test", CodeNote = "Folder: D:\\Work\\MyApp", ApprovedArgumentsJson = "{\"program\":\"npm\",\"args\":[\"test\"]}" });
            _approval
                .Setup(a => a.RequestAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<ToolPreflightResult>(), It.IsAny<Func<SessionMessage, Task>>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(true);

            await RunSessionAsync();

            _approval.Verify(
                a => a.RequestAsync(
                    It.IsAny<string>(),
                    "run_command",
                    "{\"a\":1}",
                    It.Is<ToolPreflightResult>(p => p.Code == "npm test" && p.CodeNote == "Folder: D:\\Work\\MyApp" && p.ApprovedArgumentsJson == "{\"program\":\"npm\",\"args\":[\"test\"]}"),
                    It.IsAny<Func<SessionMessage, Task>>(),
                    It.IsAny<CancellationToken>()),
                Times.Once,
                "the approval service decides with everything the check before the card produced");
        }

        [Test]
        public async Task ApprovedArguments_DoNotChangeTheCallOfTheModel()
        {
            SetupOneToolRound("run_command");
            ToolRuns();
            _preflight = new Mock<IToolPreflight>();
            _preflight
                .Setup(p => p.CheckAsync("run_command", It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new ToolPreflightResult { Code = "npm test", ApprovedArgumentsJson = "{\"program\":\"npm\",\"args\":[\"test\"]}" });
            _approval
                .Setup(a => a.RequestAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<ToolPreflightResult>(), It.IsAny<Func<SessionMessage, Task>>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(true);

            await RunSessionAsync();

            Assert.That(_streamedCalls.Single().ArgumentsJson, Is.EqualTo("{\"a\":1}"), "the chat history keeps the call as the model sent it");
        }

        /// <summary>Two generations: the first asks for one tool call, the second answers without tools.</summary>
        private void SetupOneToolRound(string toolName)
        {
            _chatService
                .Setup(s => s.GenerateStreamAsync(
                    It.IsAny<GenerateStreamContext>(),
                    It.IsAny<List<ToolResultMessage>>(),
                    It.IsAny<Func<TextStreamChunk, TokenGenerationStats, Task>>(),
                    It.IsAny<Func<StreamCompletionResult, Task>>(),
                    It.IsAny<Func<RateLimitWaitInfo, Task>>(),
                    It.IsAny<CancellationToken>()))
                .Returns<GenerateStreamContext, List<ToolResultMessage>, Func<TextStreamChunk, TokenGenerationStats, Task>, Func<StreamCompletionResult, Task>, Func<RateLimitWaitInfo, Task>, CancellationToken>(
                    async (context, toolResults, onChunk, onComplete, onRateLimitWait, ct) =>
                    {
                        _rounds.Add(toolResults?.ToList() ?? new List<ToolResultMessage>());

                        ToolCallRecord[] calls = new ToolCallRecord[0];
                        if (_rounds.Count == 1)
                        {
                            _streamedCalls = new[] { new ToolCallRecord { CallId = "call1", FunctionName = toolName, ArgumentsJson = "{\"a\":1}" } };
                            calls = _streamedCalls;
                        }

                        var result = new StreamCompletionResult
                        {
                            StopReason = StreamStopReason.Completed,
                            FinishReason = _rounds.Count == 1 ? "tool_calls" : "stop",
                            ToolCalls = calls
                        };

                        if (onComplete != null)
                            await onComplete(result).ConfigureAwait(false);
                    });
        }

        private void ToolRuns()
        {
            _toolManager
                .Setup(t => t.ExecuteToolAsync(
                    It.IsAny<ToolCallRecord>(),
                    It.IsAny<CancellationToken>(),
                    It.IsAny<IProgress<ToolActivityEvent>>(),
                    It.IsAny<ToolExecutionBudget>(),
                    It.IsAny<UsageCallContext>()))
                .ReturnsAsync(new ToolExecutionResult { Result = "ok", CompletionMessage = "done" });
        }

        private Task OnMessage(SessionMessage message)
        {
            _messages.Add(message);
            return Task.CompletedTask;
        }

        private Task RunSessionAsync()
        {
            return CreateOrchestrator().RunSessionAsync(
                new GenerateStreamContext { Prompt = "prompt", ModelId = "m" },
                OnMessage,
                CancellationToken.None);
        }

        [Test]
        public async Task Card_FollowsTheCallItBelongsTo()
        {
            SetupOneToolRound("create_issue");
            ToolRuns();

            string approvedCallId = null;
            _approval
                .Setup(a => a.RequestAsync(
                    It.IsAny<string>(),
                    "create_issue",
                    "{\"a\":1}",
                    It.IsAny<Func<SessionMessage, Task>>(),
                    It.IsAny<CancellationToken>()))
                .Returns(async (string callId, string toolName, string argumentsJson, Func<SessionMessage, Task> onMessage, CancellationToken token) =>
                {
                    approvedCallId = callId;
                    await onMessage(new SessionToolApprovalMessage
                    {
                        Type = SessionMessageType.StreamToolApproval,
                        CallId = callId,
                        ServerName = "github",
                        ToolName = toolName,
                        ArgumentsJson = argumentsJson
                    }).ConfigureAwait(false);
                    return true;
                });

            await RunSessionAsync().ConfigureAwait(false);

            var call = _messages.First(m => m.Type == SessionMessageType.StreamToolCall) as SessionToolCallMessage;
            var card = _messages.First(m => m.Type == SessionMessageType.StreamToolApproval) as SessionToolApprovalMessage;

            Assert.That(card, Is.Not.Null);
            Assert.That(card.CallId, Is.EqualTo(call.CallId), "the card is attached to the call the page already shows");
            Assert.That(approvedCallId, Is.EqualTo(call.CallId));
            Assert.That(
                _messages.IndexOf(card),
                Is.GreaterThan(_messages.IndexOf(call)),
                "the call must be on screen before the card asks about it");
            Assert.That(card.ServerName, Is.EqualTo("github"));
            Assert.That(card.ArgumentsJson, Is.EqualTo("{\"a\":1}"));
        }

        [Test]
        public async Task DeniedCall_IsNotExecuted_AndTheModelIsTold()
        {
            SetupOneToolRound("create_issue");
            ToolRuns();
            _approval
                .Setup(a => a.RequestAsync(
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<Func<SessionMessage, Task>>(),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync(false);

            await RunSessionAsync().ConfigureAwait(false);

            _toolManager.Verify(
                t => t.ExecuteToolAsync(
                    It.IsAny<ToolCallRecord>(),
                    It.IsAny<CancellationToken>(),
                    It.IsAny<IProgress<ToolActivityEvent>>(),
                    It.IsAny<ToolExecutionBudget>(),
                    It.IsAny<UsageCallContext>()),
                Times.Never,
                "a denied call never reaches the tool");

            var end = _messages.First(m => m.Type == SessionMessageType.StreamToolEnd) as SessionToolCallMessage;
            Assert.That(end.IsError, Is.True);
            Assert.That(end.Message, Is.EqualTo("User denied the tool call."));

            Assert.That(_rounds.Count, Is.EqualTo(2));
            Assert.That(_rounds[1].Single().Result, Is.EqualTo("User denied the tool call."),
                "the model reads why the call produced nothing");
        }

        [Test]
        public async Task ApprovalWait_DoesNotConsumeTheToolTimeout()
        {
            SetupOneToolRound("create_issue");
            ToolRuns();

            bool timeoutAskedBeforeTheAnswer = true;
            _approval
                .Setup(a => a.RequestAsync(
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<Func<SessionMessage, Task>>(),
                    It.IsAny<CancellationToken>()))
                .Returns((string callId, string toolName, string argumentsJson, Func<SessionMessage, Task> onMessage, CancellationToken token) =>
                {
                    timeoutAskedBeforeTheAnswer = _toolManager.Invocations.Any(i => i.Method.Name == nameof(IToolExecutionManager.GetToolTimeout));
                    return Task.FromResult(true);
                });

            await RunSessionAsync().ConfigureAwait(false);

            Assert.That(timeoutAskedBeforeTheAnswer, Is.False, "the timeout of the tool starts after the user answered");
            _toolManager.Verify(t => t.GetToolTimeout("create_issue"), Times.Once);
        }

        [Test]
        public async Task EveryCall_AsksTheApprovalServiceWithItsNameAndArguments()
        {
            SetupOneToolRound("read_file_lines");
            ToolRuns();
            _approval
                .Setup(a => a.RequestAsync(
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<Func<SessionMessage, Task>>(),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync(true);

            await RunSessionAsync().ConfigureAwait(false);

            _approval.Verify(
                a => a.RequestAsync(It.IsAny<string>(), "read_file_lines", "{\"a\":1}", It.IsAny<Func<SessionMessage, Task>>(), It.IsAny<CancellationToken>()),
                Times.Once,
                "the rules decide whether a card is needed, not the runner");
            Assert.That(_messages.Any(m => m.Type == SessionMessageType.StreamToolApproval), Is.False);
        }
    }
}
