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
    [TestFixture]
    public class ChatSessionOrchestratorTests
    {
        private Mock<IChatStreamService> _chatServiceMock;
        private Mock<IToolExecutionManager> _toolManagerMock;
        private Mock<IHistoryCompactor> _compactorMock;
        private Mock<IToolRoundSnapshots> _snapshotsMock;
        private Mock<ISubAgentsParallelPolicy> _parallelPolicyMock;
        private Mock<ISubAgentsParallelRunner> _parallelRunnerMock;

        [SetUp]
        public void SetUp()
        {
            _chatServiceMock = new Mock<IChatStreamService>();
            _toolManagerMock = new Mock<IToolExecutionManager>();
            _compactorMock = new Mock<IHistoryCompactor>();
            _snapshotsMock = new Mock<IToolRoundSnapshots>();
            _parallelPolicyMock = new Mock<ISubAgentsParallelPolicy>();
            _parallelRunnerMock = new Mock<ISubAgentsParallelRunner>();
        }

        private ChatSessionOrchestrator CreateOrchestrator()
        {
            return new OrchestratorTestBuilder
            {
                ChatService = _chatServiceMock,
                ToolManager = _toolManagerMock,
                Compactor = _compactorMock,
                Snapshots = _snapshotsMock,
                ParallelPolicy = _parallelPolicyMock,
                ParallelRunner = _parallelRunnerMock.Object
            }.Build();
        }

        // Arrange-Act-Assert: successful generation path without tools -> sends complete and compaction messages
        [Test]
        public async Task Generate_FullSuccessfulPath_SendsCompleteAndCompaction()
        {
            var messages = new List<SessionMessage>();

            // Setup chat service to call onChunk and onComplete
            // Setup chat service to call onChunk and onComplete
            _chatServiceMock.Setup(s => s.GenerateStreamAsync(
                It.IsAny<GenerateStreamContext>(),
                It.IsAny<List<ToolResultMessage>>(),
                It.IsAny<Func<TextStreamChunk, TokenGenerationStats, Task>>(),
                It.IsAny<Func<StreamCompletionResult, Task>>(),
                It.IsAny<Func<RateLimitWaitInfo, Task>>(),
                It.IsAny<CancellationToken>()))
            .Returns<GenerateStreamContext, List<ToolResultMessage>, Func<TextStreamChunk, TokenGenerationStats, Task>, Func<StreamCompletionResult, Task>, Func<RateLimitWaitInfo, Task>, CancellationToken>(async (gctx, toolResults, onChunk, onComplete, onRateLimitWait, ct) =>
            {
                // complete without sending chunks
                if (onComplete != null)
                {
                    var result = new StreamCompletionResult { StopReason = StreamStopReason.Completed, ErrorMessage = null, FinishReason = "stop" };
                    await onComplete(result).ConfigureAwait(false);
                }
            });

            _compactorMock.Setup(c => c.PrepareAfterAnswerAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(OrchestratorTestBuilder.CreateAfterAnswerPlan());
            _compactorMock.Setup(c => c.CompactAfterAnswerAsync(It.IsAny<AfterAnswerCompaction>(), It.IsAny<CancellationToken>())).ReturnsAsync((SummaryResult)null);

            var orchestrator = CreateOrchestrator();

            async Task OnMessage(SessionMessage msg)
            {
                messages.Add(msg);
                await Task.CompletedTask;
            }

            var context = new GenerateStreamContext { Prompt = "prompt", ModelId = "m" };

            await orchestrator.RunSessionAsync(context, OnMessage, CancellationToken.None).ConfigureAwait(false);

            // Verify message types sequence contains start, stream end, complete and compaction messages
            Assert.That(messages.Any(m => m.Type == SessionMessageType.ChatSessionStart), Is.True);
            Assert.That(messages.Any(m => m.Type == SessionMessageType.StreamEnd), Is.True);
            Assert.That(messages.Any(m => m.Type == SessionMessageType.ChatSessionIterating
                && ((SessionIteratingMessage)m).IsFinalRound), Is.True,
                "No-tools path should send ChatSessionIterating with IsFinalRound=true");
            Assert.That(messages.Any(m => m.Type == SessionMessageType.ChatSessionComplete), Is.True);
            Assert.That(messages.Any(m => m.Type == SessionMessageType.CompactionStart), Is.True);
            Assert.That(messages.Any(m => m.Type == SessionMessageType.CompactionEnd), Is.True);
        }

        // Arrange-Act-Assert: StopSession should trigger cancellation and send ChatSessionCancelled once
        [Test]
        public async Task StopSession_TriggersCancellation_SendsCancelled()
        {
            var messages = new List<SessionMessage>();
            var tcs = new TaskCompletionSource<bool>();

            _chatServiceMock.Setup(s => s.GenerateStreamAsync(
                It.IsAny<GenerateStreamContext>(),
                It.IsAny<List<ToolResultMessage>>(),
                It.IsAny<Func<TextStreamChunk, TokenGenerationStats, Task>>(),
                It.IsAny<Func<StreamCompletionResult, Task>>(),
                It.IsAny<Func<RateLimitWaitInfo, Task>>(),
                It.IsAny<CancellationToken>()))
            .Returns<GenerateStreamContext, List<ToolResultMessage>, Func<TextStreamChunk, TokenGenerationStats, Task>, Func<StreamCompletionResult, Task>, Func<RateLimitWaitInfo, Task>, CancellationToken>(async (gctx, toolResults, onChunk, onComplete, onRateLimitWait, ct) =>
            {
                // Wait until cancellation is requested
                try
                {
                    await Task.Delay(Timeout.Infinite, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    // signal test that cancellation happened and rethrow so orchestrator observes cancellation
                    tcs.SetCanceled();
                    throw;
                }
            });

            var orchestrator = CreateOrchestrator();

            async Task OnMessage(SessionMessage msg)
            {
                messages.Add(msg);
                await Task.CompletedTask;
            }

            var context = new GenerateStreamContext { Prompt = "prompt", ModelId = "m" };

            var runTask = orchestrator.RunSessionAsync(context, OnMessage, CancellationToken.None);

            // Give the orchestrator some time to start
            await Task.Delay(50).ConfigureAwait(false);

            // Call StopSession which should cancel
            orchestrator.StopSession();

            // Wait for orchestrator to finish
            await runTask.ConfigureAwait(false);

            // We expect ChatSessionCancelled to be sent once
            Assert.That(messages.Count(m => m.Type == SessionMessageType.ChatSessionCancelled), Is.EqualTo(1));
        }

        // Error during generation should send ChatSessionError once
        [Test]
        public async Task GenerationError_SendsChatSessionError()
        {
            var messages = new List<SessionMessage>();

            _chatServiceMock.Setup(s => s.GenerateStreamAsync(
                It.IsAny<GenerateStreamContext>(),
                It.IsAny<List<ToolResultMessage>>(),
                It.IsAny<Func<TextStreamChunk, TokenGenerationStats, Task>>(),
                It.IsAny<Func<StreamCompletionResult, Task>>(),
                It.IsAny<Func<RateLimitWaitInfo, Task>>(),
                It.IsAny<CancellationToken>()))
            .Returns<GenerateStreamContext, List<ToolResultMessage>, Func<TextStreamChunk, TokenGenerationStats, Task>, Func<StreamCompletionResult, Task>, Func<RateLimitWaitInfo, Task>, CancellationToken>(async (gctx, toolResults, onChunk, onComplete, onRateLimitWait, ct) =>
            {
                if (onComplete != null)
                {
                    var result = new StreamCompletionResult { StopReason = StreamStopReason.Completed, ErrorMessage = "LLM error" };
                    await onComplete(result).ConfigureAwait(false);
                }
            });

            var orchestrator = CreateOrchestrator();

            async Task OnMessage(SessionMessage msg)
            {
                messages.Add(msg);
                await Task.CompletedTask;
            }

            var context = new GenerateStreamContext { Prompt = "prompt", ModelId = "m" };

            await orchestrator.RunSessionAsync(context, OnMessage, CancellationToken.None).ConfigureAwait(false);

            Assert.That(messages.Count(m => m.Type == SessionMessageType.ChatSessionError), Is.EqualTo(1));
            var errorMsg = messages.First(m => m.Type == SessionMessageType.ChatSessionError).Payload as string;
            Assert.That(errorMsg.Contains("LLM error"), Is.True);
        }

        // Token usage metadata (including cached tokens) should propagate into ChatSessionComplete
        [Test]
        public async Task CompleteMessage_PropagatesTokenUsage_WithCachedTokens()
        {
            var messages = new List<SessionMessage>();

            _chatServiceMock.Setup(s => s.GenerateStreamAsync(
                It.IsAny<GenerateStreamContext>(),
                It.IsAny<List<ToolResultMessage>>(),
                It.IsAny<Func<TextStreamChunk, TokenGenerationStats, Task>>(),
                It.IsAny<Func<StreamCompletionResult, Task>>(),
                It.IsAny<Func<RateLimitWaitInfo, Task>>(),
                It.IsAny<CancellationToken>()))
            .Returns<GenerateStreamContext, List<ToolResultMessage>, Func<TextStreamChunk, TokenGenerationStats, Task>, Func<StreamCompletionResult, Task>, Func<RateLimitWaitInfo, Task>, CancellationToken>(async (gctx, toolResults, onChunk, onComplete, onRateLimitWait, ct) =>
            {
                if (onComplete != null)
                {
                    var result = new StreamCompletionResult
                    {
                        StopReason = StreamStopReason.Completed,
                        ErrorMessage = null,
                        FinishReason = "stop",
                        TokensPerSecond = 42.0,
                        TokenUsage = new TokenUsageMetadata
                        {
                            TotalTokens = 800,
                            PromptTokens = 500,
                            CompletionTokens = 300,
                            ReasoningTokens = 8,
                            CachedTokens = 100
                        }
                    };
                    await onComplete(result).ConfigureAwait(false);
                }
            });

            _compactorMock.Setup(c => c.PrepareAfterAnswerAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(OrchestratorTestBuilder.CreateAfterAnswerPlan());
            _compactorMock.Setup(c => c.CompactAfterAnswerAsync(It.IsAny<AfterAnswerCompaction>(), It.IsAny<CancellationToken>())).ReturnsAsync((SummaryResult)null);

            var orchestrator = CreateOrchestrator();

            async Task OnMessage(SessionMessage msg)
            {
                messages.Add(msg);
                await Task.CompletedTask;
            }

            var context = new GenerateStreamContext { Prompt = "prompt", ModelId = "m" };

            await orchestrator.RunSessionAsync(context, OnMessage, CancellationToken.None).ConfigureAwait(false);

            var completeMsg = messages.OfType<SessionCompleteMessage>().Single();
            Assert.That(completeMsg.TotalTokens, Is.EqualTo(800));
            Assert.That(completeMsg.PromptTokens, Is.EqualTo(500));
            Assert.That(completeMsg.CompletionTokens, Is.EqualTo(300));
            Assert.That(completeMsg.ReasoningTokens, Is.EqualTo(8));
            Assert.That(completeMsg.CachedTokens, Is.EqualTo(100));
            Assert.That(completeMsg.TokensPerSecond, Is.EqualTo(42.0));
        }

        // A single round reports the same numbers in the per-round and the request-cumulative fields.
        [Test]
        public async Task CompleteMessage_RequestTokensEqualLastRound_WhenSingleRound()
        {
            var messages = new List<SessionMessage>();

            _chatServiceMock.Setup(s => s.GenerateStreamAsync(
                It.IsAny<GenerateStreamContext>(),
                It.IsAny<List<ToolResultMessage>>(),
                It.IsAny<Func<TextStreamChunk, TokenGenerationStats, Task>>(),
                It.IsAny<Func<StreamCompletionResult, Task>>(),
                It.IsAny<Func<RateLimitWaitInfo, Task>>(),
                It.IsAny<CancellationToken>()))
            .Returns<GenerateStreamContext, List<ToolResultMessage>, Func<TextStreamChunk, TokenGenerationStats, Task>, Func<StreamCompletionResult, Task>, Func<RateLimitWaitInfo, Task>, CancellationToken>(async (gctx, toolResults, onChunk, onComplete, onRateLimitWait, ct) =>
            {
                if (onComplete != null)
                {
                    var result = new StreamCompletionResult
                    {
                        FinishReason = "stop",
                        TokenUsage = new TokenUsageMetadata
                        {
                            TotalTokens = 800,
                            PromptTokens = 500,
                            CompletionTokens = 300
                        }
                    };
                    await onComplete(result).ConfigureAwait(false);
                }
            });

            var orchestrator = CreateOrchestrator();

            async Task OnMessage(SessionMessage msg)
            {
                messages.Add(msg);
                await Task.CompletedTask;
            }

            var context = new GenerateStreamContext { Prompt = "prompt", ModelId = "m" };

            await orchestrator.RunSessionAsync(context, OnMessage, CancellationToken.None).ConfigureAwait(false);

            var completeMsg = messages.OfType<SessionCompleteMessage>().Single();
            Assert.That(completeMsg.PromptTokens, Is.EqualTo(500));
            Assert.That(completeMsg.CompletionTokens, Is.EqualTo(300));
            Assert.That(completeMsg.RequestPromptTokens, Is.EqualTo(500));
            Assert.That(completeMsg.RequestCompletionTokens, Is.EqualTo(300));
        }

        // A tool loop makes several LLM calls: the per-round fields describe the last round only,
        // while the request-cumulative fields must sum every round (the session-traffic metric).
        [Test]
        public async Task CompleteMessage_SumsRequestTokensAcrossToolRounds()
        {
            var messages = new List<SessionMessage>();
            var call = 0;

            _chatServiceMock.Setup(s => s.GenerateStreamAsync(
                It.IsAny<GenerateStreamContext>(),
                It.IsAny<List<ToolResultMessage>>(),
                It.IsAny<Func<TextStreamChunk, TokenGenerationStats, Task>>(),
                It.IsAny<Func<StreamCompletionResult, Task>>(),
                It.IsAny<Func<RateLimitWaitInfo, Task>>(),
                It.IsAny<CancellationToken>()))
            .Returns<GenerateStreamContext, List<ToolResultMessage>, Func<TextStreamChunk, TokenGenerationStats, Task>, Func<StreamCompletionResult, Task>, Func<RateLimitWaitInfo, Task>, CancellationToken>(async (gctx, toolResults, onChunk, onComplete, onRateLimitWait, ct) =>
            {
                call++;

                StreamCompletionResult result;
                if (call == 1)
                {
                    // Round 1: the model asks for a tool, so a second generation round follows.
                    result = new StreamCompletionResult
                    {
                        FinishReason = "tool_calls",
                        TokenUsage = new TokenUsageMetadata
                        {
                            TotalTokens = 3100,
                            PromptTokens = 3000,
                            CompletionTokens = 100
                        },
                        ToolCalls = new List<ToolCallRecord>
                        {
                            new ToolCallRecord { Index = 0, CallId = "call_1", FunctionName = "search", ArgumentsJson = "{}" }
                        }
                    };
                }
                else
                {
                    // Round 2: final answer, no tool calls.
                    result = new StreamCompletionResult
                    {
                        FinishReason = "stop",
                        TokenUsage = new TokenUsageMetadata
                        {
                            TotalTokens = 4400,
                            PromptTokens = 4200,
                            CompletionTokens = 200
                        }
                    };
                }

                if (onComplete != null)
                {
                    await onComplete(result).ConfigureAwait(false);
                }
            });

            _toolManagerMock
                .Setup(m => m.ExecuteToolAsync(
                    It.IsAny<ToolCallRecord>(),
                    It.IsAny<CancellationToken>(),
                    It.IsAny<IProgress<ToolActivityEvent>>(),
                    It.IsAny<ToolExecutionBudget>(),
                    It.IsAny<LMLocal.Application.Usage.UsageCallContext>()))
                .ReturnsAsync(new ToolExecutionResult
                {
                    ToolId = "call_1",
                    ToolName = "search",
                    Result = "found",
                    CompletionMessage = "done"
                });

            var orchestrator = CreateOrchestrator();

            async Task OnMessage(SessionMessage msg)
            {
                messages.Add(msg);
                await Task.CompletedTask;
            }

            var context = new GenerateStreamContext { Prompt = "prompt", ModelId = "m" };

            await orchestrator.RunSessionAsync(context, OnMessage, CancellationToken.None).ConfigureAwait(false);

            Assert.That(call, Is.EqualTo(2), "The tool call must trigger a second generation round");

            var completeMsg = messages.OfType<SessionCompleteMessage>().Single();

            // Per-round fields keep describing the LAST round (context snapshot semantics).
            Assert.That(completeMsg.PromptTokens, Is.EqualTo(4200));
            Assert.That(completeMsg.CompletionTokens, Is.EqualTo(200));
            Assert.That(completeMsg.TotalTokens, Is.EqualTo(4400));

            // Cumulative fields sum every round: 3000 + 4200 and 100 + 200.
            Assert.That(completeMsg.RequestPromptTokens, Is.EqualTo(7200));
            Assert.That(completeMsg.RequestCompletionTokens, Is.EqualTo(300));
        }

        // Cached prompt tokens are a subset of the prompt, and like the prompt they must be summed
        // over every round of the request: the per-round field describes the last round only.
        [Test]
        public async Task CompleteMessage_SumsCachedTokensAcrossToolRounds()
        {
            var messages = new List<SessionMessage>();
            var call = 0;

            _chatServiceMock.Setup(s => s.GenerateStreamAsync(
                It.IsAny<GenerateStreamContext>(),
                It.IsAny<List<ToolResultMessage>>(),
                It.IsAny<Func<TextStreamChunk, TokenGenerationStats, Task>>(),
                It.IsAny<Func<StreamCompletionResult, Task>>(),
                It.IsAny<Func<RateLimitWaitInfo, Task>>(),
                It.IsAny<CancellationToken>()))
            .Returns<GenerateStreamContext, List<ToolResultMessage>, Func<TextStreamChunk, TokenGenerationStats, Task>, Func<StreamCompletionResult, Task>, Func<RateLimitWaitInfo, Task>, CancellationToken>(async (gctx, toolResults, onChunk, onComplete, onRateLimitWait, ct) =>
            {
                call++;

                StreamCompletionResult result;
                if (call == 1)
                {
                    // Round 1: the model asks for a tool, so a second generation round follows.
                    result = new StreamCompletionResult
                    {
                        FinishReason = "tool_calls",
                        TokenUsage = new TokenUsageMetadata
                        {
                            TotalTokens = 3100,
                            PromptTokens = 3000,
                            CompletionTokens = 100,
                            CachedTokens = 2400
                        },
                        ToolCalls = new List<ToolCallRecord>
                        {
                            new ToolCallRecord { Index = 0, CallId = "call_1", FunctionName = "search", ArgumentsJson = "{}" }
                        }
                    };
                }
                else
                {
                    // Round 2: final answer, no tool calls.
                    result = new StreamCompletionResult
                    {
                        FinishReason = "stop",
                        TokenUsage = new TokenUsageMetadata
                        {
                            TotalTokens = 4400,
                            PromptTokens = 4200,
                            CompletionTokens = 200,
                            CachedTokens = 1200
                        }
                    };
                }

                if (onComplete != null)
                {
                    await onComplete(result).ConfigureAwait(false);
                }
            });

            _toolManagerMock
                .Setup(m => m.ExecuteToolAsync(
                    It.IsAny<ToolCallRecord>(),
                    It.IsAny<CancellationToken>(),
                    It.IsAny<IProgress<ToolActivityEvent>>(),
                    It.IsAny<ToolExecutionBudget>(),
                    It.IsAny<LMLocal.Application.Usage.UsageCallContext>()))
                .ReturnsAsync(new ToolExecutionResult
                {
                    ToolId = "call_1",
                    ToolName = "search",
                    Result = "found",
                    CompletionMessage = "done"
                });

            var orchestrator = CreateOrchestrator();

            async Task OnMessage(SessionMessage msg)
            {
                messages.Add(msg);
                await Task.CompletedTask;
            }

            var context = new GenerateStreamContext { Prompt = "prompt", ModelId = "m" };

            await orchestrator.RunSessionAsync(context, OnMessage, CancellationToken.None).ConfigureAwait(false);

            Assert.That(call, Is.EqualTo(2), "The tool call must trigger a second generation round");

            var completeMsg = messages.OfType<SessionCompleteMessage>().Single();

            // Per-round field keeps describing the LAST round (context snapshot semantics).
            Assert.That(completeMsg.CachedTokens, Is.EqualTo(1200));

            // Cumulative field sums every round: 2400 + 1200. It is NOT the last-round value.
            Assert.That(completeMsg.RequestCachedTokens, Is.EqualTo(3600));

            // Cached tokens never inflate the prompt: in stays 3000 + 4200.
            Assert.That(completeMsg.RequestPromptTokens, Is.EqualTo(7200));
        }

        // The orchestrator owns the delivery channel for rate-limit notifications: the UI has to receive both phases,
        // otherwise the banner it shows would never be cleared.
        [Test]
        public async Task RateLimitWait_IsForwardedToTheMessageSink()
        {
            var messages = new List<SessionMessage>();
            var gate = new object();

            _chatServiceMock.Setup(s => s.GenerateStreamAsync(
                It.IsAny<GenerateStreamContext>(),
                It.IsAny<List<ToolResultMessage>>(),
                It.IsAny<Func<TextStreamChunk, TokenGenerationStats, Task>>(),
                It.IsAny<Func<StreamCompletionResult, Task>>(),
                It.IsAny<Func<RateLimitWaitInfo, Task>>(),
                It.IsAny<CancellationToken>()))
            .Returns<GenerateStreamContext, List<ToolResultMessage>, Func<TextStreamChunk, TokenGenerationStats, Task>, Func<StreamCompletionResult, Task>, Func<RateLimitWaitInfo, Task>, CancellationToken>(async (gctx, toolResults, onChunk, onComplete, onRateLimitWait, ct) =>
            {
                var begin = new RateLimitWaitInfo("wait-1", 2, 2, TimeSpan.FromSeconds(1), RetryAfterSource.Header, RateLimitWaitPhase.Begin);
                var end = new RateLimitWaitInfo("wait-1", 2, 2, TimeSpan.FromSeconds(1), RetryAfterSource.Header, RateLimitWaitPhase.End);

                await onRateLimitWait(begin).ConfigureAwait(false);
                await onRateLimitWait(end).ConfigureAwait(false);

                if (onComplete != null)
                {
                    await onComplete(new StreamCompletionResult { StopReason = StreamStopReason.Completed, FinishReason = "stop" }).ConfigureAwait(false);
                }
            });

            var orchestrator = CreateOrchestrator();

            // The notifier posts from its own consumer, so the list is guarded.
            Task OnMessage(SessionMessage msg)
            {
                lock (gate)
                {
                    messages.Add(msg);
                }

                return Task.CompletedTask;
            }

            await orchestrator.RunSessionAsync(
                new GenerateStreamContext { Prompt = "prompt", ModelId = "m" }, OnMessage, CancellationToken.None).ConfigureAwait(false);

            List<SessionRateLimitWaitMessage> waits;
            lock (gate)
            {
                waits = messages.OfType<SessionRateLimitWaitMessage>().ToList();
            }

            Assert.That(waits, Has.Count.EqualTo(2), "both phases must reach the UI");
            Assert.That(waits[0].Phase, Is.EqualTo("Begin"));
            Assert.That(waits[1].Phase, Is.EqualTo("End"));
            Assert.That(waits[0].WaitId, Is.EqualTo(waits[1].WaitId));
            Assert.That(waits[0].Attempt, Is.EqualTo(2));
            Assert.That(waits[0].MaxAttempts, Is.EqualTo(2));
            Assert.That(waits[0].Source, Is.EqualTo("header"));
        }

        private void SetupSingleSuccessfulRound()
        {
            _chatServiceMock.Setup(s => s.GenerateStreamAsync(
                It.IsAny<GenerateStreamContext>(),
                It.IsAny<List<ToolResultMessage>>(),
                It.IsAny<Func<TextStreamChunk, TokenGenerationStats, Task>>(),
                It.IsAny<Func<StreamCompletionResult, Task>>(),
                It.IsAny<Func<RateLimitWaitInfo, Task>>(),
                It.IsAny<CancellationToken>()))
            .Returns<GenerateStreamContext, List<ToolResultMessage>, Func<TextStreamChunk, TokenGenerationStats, Task>, Func<StreamCompletionResult, Task>, Func<RateLimitWaitInfo, Task>, CancellationToken>(async (gctx, toolResults, onChunk, onComplete, onRateLimitWait, ct) =>
            {
                if (onComplete != null)
                {
                    await onComplete(new StreamCompletionResult
                    {
                        StopReason = StreamStopReason.Completed,
                        FinishReason = "stop",
                        ToolCalls = Array.Empty<ToolCallRecord>()
                    }).ConfigureAwait(false);
                }
            });
        }

        [Test]
        public async Task CompactingHistory_PrepareReturnsNull_SendsNoCompactionStatus()
        {
            var messages = new List<SessionMessage>();
            SetupSingleSuccessfulRound();
            _compactorMock
                .Setup(c => c.PrepareAfterAnswerAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((AfterAnswerCompaction)null);

            await CreateOrchestrator().RunSessionAsync(
                new GenerateStreamContext { Prompt = "prompt", ModelId = "m" },
                msg => { messages.Add(msg); return Task.CompletedTask; },
                CancellationToken.None).ConfigureAwait(false);

            Assert.That(messages.Any(m => m.Type == SessionMessageType.CompactionStart), Is.False,
                "the status must not appear when the model is not asked");
            Assert.That(messages.Any(m => m.Type == SessionMessageType.CompactionEnd), Is.False);
            _compactorMock.Verify(
                c => c.CompactAfterAnswerAsync(It.IsAny<AfterAnswerCompaction>(), It.IsAny<CancellationToken>()),
                Times.Never);
        }

        [TestCase(true)]
        [TestCase(false)]
        public async Task Completing_DecidesOnTheSummaryBeforeTheInputOpens(bool summaryPlanned)
        {
            var messages = new List<SessionMessage>();
            bool completeSentBeforeDecision = false;
            SetupSingleSuccessfulRound();
            _compactorMock
                .Setup(c => c.PrepareAfterAnswerAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .Callback(() => completeSentBeforeDecision = messages.Any(m => m.Type == SessionMessageType.ChatSessionComplete))
                .ReturnsAsync(summaryPlanned ? OrchestratorTestBuilder.CreateAfterAnswerPlan() : null);

            await CreateOrchestrator().RunSessionAsync(
                new GenerateStreamContext { Prompt = "prompt", ModelId = "m" },
                msg => { messages.Add(msg); return Task.CompletedTask; },
                CancellationToken.None).ConfigureAwait(false);

            Assert.That(completeSentBeforeDecision, Is.False, "the message opens the input, and a prompt sent before the summary is rejected");
            Assert.That(messages.OfType<SessionCompleteMessage>().Single().SummaryFollows, Is.EqualTo(summaryPlanned));
        }

        [Test]
        public async Task Completing_PreparationFails_AnswerStillCompletes()
        {
            var messages = new List<SessionMessage>();
            SetupSingleSuccessfulRound();
            _compactorMock
                .Setup(c => c.PrepareAfterAnswerAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new InvalidOperationException("boom"));

            await CreateOrchestrator().RunSessionAsync(
                new GenerateStreamContext { Prompt = "prompt", ModelId = "m" },
                msg => { messages.Add(msg); return Task.CompletedTask; },
                CancellationToken.None).ConfigureAwait(false);

            Assert.That(messages.OfType<SessionCompleteMessage>().Single().SummaryFollows, Is.False);
            Assert.That(messages.Any(m => m.Type == SessionMessageType.ChatSessionError), Is.False);
        }

        [Test]
        public async Task Completing_StopDuringPreparation_KeepsTheFinishedAnswerAndSkipsTheSummary()
        {
            var messages = new List<SessionMessage>();
            SetupSingleSuccessfulRound();
            var orchestrator = CreateOrchestrator();
            _compactorMock
                .Setup(c => c.PrepareAfterAnswerAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .Callback(() => orchestrator.StopSession())
                .ReturnsAsync(OrchestratorTestBuilder.CreateAfterAnswerPlan());

            await orchestrator.RunSessionAsync(
                new GenerateStreamContext { Prompt = "prompt", ModelId = "m" },
                msg => { messages.Add(msg); return Task.CompletedTask; },
                CancellationToken.None).ConfigureAwait(false);

            Assert.That(messages.OfType<SessionCompleteMessage>().Single().SummaryFollows, Is.False);
            Assert.That(messages.Any(m => m.Type == SessionMessageType.ChatSessionCancelled), Is.False, "the answer is complete, there is nothing to continue");
            _compactorMock.Verify(
                c => c.CompactAfterAnswerAsync(It.IsAny<AfterAnswerCompaction>(), It.IsAny<CancellationToken>()),
                Times.Never);
        }

        [TestCase(false)]
        [TestCase(true)]
        public async Task Stop_OnceTheAnswerIsComplete_DoesNotCancelIt(bool completionSent)
        {
            var stopAt = completionSent ? SessionMessageType.ChatSessionComplete : SessionMessageType.StreamEnd;
            var messages = new List<SessionMessage>();
            SetupSingleSuccessfulRound();
            var orchestrator = CreateOrchestrator();
            _compactorMock
                .Setup(c => c.PrepareAfterAnswerAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(OrchestratorTestBuilder.CreateAfterAnswerPlan());

            await orchestrator.RunSessionAsync(
                new GenerateStreamContext { Prompt = "prompt", ModelId = "m" },
                msg =>
                {
                    messages.Add(msg);
                    if (msg.Type == stopAt) orchestrator.StopSession();
                    return Task.CompletedTask;
                },
                CancellationToken.None).ConfigureAwait(false);

            var complete = messages.OfType<SessionCompleteMessage>().Single();
            Assert.That(messages.Any(m => m.Type == SessionMessageType.ChatSessionCancelled), Is.False);
            Assert.That(messages.Any(m => m.Type == SessionMessageType.CompactionEnd), Is.EqualTo(complete.SummaryFollows),
                "an announced summary must be closed, otherwise the page stays busy");
        }

        [Test]
        public async Task CompactingHistory_Plan_RunsSummaryBetweenStartAndEnd()
        {
            var messages = new List<SessionMessage>();
            SetupSingleSuccessfulRound();
            _compactorMock
                .Setup(c => c.PrepareAfterAnswerAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(OrchestratorTestBuilder.CreateAfterAnswerPlan());
            _compactorMock
                .Setup(c => c.CompactAfterAnswerAsync(It.IsAny<AfterAnswerCompaction>(), It.IsAny<CancellationToken>()))
                .Callback(() => messages.Add(new SessionMessage { Type = SessionMessageType.StreamEnd }))
                .ReturnsAsync((SummaryResult)null);

            await CreateOrchestrator().RunSessionAsync(
                new GenerateStreamContext { Prompt = "prompt", ModelId = "m" },
                msg => { messages.Add(msg); return Task.CompletedTask; },
                CancellationToken.None).ConfigureAwait(false);

            int start = messages.FindIndex(m => m.Type == SessionMessageType.CompactionStart);
            int end = messages.FindIndex(m => m.Type == SessionMessageType.CompactionEnd);

            Assert.That(start, Is.GreaterThanOrEqualTo(0));
            Assert.That(end, Is.GreaterThan(start));
            _compactorMock.Verify(
                c => c.CompactAfterAnswerAsync(It.IsAny<AfterAnswerCompaction>(), It.IsAny<CancellationToken>()),
                Times.Once);
        }

        [Test]
        public async Task CompactingHistory_AppliedSummary_IsReportedInCompactionEnd()
        {
            var messages = new List<SessionMessage>();
            SetupSingleSuccessfulRound();
            _compactorMock
                .Setup(c => c.PrepareAfterAnswerAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(OrchestratorTestBuilder.CreateAfterAnswerPlan());
            _compactorMock
                .Setup(c => c.CompactAfterAnswerAsync(It.IsAny<AfterAnswerCompaction>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new SummaryResult(
                    "summary",
                    new TokenUsageMetadata { PromptTokens = 600, CompletionTokens = 100, TotalTokens = 700, ReasoningTokens = 50, CachedTokens = 200 },
                    1900));

            await CreateOrchestrator().RunSessionAsync(
                new GenerateStreamContext { Prompt = "prompt", ModelId = "m" },
                msg => { messages.Add(msg); return Task.CompletedTask; },
                CancellationToken.None).ConfigureAwait(false);

            var end = messages.OfType<SessionCompactionEndMessage>().Single();
            Assert.That(end.Continues, Is.False);
            Assert.That(end.TotalTokens, Is.EqualTo(700));
            Assert.That(end.ReasoningTokens, Is.EqualTo(50));
            Assert.That(end.CachedTokens, Is.EqualTo(200));
            Assert.That(end.DurationMs, Is.EqualTo(1900));
        }

        [Test]
        public async Task CompactingHistory_NoAppliedSummary_CompactionEndCarriesNoStatistics()
        {
            var messages = new List<SessionMessage>();
            SetupSingleSuccessfulRound();
            _compactorMock
                .Setup(c => c.PrepareAfterAnswerAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(OrchestratorTestBuilder.CreateAfterAnswerPlan());
            _compactorMock
                .Setup(c => c.CompactAfterAnswerAsync(It.IsAny<AfterAnswerCompaction>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((SummaryResult)null);

            await CreateOrchestrator().RunSessionAsync(
                new GenerateStreamContext { Prompt = "prompt", ModelId = "m" },
                msg => { messages.Add(msg); return Task.CompletedTask; },
                CancellationToken.None).ConfigureAwait(false);

            var end = messages.OfType<SessionCompactionEndMessage>().Single();
            Assert.That(end.TotalTokens, Is.Null);
            Assert.That(end.ReasoningTokens, Is.Null);
            Assert.That(end.CachedTokens, Is.Null);
            Assert.That(end.DurationMs, Is.EqualTo(0));
        }
    }
}

