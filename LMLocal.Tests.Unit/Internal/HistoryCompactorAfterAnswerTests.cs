using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Application.Chat;
using LMLocal.Core.Common;
using LMLocal.Core.Exceptions;
using LMLocal.Core.Models;
using LMLocal.Core.Models.Usage;
using LMLocal.Infrastructure.LlmApi;
using LMLocal.Infrastructure.ModelsConfig;
using Moq;
using NUnit.Framework;

namespace LMLocal.Tests.Unit
{
    /// <summary>
    /// Covers the compaction that follows an answer: light pruning without a model, then one bounded summary per session and model.
    /// </summary>
    [TestFixture]
    public class HistoryCompactorAfterAnswerTests
    {
        private static List<ChatMessage> UserMessages(int count, int chars)
        {
            var list = new List<ChatMessage>(count);
            for (int i = 0; i < count; i++)
                list.Add(new ChatMessage("user", "message " + i + " " + new string('a', chars)));
            return list;
        }

        private static ChatMessage ToolCall(string id, string filePath)
        {
            return new ChatMessage("assistant", null)
            {
                ToolCalls = new List<ChatToolCall>
                {
                    new ChatToolCall
                    {
                        Id = id,
                        Name = "read_file_lines",
                        Arguments = "{\"file_path\":\"" + filePath + "\"}"
                    }
                }
            };
        }

        private static string LargeBody(int lines)
        {
            return string.Join("\n", Enumerable.Range(0, lines).Select(i => new string('x', 100)));
        }

        private static int EstimateText(string text)
        {
            var estimator = new StreamedTokenEstimator();
            estimator.Add(text);
            return estimator.EstimatedTokens;
        }

        private static int EstimateTokens(IReadOnlyList<ChatMessage> messages)
        {
            return EnvelopeEstimator.Estimate(messages, null);
        }

        private sealed class Fixture
        {
            public Fixture(int window = 4096, bool enabled = true)
            {
                Snapshot = new List<ChatMessage>();
                SessionId = Guid.Parse("eeeeeeee-eeee-eeee-eeee-eeeeeeeeeeee");

                Settings = new Mock<ISettingsManager>();
                Settings.Setup(s => s.Current).Returns(new AppSettings
                {
                    EnableHistoryCompaction = enabled,
                    Provider = "lmstudio",
                    ProviderId = null
                });

                History = new Mock<IChatHistoryManager>();
                History.Setup(h => h.GetHistoryCopy()).Returns(() => Snapshot);
                History.SetupGet(h => h.CurrentSessionId).Returns(() => SessionId);
                History.Setup(h => h.ReplaceHistoryInMemory(It.IsAny<IReadOnlyList<ChatMessage>>(), It.IsAny<int>()))
                    .Returns<IReadOnlyList<ChatMessage>, int>((messages, expectedSize) =>
                    {
                        if (!ReplaceResult || Snapshot.Count != expectedSize)
                            return false;

                        var copy = messages.ToList();
                        Replacements.Add(copy);
                        Snapshot = copy;
                        return true;
                    });

                History.Setup(h => h.ReplaceHistoryAndPersistAsync(It.IsAny<string>(), It.IsAny<IEnumerable<ChatMessage>>(), It.IsAny<int>(), It.IsAny<string>()))
                    .Returns<string, IEnumerable<ChatMessage>, int, string>((summary, recent, expectedSize, summaryModelId) =>
                    {
                        if (!ReplaceResult || Snapshot.Count != expectedSize)
                            return Task.FromResult(false);

                        var copy = new List<ChatMessage>
                        {
                            new ChatMessage("user", ChatMessagePlaceholders.SummaryRequest),
                            new ChatMessage("assistant", summary)
                        };
                        copy.AddRange(recent);
                        Replacements.Add(copy);
                        Snapshot = copy;
                        SessionId = Guid.NewGuid();
                        return Task.FromResult(true);
                    });

                Responder = (ctx, model, ct) => Task.FromResult(new ChatCompletionResult { Text = "summary", FinishReason = "stop" });

                Client = new Mock<IOpenApiAdapter>();
                Client.Setup(c => c.SendChatAsync(It.IsAny<MessageContext>(), It.IsAny<ModelContext>(), It.IsAny<CancellationToken>()))
                    .Returns<MessageContext, ModelContext, CancellationToken>((ctx, model, ct) =>
                    {
                        CapturedMessages = ctx;
                        CapturedModel = model;
                        return Responder(ctx, model, ct);
                    });

                Models = new Mock<IModelsConfigManager>();
                Models.Setup(m => m.GetAsync(It.IsAny<CancellationToken>()))
                    .ReturnsAsync(new ModelsConfigFile { Models = new List<ModelDefinition>() });

                ActiveModel = new Mock<IActiveModelContext>();
                ActiveModel.SetupGet(a => a.MaxContextLength).Returns(window);

                Usage = new List<UsageRecord>();
                Recorder = new Mock<IUsageRecorder>();
                Recorder.Setup(r => r.AppendAsync(It.IsAny<UsageRecord>(), It.IsAny<CancellationToken>()))
                    .Callback<UsageRecord, CancellationToken>((record, ct) => Usage.Add(record))
                    .Returns(Task.CompletedTask);

                Compactor = new HistoryCompactor(
                    History.Object, Client.Object, Settings.Object, ActiveModel.Object, Calibration, Models.Object, Recorder.Object);
            }

            public Guid InitialSession { get; } = Guid.Parse("eeeeeeee-eeee-eeee-eeee-eeeeeeeeeeee");

            public Mock<ISettingsManager> Settings { get; }

            public Mock<IChatHistoryManager> History { get; }

            public Mock<IOpenApiAdapter> Client { get; }

            public Mock<IModelsConfigManager> Models { get; }

            public Mock<IActiveModelContext> ActiveModel { get; }

            public Mock<IUsageRecorder> Recorder { get; }

            public ContextCalibration Calibration { get; } = new ContextCalibration();

            public HistoryCompactor Compactor { get; }

            public List<UsageRecord> Usage { get; }

            public List<IReadOnlyList<ChatMessage>> Replacements { get; } = new List<IReadOnlyList<ChatMessage>>();

            public List<ChatMessage> Snapshot { get; set; }

            public Guid? SessionId { get; set; }

            public bool ReplaceResult { get; set; } = true;

            public MessageContext CapturedMessages { get; private set; }

            public ModelContext CapturedModel { get; private set; }

            public Func<MessageContext, ModelContext, CancellationToken, Task<ChatCompletionResult>> Responder { get; set; }

            public void SetMaxTokens(int maxTokens)
            {
                Models.Setup(m => m.GetAsync(It.IsAny<CancellationToken>()))
                    .ReturnsAsync(new ModelsConfigFile
                    {
                        Models = new List<ModelDefinition>
                        {
                            new ModelDefinition { Id = 1, ModelId = "m", ProviderType = "lmstudio", MaxTokens = maxTokens }
                        }
                    });
            }
        }

        [Test]
        public async Task Prepare_UnknownWindow_ReturnsNull()
        {
            var fixture = new Fixture(window: 0)
            {
                Snapshot = UserMessages(70, 200)
            };

            var plan = await fixture.Compactor.PrepareAfterAnswerAsync("m", CancellationToken.None);

            Assert.That(plan, Is.Null);
            Assert.That(fixture.Replacements, Is.Empty);
        }

        [Test]
        public async Task Prepare_GateDisabled_ReturnsNull()
        {
            var fixture = new Fixture(enabled: false)
            {
                Snapshot = UserMessages(70, 200)
            };

            Assert.That(await fixture.Compactor.PrepareAfterAnswerAsync("m", CancellationToken.None), Is.Null);
        }

        [Test]
        public async Task Prepare_WindowFromErrorContextLength_IsUsedForTheThreshold()
        {
            var fixture = new Fixture(window: 32768);
            fixture.Calibration.RecordOverflowError(null, 8192);
            fixture.Snapshot = UserMessages(140, 200);

            var plan = await fixture.Compactor.PrepareAfterAnswerAsync("m", CancellationToken.None);

            Assert.That(plan, Is.Not.Null);
            Assert.That(plan.Budget.ContextLength, Is.EqualTo(8192));
        }

        [Test]
        public async Task Prepare_LightCompactionIsEnough_ReturnsNull_PrunesInMemory_WithoutModelCall()
        {
            var fixture = new Fixture();
            var history = new List<ChatMessage> { new ChatMessage("user", "do the work") };

            for (int i = 1; i <= 2; i++)
            {
                history.Add(ToolCall("c" + i, "src/A" + i + ".cs"));
                history.Add(new ChatMessage("tool", LargeBody(4000), "c" + i));
            }

            fixture.Snapshot = history;

            var plan = await fixture.Compactor.PrepareAfterAnswerAsync("m", CancellationToken.None);

            Assert.That(plan, Is.Null);
            Assert.That(fixture.Replacements, Has.Count.EqualTo(1), "the pruned history must be applied in memory");
            Assert.That(fixture.Replacements[0][2].Content, Is.Not.EqualTo(LargeBody(4000)));
            fixture.Client.Verify(
                c => c.SendChatAsync(It.IsAny<MessageContext>(), It.IsAny<ModelContext>(), It.IsAny<CancellationToken>()),
                Times.Never);
        }

        [Test]
        public async Task Prepare_LargeFixedOverhead_RemainderStaysWithinHistoryLimitMinusSummaryOutput()
        {
            var fixture = new Fixture(window: 16384);
            fixture.Calibration.RecordEnvelope(1000, 9000);
            var history = UserMessages(53, 1000);
            history.Add(new ChatMessage("user", "ok"));
            fixture.Snapshot = history;

            var plan = await fixture.Compactor.PrepareAfterAnswerAsync("m", CancellationToken.None);

            Assert.That(plan, Is.Not.Null);
            int remainderLimit = Math.Min(plan.Budget.HistoryTarget, plan.Budget.HistoryLimit - plan.Budget.SummaryOutput);
            Assert.That(plan.Budget.Real(EstimateTokens(plan.Remainder)), Is.LessThanOrEqualTo(remainderLimit));
            Assert.That(plan.Remainder, Has.Count.GreaterThan(1), "the summary must not take the whole room left by the overhead");
            Assert.That(plan.Remainder.Last().Content, Is.EqualTo("ok"));
        }

        [TestCase(ContextBudget.MinSummaryOutput - 1, false)]
        [TestCase(ContextBudget.MinSummaryOutput, true)]
        public async Task Prepare_SummaryOutputFloor_DecidesWhetherASummaryIsPlanned(int maxTokens, bool planned)
        {
            var fixture = new Fixture(window: 8192);
            fixture.SetMaxTokens(maxTokens);
            fixture.Snapshot = UserMessages(170, 200);

            var plan = await fixture.Compactor.PrepareAfterAnswerAsync("m", CancellationToken.None);

            Assert.That(plan != null, Is.EqualTo(planned));
        }

        [Test]
        public async Task Prepare_RemainderNeverFits_ReturnsNull()
        {
            var fixture = new Fixture();
            var history = UserMessages(40, 200);
            history.Add(new ChatMessage("user", new string('z', 12000)));
            fixture.Snapshot = history;

            Assert.That(await fixture.Compactor.PrepareAfterAnswerAsync("m", CancellationToken.None), Is.Null);
        }

        [Test]
        public async Task Prepare_RemainderNeverStartsWithTool()
        {
            var fixture = new Fixture();
            var history = new List<ChatMessage>
            {
                new ChatMessage("user", new string('a', 6000)),
                new ChatMessage("assistant", new string('b', 6000)),
                new ChatMessage("user", new string('c', 2000)),
                ToolCall("c1", "src/A.cs"),
                new ChatMessage("tool", "{\"success\":true,\"content\":\"" + new string('x', 80) + "\"}", "c1"),
                ToolCall("c2", "src/B.cs"),
                new ChatMessage("tool", "{\"success\":true,\"content\":\"" + new string('x', 80) + "\"}", "c2"),
                ToolCall("c3", "src/C.cs"),
                new ChatMessage("tool", "{\"success\":true,\"content\":\"" + new string('x', 400) + "\"}", "c3"),
                new ChatMessage("user", "last question"),
                new ChatMessage("assistant", "done")
            };
            fixture.Snapshot = history;

            var plan = await fixture.Compactor.PrepareAfterAnswerAsync("m", CancellationToken.None);

            Assert.That(plan, Is.Not.Null);
            Assert.That(plan.Remainder[0].Role, Is.EqualTo("user"));
            Assert.That(plan.Remainder[0].Content, Is.EqualTo("last question"));
        }

        [Test]
        public async Task Prepare_ExceptionInside_ReturnsNull()
        {
            var fixture = new Fixture
            {
                Snapshot = UserMessages(70, 200)
            };
            fixture.History.Setup(h => h.GetHistoryCopy()).Throws(new InvalidOperationException("boom"));

            Assert.That(await fixture.Compactor.PrepareAfterAnswerAsync("m", CancellationToken.None), Is.Null);
        }

        [Test]
        public async Task Compact_SendsSummaryWithInputAndOutputLimits()
        {
            var fixture = new Fixture
            {
                Snapshot = UserMessages(70, 200)
            };
            var plan = await fixture.Compactor.PrepareAfterAnswerAsync("m", CancellationToken.None);
            Assert.That(plan, Is.Not.Null);

            await fixture.Compactor.CompactAfterAnswerAsync(plan, CancellationToken.None);

            Assert.That(fixture.CapturedModel.MaxOutputTokens, Is.EqualTo(plan.Budget.SummaryOutput));
            string input = (string)fixture.CapturedMessages.Input[1].Content;
            Assert.That(EstimateText(input), Is.LessThanOrEqualTo(plan.Budget.SummaryInputLimit));
            Assert.That(fixture.Replacements, Has.Count.EqualTo(1));
        }

        [Test]
        public async Task Compact_Success_WritesTheSummaryToDisk()
        {
            var fixture = new Fixture
            {
                Snapshot = UserMessages(70, 200)
            };
            var plan = await fixture.Compactor.PrepareAfterAnswerAsync("m", CancellationToken.None);
            Assert.That(plan, Is.Not.Null);

            await fixture.Compactor.CompactAfterAnswerAsync(plan, CancellationToken.None);

            fixture.History.Verify(
                h => h.ReplaceHistoryAndPersistAsync("summary", plan.Remainder, 70, "m"),
                Times.Once,
                "a summary kept only in memory would be lost, and asked again, after a restart");
            fixture.History.Verify(
                h => h.ReplaceHistoryInMemory(It.IsAny<IReadOnlyList<ChatMessage>>(), It.IsAny<int>()),
                Times.Never);
        }

        [Test]
        public async Task Compact_Success_ReturnsTokensAndDurationOfAppliedSummary()
        {
            var fixture = new Fixture
            {
                Snapshot = UserMessages(70, 200),
                Responder = async (ctx, model, ct) =>
                    {
                        await Task.Delay(30).ConfigureAwait(false);
                        return new ChatCompletionResult
                        {
                            Text = "summary",
                            FinishReason = "stop",
                            Usage = new TokenUsageMetadata { PromptTokens = 800, CompletionTokens = 200, ReasoningTokens = 50, CachedTokens = 300 }
                        };
                    }
            };

            var plan = await fixture.Compactor.PrepareAfterAnswerAsync("m", CancellationToken.None);
            Assert.That(plan, Is.Not.Null);

            var result = await fixture.Compactor.CompactAfterAnswerAsync(plan, CancellationToken.None);

            Assert.That(result, Is.Not.Null);
            Assert.That(result.Text, Is.EqualTo("summary"));
            Assert.That(result.Usage.TotalTokens, Is.EqualTo(1000), "the missing total is prompt plus completion");
            Assert.That(result.Usage.ReasoningTokens, Is.EqualTo(50));
            Assert.That(result.Usage.CachedTokens, Is.EqualTo(300));
            Assert.That(result.DurationMs, Is.GreaterThanOrEqualTo(20));
        }

        [Test]
        public async Task Compact_NothingToSend_DoesNotAskTheModel()
        {
            var fixture = new Fixture
            {
                Snapshot = new List<ChatMessage> { new ChatMessage("user", "  "), new ChatMessage("user", "question") }
            };
            var budget = ContextBudget.Create(null, null, 4096, ContextBudget.FallbackContextLength, null, 0);
            var plan = new AfterAnswerCompaction(
                "m", fixture.SessionId, fixture.Snapshot.Take(1).ToList(), fixture.Snapshot.Skip(1).ToList(), budget, 2);

            await fixture.Compactor.CompactAfterAnswerAsync(plan, CancellationToken.None);

            fixture.Client.Verify(
                c => c.SendChatAsync(It.IsAny<MessageContext>(), It.IsAny<ModelContext>(), It.IsAny<CancellationToken>()),
                Times.Never,
                "a summary of nothing would be invented and replace the history");
            Assert.That(fixture.Replacements, Is.Empty);
        }

        [TestCase(0, 200)]
        [TestCase(500, 320)]
        [TestCase(900, 250)]
        [TestCase(1000, 200)]
        [TestCase(1000, 700)]
        public async Task Compact_LongestSummary_FitsTheHistoryLimit(int fixedOverhead, int chars)
        {
            var fixture = new Fixture();
            fixture.Calibration.RecordEnvelope(2000, fixedOverhead);
            fixture.Snapshot = UserMessages(16000 / chars, chars);

            var plan = await fixture.Compactor.PrepareAfterAnswerAsync("m", CancellationToken.None);
            Assert.That(plan, Is.Not.Null);
            fixture.Responder = (ctx, model, ct) => Task.FromResult(new ChatCompletionResult
            {
                Text = new string('s', plan.Budget.SummaryOutput * 4),
                FinishReason = "stop"
            });

            await fixture.Compactor.CompactAfterAnswerAsync(plan, CancellationToken.None);

            Assert.That(fixture.Replacements, Has.Count.EqualTo(1), "a summary within its budget must always be applied");
            Assert.That(plan.Budget.Real(EstimateTokens(fixture.Snapshot)), Is.LessThanOrEqualTo(plan.Budget.HistoryLimit));
        }

        [Test]
        public async Task Compact_SummaryCallOverflows_RetriesWithASmallerRequest()
        {
            var fixture = new Fixture();
            fixture.Calibration.RecordEnvelope(2000, 1000);
            fixture.Snapshot = UserMessages(70, 200);
            var limits = new List<int?>();
            var sizes = new List<int>();
            fixture.Responder = async (ctx, model, ct) =>
            {
                limits.Add(model.MaxOutputTokens);
                sizes.Add(((string)ctx.Input[1].Content).Length);
                if (limits.Count == 1)
                {
                    await Task.Delay(120).ConfigureAwait(false);
                    throw new ApiException(new ApiErrorInfo { Message = "exceeds the available context size" }, 400);
                }

                await Task.Delay(20).ConfigureAwait(false);
                return new ChatCompletionResult
                {
                    Text = "summary",
                    FinishReason = "stop",
                    Usage = new TokenUsageMetadata { PromptTokens = 100, CompletionTokens = 20 }
                };
            };

            var plan = await fixture.Compactor.PrepareAfterAnswerAsync("m", CancellationToken.None);
            Assert.That(plan, Is.Not.Null);
            var result = await fixture.Compactor.CompactAfterAnswerAsync(plan, CancellationToken.None);

            Assert.That(limits, Is.EqualTo(new int?[] { plan.Budget.SummaryOutput, ContextBudget.MinSummaryOutput }));
            Assert.That(sizes[1], Is.LessThan(sizes[0]));
            Assert.That(fixture.Replacements, Has.Count.EqualTo(1));
            Assert.That(result, Is.Not.Null);
            Assert.That(result.Usage.TotalTokens, Is.EqualTo(120), "the tokens are those of the successful attempt");
            Assert.That(result.DurationMs, Is.GreaterThanOrEqualTo(130), "the duration covers both attempts");
        }

        [Test]
        public async Task Compact_AnotherSessionWithTheSameCount_IsNotReplacedAndNotBlocked()
        {
            var fixture = new Fixture
            {
                Snapshot = UserMessages(70, 200)
            };
            var plan = await fixture.Compactor.PrepareAfterAnswerAsync("m", CancellationToken.None);
            Assert.That(plan, Is.Not.Null);

            fixture.Snapshot = UserMessages(70, 200);
            fixture.SessionId = Guid.NewGuid();
            await fixture.Compactor.CompactAfterAnswerAsync(plan, CancellationToken.None);

            Assert.That(fixture.Replacements, Is.Empty, "the summary belongs to another session");
            Assert.That(await fixture.Compactor.PrepareAfterAnswerAsync("m", CancellationToken.None), Is.Not.Null,
                "the opened session must still be allowed its own summary");
        }

        [TestCase(4096, 100, 200, "at most ~204 words")]
        [TestCase(32768, 120, 1200, "at most ~1500 words")]
        public async Task Compact_SummaryPrompt_WordLimitFollowsTheOutputBudget(int window, int count, int chars, string expected)
        {
            var fixture = new Fixture(window: window)
            {
                Snapshot = UserMessages(count, chars)
            };
            var plan = await fixture.Compactor.PrepareAfterAnswerAsync("m", CancellationToken.None);
            Assert.That(plan, Is.Not.Null);

            await fixture.Compactor.CompactAfterAnswerAsync(plan, CancellationToken.None);

            string systemPrompt = (string)fixture.CapturedMessages.Input[0].Content;
            Assert.That(systemPrompt, Does.Contain(expected));
        }

        [TestCase("empty")]
        [TestCase("truncated")]
        [TestCase("refused")]
        [TestCase("error")]
        [TestCase("timeout")]
        [TestCase("stop")]
        public async Task Compact_AnyFailure_KeepsHistoryAndBlocksTheNextSummary(string failure)
        {
            var fixture = new Fixture
            {
                Snapshot = UserMessages(70, 200)
            };

            if (failure == "empty")
                fixture.Responder = (ctx, model, ct) => Task.FromResult(new ChatCompletionResult { Text = "   ", FinishReason = "stop" });
            else if (failure == "truncated")
                fixture.Responder = (ctx, model, ct) => Task.FromResult(new ChatCompletionResult { Text = "partial", FinishReason = "length" });
            else if (failure == "refused")
                fixture.Responder = (ctx, model, ct) => Task.FromResult(new ChatCompletionResult { Text = "I can't help with that.", FinishReason = "content_filter" });
            else if (failure == "error")
                fixture.Responder = (ctx, model, ct) => Task.FromException<ChatCompletionResult>(new ApiException(new ApiErrorInfo { Message = "boom" }, 500));
            else
                fixture.Responder = async (ctx, model, ct) =>
                {
                    await Task.Delay(Timeout.Infinite, ct).ConfigureAwait(false);
                    return null;
                };

            if (failure == "timeout")
                fixture.Compactor.SummaryTimeout = TimeSpan.FromMilliseconds(80);

            var plan = await fixture.Compactor.PrepareAfterAnswerAsync("m", CancellationToken.None);
            Assert.That(plan, Is.Not.Null);

            SummaryResult result;

            using (var stop = new CancellationTokenSource())
            {
                if (failure == "stop")
                    stop.CancelAfter(80);

                result = await fixture.Compactor.CompactAfterAnswerAsync(plan, stop.Token);
            }

            Assert.That(result, Is.Null, "a failure leaves no applied summary to report");
            Assert.That(fixture.Replacements, Is.Empty);
            Assert.That(fixture.Snapshot, Has.Count.EqualTo(70), "the history must stay as it was");
            Assert.That(await fixture.Compactor.PrepareAfterAnswerAsync("m", CancellationToken.None), Is.Null,
                "a failed summary must not be retried in the same session and model");
        }

        [Test]
        public async Task Compact_Failure_KeepsThePrunedHistory()
        {
            var fixture = new Fixture();
            var history = UserMessages(70, 200);
            history.Add(ToolCall("c1", "src/A.cs"));
            history.Add(new ChatMessage("tool", LargeBody(4000), "c1"));
            fixture.Snapshot = history;
            fixture.Responder = (ctx, model, ct) => Task.FromResult(new ChatCompletionResult { Text = "  ", FinishReason = "stop" });

            var plan = await fixture.Compactor.PrepareAfterAnswerAsync("m", CancellationToken.None);
            Assert.That(plan, Is.Not.Null);
            Assert.That(fixture.Replacements, Has.Count.EqualTo(1), "the prune pass must have been applied");

            await fixture.Compactor.CompactAfterAnswerAsync(plan, CancellationToken.None);

            Assert.That(fixture.Replacements, Has.Count.EqualTo(1), "only the prune stays, the summary is not applied");
            Assert.That(fixture.Replacements[0][0].Content, Is.EqualTo(history[0].Content));
        }

        [Test]
        public async Task Compact_Failure_AnotherModelOrSessionAllowsSummaryAgain()
        {
            var fixture = new Fixture
            {
                Snapshot = UserMessages(70, 200),
                Responder = (ctx, model, ct) => Task.FromResult(new ChatCompletionResult { Text = "", FinishReason = "stop" })
            };

            var plan = await fixture.Compactor.PrepareAfterAnswerAsync("m", CancellationToken.None);
            await fixture.Compactor.CompactAfterAnswerAsync(plan, CancellationToken.None);

            Assert.That(await fixture.Compactor.PrepareAfterAnswerAsync("m", CancellationToken.None), Is.Null);
            Assert.That(await fixture.Compactor.PrepareAfterAnswerAsync("other-model", CancellationToken.None), Is.Not.Null,
                "another model allows the summary again");

            fixture.SessionId = Guid.NewGuid();
            Assert.That(await fixture.Compactor.PrepareAfterAnswerAsync("m", CancellationToken.None), Is.Not.Null,
                "a new session allows the summary again");
        }

        [Test]
        public async Task Compact_MaximumLengthSummaryWithLargestRemainder_LeavesNothingToSummarizeNext()
        {
            var fixture = new Fixture
            {
                Snapshot = UserMessages(70, 200),
                Responder = (ctx, model, ct) => Task.FromResult(new ChatCompletionResult
                {
                    Text = new string('s', 2400),
                    FinishReason = "stop"
                })
            };

            var plan = await fixture.Compactor.PrepareAfterAnswerAsync("m", CancellationToken.None);
            Assert.That(plan, Is.Not.Null);

            await fixture.Compactor.CompactAfterAnswerAsync(plan, CancellationToken.None);

            Assert.That(fixture.Replacements, Has.Count.EqualTo(1));
            Assert.That(await fixture.Compactor.PrepareAfterAnswerAsync("m", CancellationToken.None), Is.Null,
                "the compacted history must be below the threshold");
        }

        [Test]
        public async Task Compact_SummaryThatDidNotShrinkHistory_IsNotApplied()
        {
            var fixture = new Fixture
            {
                Snapshot = UserMessages(70, 200),
                Responder = (ctx, model, ct) => Task.FromResult(new ChatCompletionResult
                {
                    Text = new string('s', 15000),
                    FinishReason = "stop"
                })
            };

            var plan = await fixture.Compactor.PrepareAfterAnswerAsync("m", CancellationToken.None);
            await fixture.Compactor.CompactAfterAnswerAsync(plan, CancellationToken.None);

            Assert.That(fixture.Replacements, Is.Empty);
            Assert.That(await fixture.Compactor.PrepareAfterAnswerAsync("m", CancellationToken.None), Is.Null,
                "a failed summary is not retried in this session");
        }

        [Test]
        public async Task Compact_Timeout_RecordsTimeoutAndCompletes()
        {
            var fixture = new Fixture
            {
                Snapshot = UserMessages(70, 200)
            };
            fixture.Compactor.SummaryTimeout = TimeSpan.FromMilliseconds(80);
            fixture.Responder = async (ctx, model, ct) =>
            {
                await Task.Delay(Timeout.Infinite, ct).ConfigureAwait(false);
                return null;
            };

            var plan = await fixture.Compactor.PrepareAfterAnswerAsync("m", CancellationToken.None);
            Assert.That(plan, Is.Not.Null);

            await fixture.Compactor.CompactAfterAnswerAsync(plan, CancellationToken.None);

            Assert.That(fixture.Usage, Has.Count.EqualTo(1));
            Assert.That(fixture.Usage[0].Outcome, Is.EqualTo(UsageOutcome.Timeout));
            Assert.That(fixture.Replacements, Is.Empty);
        }

        [Test]
        public async Task Compact_Stop_RecordsCancelled()
        {
            var fixture = new Fixture
            {
                Snapshot = UserMessages(70, 200),
                Responder = async (ctx, model, ct) =>
                    {
                        await Task.Delay(Timeout.Infinite, ct).ConfigureAwait(false);
                        return null;
                    }
            };

            var plan = await fixture.Compactor.PrepareAfterAnswerAsync("m", CancellationToken.None);

            using (var cts = new CancellationTokenSource(80))
            {
                await fixture.Compactor.CompactAfterAnswerAsync(plan, cts.Token);
            }

            Assert.That(fixture.Usage, Has.Count.EqualTo(1));
            Assert.That(fixture.Usage[0].Outcome, Is.EqualTo(UsageOutcome.Cancelled));
            Assert.That(fixture.Replacements, Is.Empty);
        }

        [TestCase("length")]
        [TestCase("content_filter")]
        public async Task Compact_UnfinishedSummary_RecordsIncomplete(string finishReason)
        {
            var fixture = new Fixture
            {
                Snapshot = UserMessages(70, 200),
                Responder = (ctx, model, ct) => Task.FromResult(new ChatCompletionResult { Text = "partial", FinishReason = finishReason })
            };

            var plan = await fixture.Compactor.PrepareAfterAnswerAsync("m", CancellationToken.None);
            await fixture.Compactor.CompactAfterAnswerAsync(plan, CancellationToken.None);

            Assert.That(fixture.Usage, Has.Count.EqualTo(1));
            Assert.That(fixture.Usage[0].Outcome, Is.EqualTo(UsageOutcome.Incomplete));
            Assert.That(fixture.Replacements, Is.Empty);
        }

        [Test]
        public async Task Prepare_FixedOverheadPushesHistoryOverTheThreshold_ReturnsPlan()
        {
            var fixture = new Fixture(window: 16384);
            fixture.Calibration.RecordEnvelope(1000, 5000);
            fixture.Snapshot = UserMessages(170, 200);

            var plan = await fixture.Compactor.PrepareAfterAnswerAsync("m", CancellationToken.None);

            Assert.That(plan, Is.Not.Null, "the threshold is 80% of the window minus the fixed overhead, so ~9k tokens of history are already over it");
            Assert.That(plan.Budget.HistoryThreshold, Is.EqualTo((int)(16384 * 0.8) - 5000));
        }

        [Test]
        public async Task Prepare_FixedOverheadKeptHistoryBelowTheThreshold_ReturnsNull()
        {
            var fixture = new Fixture(window: 16384);
            fixture.Calibration.RecordEnvelope(1000, 5000);
            fixture.Snapshot = UserMessages(140, 200);

            var plan = await fixture.Compactor.PrepareAfterAnswerAsync("m", CancellationToken.None);

            Assert.That(plan, Is.Null);
            Assert.That(fixture.Replacements, Is.Empty, "nothing was pruned, so the history must stay as it was");
        }

        [Test]
        public async Task Prepare_ThirtyPercentOverhead_LightCompactionDropsHistoryBelowTheThreshold()
        {
            var fixture = new Fixture(window: 16384);
            fixture.Calibration.RecordEnvelope(1000, 4915);
            var history = new List<ChatMessage> { new ChatMessage("user", "do the work") };

            for (int i = 1; i <= 2; i++)
            {
                history.Add(ToolCall("c" + i, "src/A" + i + ".cs"));
                history.Add(new ChatMessage("tool", LargeBody(4000), "c" + i));
            }

            fixture.Snapshot = history;

            var plan = await fixture.Compactor.PrepareAfterAnswerAsync("m", CancellationToken.None);

            Assert.That(plan, Is.Null);
            Assert.That(fixture.Replacements, Has.Count.EqualTo(1), "the pruned history must be applied in memory");
            Assert.That(EstimateTokens(fixture.Snapshot), Is.LessThan((int)(16384 * 0.8) - 4915));
            fixture.Client.Verify(
                c => c.SendChatAsync(It.IsAny<MessageContext>(), It.IsAny<ModelContext>(), It.IsAny<CancellationToken>()),
                Times.Never);
        }

        [Test]
        public async Task Prepare_ThresholdBelowTheSummaryFloor_PrunesButDoesNotAskTheModel()
        {
            var fixture = new Fixture(window: 16384);
            fixture.Calibration.RecordEnvelope(1000, 11060);
            var history = UserMessages(60, 200);
            history.Add(ToolCall("c1", "src/A.cs"));
            history.Add(new ChatMessage("tool", LargeBody(4000), "c1"));
            fixture.Snapshot = history;

            var plan = await fixture.Compactor.PrepareAfterAnswerAsync("m", CancellationToken.None);

            Assert.That(plan, Is.Null);
            Assert.That(fixture.Replacements, Has.Count.EqualTo(1), "light compaction is free and still runs");
            fixture.Client.Verify(
                c => c.SendChatAsync(It.IsAny<MessageContext>(), It.IsAny<ModelContext>(), It.IsAny<CancellationToken>()),
                Times.Never,
                "a threshold below the floor would start a summary after almost every answer");
        }

        [TestCase(11060, false)]
        [TestCase(11059, true)]
        public async Task Prepare_HistoryThresholdFloor_DecidesWhetherASummaryIsPlanned(int fixedOverhead, bool planned)
        {
            var fixture = new Fixture(window: 16384);
            fixture.Calibration.RecordEnvelope(1000, fixedOverhead);
            fixture.Snapshot = UserMessages(60, 200);

            var plan = await fixture.Compactor.PrepareAfterAnswerAsync("m", CancellationToken.None);

            Assert.That(plan != null, Is.EqualTo(planned), "the overheads leave a threshold of 2047 and 2048 tokens");
        }

        [Test]
        public async Task Prepare_OverheadAboveEightyPercentOfTheWindow_LeavesHistoryUntouched()
        {
            var fixture = new Fixture(window: 16384);
            fixture.Calibration.RecordEnvelope(1000, 13500);
            var history = UserMessages(140, 200);
            history.Add(ToolCall("c1", "src/A.cs"));
            history.Add(new ChatMessage("tool", LargeBody(4000), "c1"));
            fixture.Snapshot = history;

            var plan = await fixture.Compactor.PrepareAfterAnswerAsync("m", CancellationToken.None);

            Assert.That(plan, Is.Null);
            Assert.That(fixture.Replacements, Is.Empty, "without a threshold nothing is pruned either");
            Assert.That(fixture.Snapshot, Has.Count.EqualTo(history.Count));
            fixture.Client.Verify(
                c => c.SendChatAsync(It.IsAny<MessageContext>(), It.IsAny<ModelContext>(), It.IsAny<CancellationToken>()),
                Times.Never);
        }

        [Test]
        public async Task Compact_LargeMaxTokens_LongestSummaryIsAppliedAndNothingIsLeftToSummarize()
        {
            var fixture = new Fixture(window: 10000);
            fixture.SetMaxTokens(7000);
            fixture.Snapshot = UserMessages(170, 200);

            var plan = await fixture.Compactor.PrepareAfterAnswerAsync("m", CancellationToken.None);

            Assert.That(plan, Is.Not.Null);
            Assert.That(plan.Budget.HistoryTarget, Is.EqualTo(plan.Budget.HistoryLimit), "the large output reserve makes the history limit the binding size");

            fixture.Responder = (ctx, model, ct) => Task.FromResult(new ChatCompletionResult
            {
                Text = new string('s', plan.Budget.SummaryOutput * 4),
                FinishReason = "stop"
            });

            await fixture.Compactor.CompactAfterAnswerAsync(plan, CancellationToken.None);

            Assert.That(fixture.Replacements, Has.Count.EqualTo(1), "a summary within its budget must be applied even when the history limit is the target");
            Assert.That(await fixture.Compactor.PrepareAfterAnswerAsync("m", CancellationToken.None), Is.Null,
                "the compacted history must be below the threshold");
        }

        [Test]
        public async Task Compact_MaximumLengthSummary_StaysAcceptedWhenTheThresholdBoundIsTheTightest()
        {
            var fixture = new Fixture(window: 16384);
            fixture.Calibration.RecordEnvelope(1000, 4915);
            fixture.Calibration.RecordSuccessfulRound(promptTokens: 808, envelopeEstimate: 800);
            fixture.SetMaxTokens(2080);
            fixture.Snapshot = UserMessages(600, 190); // one more message fits the remainder without the threshold cap

            var plan = await fixture.Compactor.PrepareAfterAnswerAsync("m", CancellationToken.None);

            Assert.That(plan, Is.Not.Null);
            Assert.That(plan.Budget.HistoryThreshold - plan.Budget.SummaryOutput - 1, Is.LessThan(plan.Budget.HistoryTarget),
                "a summary that fills its budget would leave a remainder above the threshold unless the remainder is capped by the threshold");

            fixture.Responder = (ctx, model, ct) => Task.FromResult(new ChatCompletionResult
            {
                Text = new string('s', plan.Budget.SummaryOutput * 4),
                FinishReason = "stop"
            });

            await fixture.Compactor.CompactAfterAnswerAsync(plan, CancellationToken.None);

            Assert.That(fixture.Replacements, Has.Count.EqualTo(1), "the capped remainder and a summary within its budget must be applied");
            Assert.That(plan.Budget.Real(EstimateTokens(fixture.Snapshot)), Is.LessThan(plan.Budget.HistoryThreshold));
        }
    }
}
