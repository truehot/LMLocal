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
using LMLocal.Core.Models;
using Moq;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Internal
{
    /// <summary>
    /// A regenerate/edit request replaces the last exchange once, before the first round, and the round itself starts
    /// only when there was something to replace.
    /// </summary>
    [TestFixture]
    public class ChatSessionOrchestratorReplaceLastTests
    {
        private Mock<IChatStreamService> _chatServiceMock;
        private Mock<IToolExecutionManager> _toolManagerMock;
        private Mock<IHistoryCompactor> _compactorMock;
        private Mock<IChatHistoryManager> _historyMock;
        private Mock<IToolRoundSnapshots> _snapshotsMock;
        private Mock<ISubAgentsParallelPolicy> _parallelPolicyMock;
        private Mock<ISubAgentsParallelRunner> _parallelRunnerMock;

        /// <summary>Id of the request the replaced answer belonged to.</summary>
        private const string ReplacedRequestId = "replaced-request";

        [SetUp]
        public void SetUp()
        {
            _chatServiceMock = new Mock<IChatStreamService>();
            _toolManagerMock = new Mock<IToolExecutionManager>();
            _compactorMock = new Mock<IHistoryCompactor>();
            _historyMock = new Mock<IChatHistoryManager>();
            _snapshotsMock = new Mock<IToolRoundSnapshots>();
            _parallelPolicyMock = new Mock<ISubAgentsParallelPolicy>();
            _parallelRunnerMock = new Mock<ISubAgentsParallelRunner>();

            _historyMock
                .Setup(h => h.CheckLastExchange(It.IsAny<string>()))
                .Returns(new TruncateLastExchangeResult(TruncateLastExchangeOutcome.Replaced, ReplacedRequestId));

            _chatServiceMock
                .Setup(s => s.GenerateStreamAsync(
                    It.IsAny<GenerateStreamContext>(),
                    It.IsAny<List<ToolResultMessage>>(),
                    It.IsAny<Func<TextStreamChunk, TokenGenerationStats, Task>>(),
                    It.IsAny<Func<StreamCompletionResult, Task>>(),
                    It.IsAny<Func<RateLimitWaitInfo, Task>>(),
                    It.IsAny<CancellationToken>()))
                .Returns<GenerateStreamContext, List<ToolResultMessage>, Func<TextStreamChunk, TokenGenerationStats, Task>, Func<StreamCompletionResult, Task>, Func<RateLimitWaitInfo, Task>, CancellationToken>(
                    async (gctx, toolResults, onChunk, onComplete, onRateLimitWait, ct) =>
                    {
                        if (onComplete != null)
                        {
                            await onComplete(new StreamCompletionResult
                            {
                                StopReason = StreamStopReason.Completed,
                                FinishReason = "stop"
                            }).ConfigureAwait(false);
                        }
                    });

        }

        private ChatSessionOrchestrator CreateOrchestrator()
        {
            return new OrchestratorTestBuilder
            {
                ChatService = _chatServiceMock,
                ToolManager = _toolManagerMock,
                Compactor = _compactorMock,
                History = _historyMock,
                Snapshots = _snapshotsMock,
                ParallelPolicy = _parallelPolicyMock,
                ParallelRunner = _parallelRunnerMock.Object
            }.Build();
        }

        private static List<SessionMessage> Collect(SessionMessage message, List<SessionMessage> into)
        {
            into.Add(message);
            return into;
        }

        [Test]
        public async Task ReplaceAnswer_TruncatesOnceBeforeTheFirstRound()
        {
            _historyMock
                .Setup(h => h.TruncateLastExchangeAsync(true, It.IsAny<string>(), It.IsAny<string>()))
                .ReturnsAsync(new TruncateLastExchangeResult(TruncateLastExchangeOutcome.Replaced, ReplacedRequestId));

            var messages = new List<SessionMessage>();
            var orchestrator = CreateOrchestrator();
            var context = new GenerateStreamContext
            {
                Prompt = string.Empty,
                ModelId = "m",
                ReplaceLast = ReplaceLastModes.Answer,
                ReplaceLastPrompt = "the prompt on screen"
            };

            await orchestrator.RunSessionAsync(
                context,
                msg => { messages.Add(msg); return Task.CompletedTask; },
                CancellationToken.None).ConfigureAwait(false);

            _historyMock.Verify(h => h.TruncateLastExchangeAsync(true, "the prompt on screen", It.IsAny<string>()), Times.Once);
            _snapshotsMock.Verify(s => s.DiscardReplacedRequestAsync(ReplacedRequestId, It.IsAny<CancellationToken>()), Times.Once,
                "The files of the replaced answer are discarded once");
            _chatServiceMock.Verify(s => s.GenerateStreamAsync(
                It.IsAny<GenerateStreamContext>(),
                It.IsAny<List<ToolResultMessage>>(),
                It.IsAny<Func<TextStreamChunk, TokenGenerationStats, Task>>(),
                It.IsAny<Func<StreamCompletionResult, Task>>(),
                It.IsAny<Func<RateLimitWaitInfo, Task>>(),
                It.IsAny<CancellationToken>()), Times.Once);

            Assert.That(messages.Exists(m => m.Type == SessionMessageType.ChatSessionError), Is.False);
        }

        [Test]
        public async Task ReplaceExchange_TruncatesWithThePromptIncluded()
        {
            _historyMock
                .Setup(h => h.TruncateLastExchangeAsync(false, It.IsAny<string>(), It.IsAny<string>()))
                .ReturnsAsync(new TruncateLastExchangeResult(TruncateLastExchangeOutcome.Replaced, ReplacedRequestId));

            var orchestrator = CreateOrchestrator();
            var context = new GenerateStreamContext
            {
                Prompt = "corrected prompt",
                ModelId = "m",
                ReplaceLast = ReplaceLastModes.Exchange,
                ReplaceLastPrompt = "old prompt"
            };

            await orchestrator.RunSessionAsync(
                context,
                _ => Task.CompletedTask,
                CancellationToken.None).ConfigureAwait(false);

            _historyMock.Verify(h => h.TruncateLastExchangeAsync(false, "old prompt", It.IsAny<string>()), Times.Once);
            _historyMock.Verify(h => h.TruncateLastExchangeAsync(true, It.IsAny<string>(), It.IsAny<string>()), Times.Never);
            _snapshotsMock.Verify(s => s.DiscardReplacedRequestAsync(ReplacedRequestId, It.IsAny<CancellationToken>()), Times.Once);
        }

        [Test]
        public async Task ReplaceLast_NothingToReplace_SendsRefusalAndSkipsTheRound()
        {
            _historyMock
                .Setup(h => h.CheckLastExchange(It.IsAny<string>()))
                .Returns(new TruncateLastExchangeResult(TruncateLastExchangeOutcome.NothingToReplace));

            var messages = new List<SessionMessage>();
            var orchestrator = CreateOrchestrator();
            var context = new GenerateStreamContext
            {
                Prompt = string.Empty,
                ModelId = "m",
                ReplaceLast = ReplaceLastModes.Answer
            };

            await orchestrator.RunSessionAsync(
                context,
                msg => { messages.Add(msg); return Task.CompletedTask; },
                CancellationToken.None).ConfigureAwait(false);

            AssertRefused(messages);
        }

        [Test]
        public async Task ReplaceLast_OutOfSync_SendsRefusalAndSkipsTheRound()
        {
            _historyMock
                .Setup(h => h.CheckLastExchange(It.IsAny<string>()))
                .Returns(new TruncateLastExchangeResult(TruncateLastExchangeOutcome.OutOfSync));

            var messages = new List<SessionMessage>();
            var orchestrator = CreateOrchestrator();
            var context = new GenerateStreamContext
            {
                Prompt = "corrected",
                ModelId = "m",
                ReplaceLast = ReplaceLastModes.Exchange,
                ReplaceLastPrompt = "prompt that was never committed"
            };

            await orchestrator.RunSessionAsync(
                context,
                msg => { messages.Add(msg); return Task.CompletedTask; },
                CancellationToken.None).ConfigureAwait(false);

            AssertRefused(messages);

            var error = messages.Find(m => m.Type == SessionMessageType.ChatSessionError);
            Assert.That(error.Payload, Does.Contain("out of sync"),
                "An out-of-sync prompt must say that nothing was changed");
        }

        [TestCase("Answer")]
        [TestCase("answr")]
        [TestCase("anything")]
        public async Task ReplaceLast_UnknownMode_LeavesTheHistoryAloneAndRunsTheRound(string mode)
        {
            var messages = new List<SessionMessage>();
            var orchestrator = CreateOrchestrator();
            var context = new GenerateStreamContext
            {
                Prompt = "hello",
                ModelId = "m",
                ReplaceLast = mode,
                ReplaceLastPrompt = "hello"
            };

            await orchestrator.RunSessionAsync(
                context,
                msg => { messages.Add(msg); return Task.CompletedTask; },
                CancellationToken.None).ConfigureAwait(false);

            _historyMock.Verify(h => h.TruncateLastExchangeAsync(It.IsAny<bool>(), It.IsAny<string>(), It.IsAny<string>()), Times.Never,
                "An unknown mode must never drop a prompt");
            _snapshotsMock.Verify(s => s.DiscardReplacedRequestAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never,
                "No answer is replaced, so no files are discarded");
            _chatServiceMock.Verify(s => s.GenerateStreamAsync(
                It.IsAny<GenerateStreamContext>(),
                It.IsAny<List<ToolResultMessage>>(),
                It.IsAny<Func<TextStreamChunk, TokenGenerationStats, Task>>(),
                It.IsAny<Func<StreamCompletionResult, Task>>(),
                It.IsAny<Func<RateLimitWaitInfo, Task>>(),
                It.IsAny<CancellationToken>()), Times.Once);
        }

        /// <summary>
        /// The UI reads an error that arrives before ChatSessionStart as "the history was not changed" and draws the chat
        /// again from it, so a refusal must never announce a start.
        /// </summary>
        private static void AssertRefused(List<SessionMessage> messages)
        {
            var error = messages.Find(m => m.Type == SessionMessageType.ChatSessionError);
            Assert.That(error, Is.Not.Null, "A refusal must be reported");

            Assert.That(messages.Exists(m => m.Type == SessionMessageType.ChatSessionStart), Is.False,
                "The session must not announce a start when the round never runs");
        }

        [Test]
        public async Task NormalPrompt_DoesNotTouchTheHistory()
        {
            var orchestrator = CreateOrchestrator();
            var context = new GenerateStreamContext { Prompt = "hello", ModelId = "m" };

            await orchestrator.RunSessionAsync(
                context,
                _ => Task.CompletedTask,
                CancellationToken.None).ConfigureAwait(false);

            _historyMock.Verify(h => h.TruncateLastExchangeAsync(It.IsAny<bool>(), It.IsAny<string>(), It.IsAny<string>()), Times.Never);
            _snapshotsMock.Verify(s => s.DiscardReplacedRequestAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        }

        [TestCase(null)]
        [TestCase(ReplaceLastModes.Answer)]
        [TestCase(ReplaceLastModes.Exchange)]
        public async Task ChatOfAnotherSolution_RefusesTheRequest_AndRunsNoRound(string replaceLast)
        {
            _historyMock.Setup(h => h.BelongsToAnotherSolution()).Returns(true);

            var messages = new List<SessionMessage>();
            var orchestrator = CreateOrchestrator();
            var context = new GenerateStreamContext
            {
                Prompt = "corrected prompt",
                ModelId = "m",
                ReplaceLast = replaceLast,
                ReplaceLastPrompt = "the prompt on screen"
            };

            await orchestrator.RunSessionAsync(
                context,
                msg => { messages.Add(msg); return Task.CompletedTask; },
                CancellationToken.None).ConfigureAwait(false);

            var refusal = messages.Find(m => m.Type == SessionMessageType.ChatOfAnotherSolution);
            Assert.That(refusal, Is.Not.Null, "A chat of another solution refuses the prompt");
            Assert.That(refusal.Payload, Is.EqualTo("This chat was not started in the open solution or folder. Your prompt was not sent."));
            Assert.That(messages.Exists(m => m.Type == SessionMessageType.ChatSessionStart), Is.False,
                "The round must not start");
            Assert.That(messages.Exists(m => m.Type == SessionMessageType.ChatSessionError), Is.False,
                "The page replaces the chat instead of resynchronizing the exchange");

            _historyMock.Verify(h => h.TruncateLastExchangeAsync(It.IsAny<bool>(), It.IsAny<string>(), It.IsAny<string>()), Times.Never,
                "The history of another solution is left alone");
            _snapshotsMock.Verify(s => s.DiscardReplacedRequestAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never,
                "The files of another solution are left alone");
            _historyMock.Verify(h => h.EnsureSessionSavedAsync(), Times.Never);
            _chatServiceMock.Verify(s => s.GenerateStreamAsync(
                It.IsAny<GenerateStreamContext>(),
                It.IsAny<List<ToolResultMessage>>(),
                It.IsAny<Func<TextStreamChunk, TokenGenerationStats, Task>>(),
                It.IsAny<Func<StreamCompletionResult, Task>>(),
                It.IsAny<Func<RateLimitWaitInfo, Task>>(),
                It.IsAny<CancellationToken>()), Times.Never);
        }

        [Test]
        public async Task ReplaceLast_EnsuresTheSessionSaved_AfterTheReplacement()
        {
            var calls = new List<string>();

            _historyMock
                .Setup(h => h.TruncateLastExchangeAsync(It.IsAny<bool>(), It.IsAny<string>(), It.IsAny<string>()))
                .Callback(() => calls.Add("replace"))
                .ReturnsAsync(new TruncateLastExchangeResult(TruncateLastExchangeOutcome.Replaced, ReplacedRequestId));
            _historyMock
                .Setup(h => h.EnsureSessionSavedAsync())
                .Callback(() => calls.Add("session"))
                .Returns(Task.CompletedTask);

            var orchestrator = CreateOrchestrator();
            var context = new GenerateStreamContext
            {
                Prompt = "corrected prompt",
                ModelId = "m",
                ReplaceLast = ReplaceLastModes.Exchange,
                ReplaceLastPrompt = "old prompt"
            };

            await orchestrator.RunSessionAsync(
                context,
                _ => Task.CompletedTask,
                CancellationToken.None).ConfigureAwait(false);

            Assert.That(calls, Is.EqualTo(new[] { "replace", "session" }),
                "The replacement already started the session of the open solution, before the first round");
        }

        [Test]
        public async Task NormalPrompt_EnsuresTheSessionSaved_BeforeTheFirstRound()
        {
            var calls = new List<string>();

            _historyMock
                .Setup(h => h.EnsureSessionSavedAsync())
                .Callback(() => calls.Add("session"))
                .Returns(Task.CompletedTask);
            _chatServiceMock
                .Setup(s => s.GenerateStreamAsync(
                    It.IsAny<GenerateStreamContext>(),
                    It.IsAny<List<ToolResultMessage>>(),
                    It.IsAny<Func<TextStreamChunk, TokenGenerationStats, Task>>(),
                    It.IsAny<Func<StreamCompletionResult, Task>>(),
                    It.IsAny<Func<RateLimitWaitInfo, Task>>(),
                    It.IsAny<CancellationToken>()))
                .Callback(() => calls.Add("round"))
                .Returns(Task.CompletedTask);

            var orchestrator = CreateOrchestrator();
            var context = new GenerateStreamContext { Prompt = "hello", ModelId = "m" };

            await orchestrator.RunSessionAsync(
                context,
                _ => Task.CompletedTask,
                CancellationToken.None).ConfigureAwait(false);

            Assert.That(calls, Is.EqualTo(new[] { "session", "round" }),
                "The session of the open solution is started before the prompt is sent");
            _historyMock.Verify(h => h.EnsureSessionSavedAsync(), Times.Once);
        }

        [Test]
        public async Task ReplaceAnswer_DiscardsTheFilesOfTheReplacedAnswer_BeforeTheFirstRound()
        {
            var calls = new List<string>();

            _historyMock
                .Setup(h => h.TruncateLastExchangeAsync(It.IsAny<bool>(), It.IsAny<string>(), It.IsAny<string>()))
                .Callback(() => calls.Add("replace"))
                .ReturnsAsync(new TruncateLastExchangeResult(TruncateLastExchangeOutcome.Replaced, ReplacedRequestId));
            _snapshotsMock
                .Setup(s => s.DiscardReplacedRequestAsync(ReplacedRequestId, It.IsAny<CancellationToken>()))
                .Callback(() => calls.Add("discard"))
                .Returns(Task.CompletedTask);

            var orchestrator = CreateOrchestrator();
            var context = new GenerateStreamContext
            {
                Prompt = string.Empty,
                ModelId = "m",
                ReplaceLast = ReplaceLastModes.Answer,
                ReplaceLastPrompt = "the prompt on screen"
            };

            await orchestrator.RunSessionAsync(
                context,
                msg => { if (msg.Type == SessionMessageType.ChatSessionStart) calls.Add("start"); return Task.CompletedTask; },
                CancellationToken.None).ConfigureAwait(false);

            Assert.That(calls, Is.EqualTo(new[] { "discard", "replace", "start" }),
                "The exchange leaves the history only after its files went back");
        }

        [Test]
        public async Task ReplaceLast_DiscardFails_SendsTheErrorAndSkipsTheRound()
        {
            _historyMock
                .Setup(h => h.TruncateLastExchangeAsync(It.IsAny<bool>(), It.IsAny<string>(), It.IsAny<string>()))
                .ReturnsAsync(new TruncateLastExchangeResult(TruncateLastExchangeOutcome.Replaced, ReplacedRequestId));
            _snapshotsMock
                .Setup(s => s.DiscardReplacedRequestAsync(ReplacedRequestId, It.IsAny<CancellationToken>()))
                .ThrowsAsync(new AggregateException("Failed to rollback 'a.cs'."));

            var messages = new List<SessionMessage>();
            var orchestrator = CreateOrchestrator();
            var context = new GenerateStreamContext
            {
                Prompt = "corrected prompt",
                ModelId = "m",
                ReplaceLast = ReplaceLastModes.Exchange,
                ReplaceLastPrompt = "old prompt"
            };

            await orchestrator.RunSessionAsync(
                context,
                msg => { messages.Add(msg); return Task.CompletedTask; },
                CancellationToken.None).ConfigureAwait(false);

            AssertRefused(messages);

            var error = messages.Find(m => m.Type == SessionMessageType.ChatSessionError);
            Assert.That(error.Payload, Does.Contain("could not be discarded"));
            Assert.That(error.Payload, Does.Contain("Failed to rollback 'a.cs'."));

            _chatServiceMock.Verify(s => s.GenerateStreamAsync(
                It.IsAny<GenerateStreamContext>(),
                It.IsAny<List<ToolResultMessage>>(),
                It.IsAny<Func<TextStreamChunk, TokenGenerationStats, Task>>(),
                It.IsAny<Func<StreamCompletionResult, Task>>(),
                It.IsAny<Func<RateLimitWaitInfo, Task>>(),
                It.IsAny<CancellationToken>()), Times.Never, "No response starts when the files could not be restored");
        }

        [Test]
        public async Task ReplaceLast_DiscardFails_NamesTheFiles_AndLeavesTheHistory()
        {
            _snapshotsMock
                .Setup(s => s.DiscardReplacedRequestAsync(ReplacedRequestId, It.IsAny<CancellationToken>()))
                .ThrowsAsync(new AggregateException("RollbackRequest completed with errors.",
                    new Exception("Failed to rollback 'a.cs': in use."),
                    new Exception("Failed to rollback 'b.cs': in use."),
                    new Exception("Failed to rollback 'c.cs': in use."),
                    new Exception("Failed to rollback 'd.cs': in use.")));

            var messages = new List<SessionMessage>();
            var context = new GenerateStreamContext
            {
                Prompt = string.Empty,
                ModelId = "m",
                ReplaceLast = ReplaceLastModes.Answer,
                ReplaceLastPrompt = "the prompt on screen"
            };

            await CreateOrchestrator().RunSessionAsync(
                context,
                msg => { messages.Add(msg); return Task.CompletedTask; },
                CancellationToken.None).ConfigureAwait(false);

            _historyMock.Verify(h => h.TruncateLastExchangeAsync(It.IsAny<bool>(), It.IsAny<string>(), It.IsAny<string>()), Times.Never,
                "The exchange stays, so replacing it again finds the files that were not restored");

            var error = messages.Find(m => m.Type == SessionMessageType.ChatSessionError);
            Assert.That(error.Payload, Does.Contain("'a.cs'").And.Contain("'b.cs'").And.Contain("'c.cs'"));
            Assert.That(error.Payload, Does.Contain("1 more"));
            Assert.That(error.Payload, Does.Not.Contain("RollbackRequest"));
        }

        [Test]
        public async Task ReplaceLast_StoppedDuringTheDiscard_SaysSo_AndLeavesTheHistory()
        {
            var orchestrator = CreateOrchestrator();
            _snapshotsMock
                .Setup(s => s.DiscardReplacedRequestAsync(ReplacedRequestId, It.IsAny<CancellationToken>()))
                .Returns(() =>
                {
                    orchestrator.StopSession();
                    return Task.FromException(new AggregateException("RollbackRequest completed with errors.",
                        new Exception("Failed to rollback 'b.cs': A task was canceled.")));
                });

            var messages = new List<SessionMessage>();
            var context = new GenerateStreamContext
            {
                Prompt = string.Empty,
                ModelId = "m",
                ReplaceLast = ReplaceLastModes.Answer,
                ReplaceLastPrompt = "the prompt on screen"
            };

            await orchestrator.RunSessionAsync(
                context,
                msg => { messages.Add(msg); return Task.CompletedTask; },
                CancellationToken.None).ConfigureAwait(false);

            AssertRefused(messages);

            var error = messages.Find(m => m.Type == SessionMessageType.ChatSessionError);
            Assert.That(error.Payload, Does.StartWith("Stopped."), "A stop of the user is not a failure of the files");
            Assert.That(error.Payload, Does.Not.Contain("canceled"));
            _historyMock.Verify(h => h.TruncateLastExchangeAsync(It.IsAny<bool>(), It.IsAny<string>(), It.IsAny<string>()), Times.Never);
        }

        [Test]
        public async Task Continue_BelongsToTheRequestOfTheLastPrompt()
        {
            _historyMock.Setup(h => h.GetHistoryCopy()).Returns(new List<ChatMessage>
            {
                new ChatMessage("user", "earlier") { RequestId = "request-1" },
                new ChatMessage("assistant", "answer"),
                new ChatMessage("user", "last") { RequestId = "request-2" },
                new ChatMessage("assistant", "interrupted")
            });

            Assert.That(await RequestIdOfTheRoundAsync(new GenerateStreamContext { Prompt = string.Empty, ModelId = "m" }), Is.EqualTo("request-2"));
        }

        [Test]
        public async Task Continue_ChatOfAnEarlierVersion_GetsANewRequestId()
        {
            _historyMock.Setup(h => h.GetHistoryCopy()).Returns(new List<ChatMessage> { new ChatMessage("user", "last") });

            Assert.That(await RequestIdOfTheRoundAsync(new GenerateStreamContext { Prompt = string.Empty, ModelId = "m" }), Is.Not.Null.And.Not.Empty);
        }

        [TestCase("next prompt", null, null)]
        [TestCase("", "active document", null)]
        [TestCase("", null, "data:image/png;base64,AA==")]
        public async Task NewPrompt_GetsItsOwnRequestId(string prompt, string activeDocument, string image)
        {
            _historyMock.Setup(h => h.GetHistoryCopy()).Returns(new List<ChatMessage> { new ChatMessage("user", "last") { RequestId = "request-1" } });

            string requestId = await RequestIdOfTheRoundAsync(new GenerateStreamContext
            {
                Prompt = prompt,
                ActiveDocumentContent = activeDocument,
                Images = image == null ? null : new[] { image },
                ModelId = "m"
            });

            Assert.That(requestId, Is.Not.Null.And.Not.Empty.And.Not.EqualTo("request-1"));
        }

        [Test]
        public async Task Regenerate_GetsItsOwnRequestId()
        {
            _historyMock.Setup(h => h.GetHistoryCopy()).Returns(new List<ChatMessage> { new ChatMessage("user", "last") { RequestId = ReplacedRequestId } });
            _historyMock
                .Setup(h => h.TruncateLastExchangeAsync(It.IsAny<bool>(), It.IsAny<string>(), It.IsAny<string>()))
                .ReturnsAsync(new TruncateLastExchangeResult(TruncateLastExchangeOutcome.Replaced, ReplacedRequestId));

            string requestId = await RequestIdOfTheRoundAsync(new GenerateStreamContext
            {
                Prompt = string.Empty,
                ModelId = "m",
                ReplaceLast = ReplaceLastModes.Answer,
                ReplaceLastPrompt = "last"
            });

            Assert.That(requestId, Is.Not.Null.And.Not.Empty.And.Not.EqualTo(ReplacedRequestId));
        }

        /// <summary>Runs the request and returns the id its round was sent with.</summary>
        private async Task<string> RequestIdOfTheRoundAsync(GenerateStreamContext context)
        {
            await CreateOrchestrator().RunSessionAsync(context, msg => Task.CompletedTask, CancellationToken.None).ConfigureAwait(false);

            return (_chatServiceMock.Invocations.Single(i => i.Method.Name == nameof(IChatStreamService.GenerateStreamAsync)).Arguments[0] as GenerateStreamContext)?.RequestId;
        }

        [Test]
        public async Task ReplaceLast_WithoutAReplacedRequestId_DiscardsNothing_AndRunsTheRound()
        {
            _historyMock
                .Setup(h => h.TruncateLastExchangeAsync(It.IsAny<bool>(), It.IsAny<string>(), It.IsAny<string>()))
                .ReturnsAsync(new TruncateLastExchangeResult(TruncateLastExchangeOutcome.Replaced));
            _historyMock
                .Setup(h => h.CheckLastExchange(It.IsAny<string>()))
                .Returns(new TruncateLastExchangeResult(TruncateLastExchangeOutcome.Replaced));

            var messages = new List<SessionMessage>();
            var orchestrator = CreateOrchestrator();
            var context = new GenerateStreamContext
            {
                Prompt = string.Empty,
                ModelId = "m",
                ReplaceLast = ReplaceLastModes.Answer,
                ReplaceLastPrompt = "the prompt on screen"
            };

            await orchestrator.RunSessionAsync(
                context,
                msg => { messages.Add(msg); return Task.CompletedTask; },
                CancellationToken.None).ConfigureAwait(false);

            _snapshotsMock.Verify(s => s.DiscardReplacedRequestAsync(null, It.IsAny<CancellationToken>()), Times.Once,
                "A chat of an earlier version names no request; the port decides that nothing is touched");
            Assert.That(messages.Exists(m => m.Type == SessionMessageType.ChatSessionError), Is.False);
        }
    }
}
