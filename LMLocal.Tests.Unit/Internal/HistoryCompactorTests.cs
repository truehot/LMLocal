using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Application.Chat;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.LlmApi;
using LMLocal.Infrastructure.LlmApi.Provider;
using LMLocal.Infrastructure.Persistence;
using LMLocal.Application.Abstractions.Ports;
using Moq;
using NUnit.Framework;

namespace LMLocal.Tests.Unit
{
    [TestFixture]
    public class HistoryCompactorTests
    {
        private static readonly Guid SessionId = Guid.Parse("cccccccc-cccc-cccc-cccc-cccccccccccc");

        private static Mock<ISettingsManager> EnabledSettings(string provider = "lmstudio")
        {
            var mockSettings = new Mock<ISettingsManager>();
            mockSettings.Setup(s => s.SystemPrompt).Returns("sys");
            mockSettings.Setup(s => s.Current).Returns(new AppSettings { EnableHistoryCompaction = true, Provider = provider });
            return mockSettings;
        }

        private static ChatHistoryManager CreateHistory(Mock<ISettingsManager> settings)
        {
            return new ChatHistoryManager(settings.Object, new Mock<IChatPersistenceService>().Object, new ProviderPolicy());
        }

        private static string LongText(int length)
        {
            return new string('a', length);
        }

        private static async Task<(AfterAnswerCompaction Plan, HistoryCompactor Compactor)> PrepareAsync(HistoryCompactor compactor)
        {
            var plan = await compactor.PrepareAfterAnswerAsync("m", CancellationToken.None).ConfigureAwait(false);
            return (plan, compactor);
        }

        [Test]
        public async Task PrepareAfterAnswer_ReturnsPlan_WhenOverThreshold()
        {
            var mockSettings = EnabledSettings();
            var history = CreateHistory(mockSettings);
            for (int i = 0; i < 100; i++)
                history.AddUserMessage(LongText(200));

            var mockActiveModelContext = new Mock<IActiveModelContext>();
            mockActiveModelContext.SetupGet(a => a.MaxContextLength).Returns(4096);
            var compactor = new HistoryCompactor(history, new Mock<IOpenApiAdapter>().Object, mockSettings.Object, mockActiveModelContext.Object);

            var plan = await compactor.PrepareAfterAnswerAsync("m", CancellationToken.None).ConfigureAwait(false);

            Assert.That(plan, Is.Not.Null);
        }

        [Test]
        public async Task CompactAfterAnswer_ReplacesHistory_OnNonEmptySummary()
        {
            var mockSettings = EnabledSettings();

            var snapshot = new List<ChatMessage>();
            for (int i = 0; i < 50; i++)
                snapshot.Add(new ChatMessage("user", "message " + i + " " + LongText(300)));

            var mockHistory = new Mock<IChatHistoryManager>();
            mockHistory.Setup(h => h.GetHistoryCopy()).Returns(snapshot);
            mockHistory.SetupGet(h => h.CurrentSessionId).Returns(SessionId);
            mockHistory.Setup(h => h.ReplaceHistoryAndPersistAsync(It.IsAny<string>(), It.IsAny<IEnumerable<ChatMessage>>(), It.IsAny<int>(), It.IsAny<string>())).ReturnsAsync(true);

            var mockClient = new Mock<IOpenApiAdapter>();
            mockClient.Setup(c => c.SendChatAsync(It.IsAny<MessageContext>(), It.IsAny<ModelContext>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new ChatCompletionResult { Text = "summary content", FinishReason = "stop" });

            var mockActiveModelContext = new Mock<IActiveModelContext>();
            mockActiveModelContext.SetupGet(a => a.MaxContextLength).Returns(4096);

            var compactor = new HistoryCompactor(mockHistory.Object, mockClient.Object, mockSettings.Object, mockActiveModelContext.Object);
            var plan = await compactor.PrepareAfterAnswerAsync("m", CancellationToken.None).ConfigureAwait(false);
            Assert.That(plan, Is.Not.Null);

            await compactor.CompactAfterAnswerAsync(plan, CancellationToken.None).ConfigureAwait(false);

            mockHistory.Verify(h => h.ReplaceHistoryAndPersistAsync("summary content", plan.Remainder, snapshot.Count, "m"), Times.Once);
        }

        [Test]
        public async Task PrepareAfterAnswer_ReturnsNull_WhenBelowThreshold()
        {
            var mockSettings = EnabledSettings();
            var history = CreateHistory(mockSettings);
            history.AddUserMessage("short");
            var mockActiveModelContext = new Mock<IActiveModelContext>();
            mockActiveModelContext.SetupGet(a => a.MaxContextLength).Returns(10000);
            var compactor = new HistoryCompactor(history, new Mock<IOpenApiAdapter>().Object, mockSettings.Object, mockActiveModelContext.Object);

            var plan = await compactor.PrepareAfterAnswerAsync("m", CancellationToken.None).ConfigureAwait(false);

            Assert.That(plan, Is.Null);
        }

        [Test]
        public async Task PrepareAfterAnswer_WithDynamicSettings_ReadsCurrentSetting()
        {
            var mockHistory = new Mock<IChatHistoryManager>();
            mockHistory.Setup(h => h.GetHistoryCopy()).Returns(new List<ChatMessage>());
            var mockSettings = EnabledSettings();

            var mockActiveModelContext = new Mock<IActiveModelContext>();
            mockActiveModelContext.SetupGet(a => a.MaxContextLength).Returns(4096);
            var compactor = new HistoryCompactor(mockHistory.Object, new Mock<IOpenApiAdapter>().Object, mockSettings.Object, mockActiveModelContext.Object);

            var result = await compactor.PrepareAfterAnswerAsync("m", CancellationToken.None).ConfigureAwait(false);
            Assert.That(result, Is.Null);
        }

        [Test]
        public async Task PrepareAfterAnswer_WithSettingsDisabled_ReturnsNull()
        {
            var mockHistory = new Mock<IChatHistoryManager>();
            mockHistory.Setup(h => h.GetHistoryCopy()).Returns(
                Enumerable.Range(0, 100).Select(i => new ChatMessage("user", LongText(200))).ToList()
            );
            var mockSettings = new Mock<ISettingsManager>();
            mockSettings.Setup(s => s.Current).Returns(new AppSettings { EnableHistoryCompaction = false });

            var mockActiveModelContext = new Mock<IActiveModelContext>();
            mockActiveModelContext.SetupGet(a => a.MaxContextLength).Returns(4096);
            var compactor = new HistoryCompactor(mockHistory.Object, new Mock<IOpenApiAdapter>().Object, mockSettings.Object, mockActiveModelContext.Object);

            var result = await compactor.PrepareAfterAnswerAsync("m", CancellationToken.None).ConfigureAwait(false);
            Assert.That(result, Is.Null);
        }

        [Test]
        public void SummarizeAsync_NullOrEmptyHistory_ReturnsNull()
        {
            var mockSettings = new Mock<ISettingsManager>();
            var mockClient = new Mock<IOpenApiAdapter>();
            var mockActiveModelContext = new Mock<IActiveModelContext>();
            mockActiveModelContext.SetupGet(a => a.MaxContextLength).Returns(16384);
            var compactor = new HistoryCompactor(
                new Mock<IChatHistoryManager>().Object,
                mockClient.Object, mockSettings.Object, mockActiveModelContext.Object);

            var r1 = compactor.SummarizeAsync(null, "m", CancellationToken.None).GetAwaiter().GetResult();
            var r2 = compactor.SummarizeAsync(new List<ChatMessage>(), "m", CancellationToken.None).GetAwaiter().GetResult();

            Assert.That(r1, Is.Null);
            Assert.That(r2, Is.Null);
        }

        [Test]
        public void SummarizeAsync_Success_ReturnsSummary()
        {
            var mockSettings = new Mock<ISettingsManager>();
            var mockActiveModelContext = new Mock<IActiveModelContext>();
            mockActiveModelContext.SetupGet(a => a.MaxContextLength).Returns(16384);

            var mockClient = new Mock<IOpenApiAdapter>();
            mockClient.Setup(c => c.SendChatAsync(It.IsAny<MessageContext>(), It.IsAny<ModelContext>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new ChatCompletionResult
                {
                    Text = "summary text",
                    Usage = new TokenUsageMetadata { PromptTokens = 900, CompletionTokens = 90 }
                });

            var history = new List<ChatMessage>
            {
                new ChatMessage("user", "hello"),
                new ChatMessage("assistant", "hi")
            };

            var compactor = new HistoryCompactor(
                new Mock<IChatHistoryManager>().Object,
                mockClient.Object, mockSettings.Object, mockActiveModelContext.Object);

            var result = compactor.SummarizeAsync(history, "m", CancellationToken.None).GetAwaiter().GetResult();

            Assert.That(result.Text, Is.EqualTo("summary text"));
            Assert.That(result.Usage.TotalTokens, Is.EqualTo(990), "the missing total is prompt plus completion");
            Assert.That(result.DurationMs, Is.GreaterThanOrEqualTo(0));
        }

        [Test]
        public void SummarizeAsync_WithoutUsage_ReturnsSummaryWithoutTokens()
        {
            var mockSettings = new Mock<ISettingsManager>();
            var mockActiveModelContext = new Mock<IActiveModelContext>();
            mockActiveModelContext.SetupGet(a => a.MaxContextLength).Returns(16384);

            var mockClient = new Mock<IOpenApiAdapter>();
            mockClient.Setup(c => c.SendChatAsync(It.IsAny<MessageContext>(), It.IsAny<ModelContext>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new ChatCompletionResult { Text = "summary text" });

            var compactor = new HistoryCompactor(
                new Mock<IChatHistoryManager>().Object,
                mockClient.Object, mockSettings.Object, mockActiveModelContext.Object);

            var result = compactor.SummarizeAsync(
                new List<ChatMessage> { new ChatMessage("user", "hello") }, "m", CancellationToken.None).GetAwaiter().GetResult();

            Assert.That(result.Text, Is.EqualTo("summary text"));
            Assert.That(result.Usage, Is.Null, "no tokens reported means no statistics line");
        }

        [Test]
        public void SummarizeAsync_UsageWithoutTokenCounts_KeepsUsageNull()
        {
            var mockSettings = new Mock<ISettingsManager>();
            var mockActiveModelContext = new Mock<IActiveModelContext>();
            mockActiveModelContext.SetupGet(a => a.MaxContextLength).Returns(16384);

            var mockClient = new Mock<IOpenApiAdapter>();
            mockClient.Setup(c => c.SendChatAsync(It.IsAny<MessageContext>(), It.IsAny<ModelContext>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new ChatCompletionResult { Text = "summary text", Usage = new TokenUsageMetadata() });

            var compactor = new HistoryCompactor(
                new Mock<IChatHistoryManager>().Object,
                mockClient.Object, mockSettings.Object, mockActiveModelContext.Object);

            var result = compactor.SummarizeAsync(
                new List<ChatMessage> { new ChatMessage("user", "hello") }, "m", CancellationToken.None).GetAwaiter().GetResult();

            Assert.That(result.Text, Is.EqualTo("summary text"));
            Assert.That(result.Usage, Is.Null, "a usage object without any count is no statistics line");
        }

        [Test]
        public void SummarizeAsync_SkipsToolsAndEmptyAssistant()
        {
            var mockSettings = new Mock<ISettingsManager>();
            var mockActiveModelContext = new Mock<IActiveModelContext>();
            mockActiveModelContext.SetupGet(a => a.MaxContextLength).Returns(16384);

            MessageContext captured = null;
            var mockClient = new Mock<IOpenApiAdapter>();
            mockClient.Setup(c => c.SendChatAsync(It.IsAny<MessageContext>(), It.IsAny<ModelContext>(), It.IsAny<CancellationToken>()))
                .Callback<MessageContext, ModelContext, CancellationToken>((ctx, mc, ct) => captured = ctx)
                .ReturnsAsync(new ChatCompletionResult { Text = "ok" });

            var history = new List<ChatMessage>
            {
                new ChatMessage("user", "hello"),
                new ChatMessage("assistant", null) { ToolCalls = new List<ChatToolCall>() },
                new ChatMessage("tool", "{}", "c1"),
                new ChatMessage("assistant", "answer"),
            };

            var compactor = new HistoryCompactor(
                new Mock<IChatHistoryManager>().Object,
                mockClient.Object, mockSettings.Object, mockActiveModelContext.Object);

            compactor.SummarizeAsync(history, "m", CancellationToken.None).GetAwaiter().GetResult();

            var text = captured.Input[1].Content.ToString();
            Assert.That(text, Does.Contain("user: hello"));
            Assert.That(text, Does.Contain("assistant: answer"));
            Assert.That(text, Does.Not.Contain("tool"));
            Assert.That(text, Does.Not.Contain("{}"));
        }

        [Test]
        public async Task CompactAfterAnswer_UsesPromptThatDoesNotCopyCode()
        {
            var fixture = new EndOfSessionFixture(new ChatCompletionResult { Text = "summary", FinishReason = "stop" });
            var plan = await fixture.PrepareAsync().ConfigureAwait(false);

            await fixture.Compactor.CompactAfterAnswerAsync(plan, CancellationToken.None).ConfigureAwait(false);

            string systemPrompt = fixture.CapturedMessages.Input[0].Content.ToString();
            Assert.That(systemPrompt, Does.Contain("Do not reproduce large code blocks"));
            Assert.That(systemPrompt, Does.Not.Contain("Copy all code blocks"));
        }

        [Test]
        public async Task CompactAfterAnswer_LengthStop_KeepsHistory()
        {
            var fixture = new EndOfSessionFixture(new ChatCompletionResult { Text = "cut off summ", FinishReason = "length" });
            var plan = await fixture.PrepareAsync().ConfigureAwait(false);

            await fixture.Compactor.CompactAfterAnswerAsync(plan, CancellationToken.None).ConfigureAwait(false);

            fixture.History.Verify(
                h => h.ReplaceHistoryAndPersistAsync(It.IsAny<string>(), It.IsAny<IEnumerable<ChatMessage>>(), It.IsAny<int>(), It.IsAny<string>()), Times.Never);
        }

        [Test]
        public async Task CompactAfterAnswer_ProfileWithReasoning_SendsReasoningNone()
        {
            var fixture = new EndOfSessionFixture(
                new ChatCompletionResult { Text = "summary", FinishReason = "stop" },
                profileReasoningEffort: "medium");
            var plan = await fixture.PrepareAsync().ConfigureAwait(false);

            await fixture.Compactor.CompactAfterAnswerAsync(plan, CancellationToken.None).ConfigureAwait(false);

            Assert.That(fixture.CapturedModel.Reasoning, Is.EqualTo("none"));
        }

        [Test]
        public async Task CompactAfterAnswer_ProfileWithReasoningOnResponses_SendsReasoningLow()
        {
            var fixture = new EndOfSessionFixture(
                new ChatCompletionResult { Text = "summary", FinishReason = "stop" },
                profileReasoningEffort: "medium",
                provider: "openairesponses");
            var plan = await fixture.PrepareAsync().ConfigureAwait(false);

            await fixture.Compactor.CompactAfterAnswerAsync(plan, CancellationToken.None).ConfigureAwait(false);

            Assert.That(fixture.CapturedModel.Reasoning, Is.EqualTo("low"));
        }

        [Test]
        public async Task CompactAfterAnswer_ProfileWithoutReasoning_SendsNoReasoning()
        {
            var fixture = new EndOfSessionFixture(
                new ChatCompletionResult { Text = "summary", FinishReason = "stop" },
                profileReasoningEffort: null);
            var plan = await fixture.PrepareAsync().ConfigureAwait(false);

            await fixture.Compactor.CompactAfterAnswerAsync(plan, CancellationToken.None).ConfigureAwait(false);

            Assert.That(fixture.CapturedModel.Reasoning, Is.Null);
        }

        [Test]
        public void SummarizeAsync_Refusal_ReturnsNothing()
        {
            var fixture = new EndOfSessionFixture(
                new ChatCompletionResult { Text = "I can't help with that.", FinishReason = "content_filter" });

            var result = fixture.Compactor.SummarizeAsync(
                new List<ChatMessage> { new ChatMessage("user", "hello") }, "m", CancellationToken.None).GetAwaiter().GetResult();

            Assert.That(result, Is.Null, "a refusal must not replace the chat");
        }

        [Test]
        public void SummarizeAsync_LengthStop_StillReturnsSummary()
        {
            var fixture = new EndOfSessionFixture(
                new ChatCompletionResult { Text = "manual summary", FinishReason = "length" },
                profileReasoningEffort: "medium");

            var result = fixture.Compactor.SummarizeAsync(
                new List<ChatMessage> { new ChatMessage("user", "hello") }, "m", CancellationToken.None).GetAwaiter().GetResult();

            Assert.That(result.Text, Is.EqualTo("manual summary"));
            Assert.That(fixture.CapturedModel.Reasoning, Is.Null);
            Assert.That(fixture.CapturedMessages.Input[0].Content.ToString(), Does.Contain("Copy all code blocks"));
        }

        /// <summary>
        /// End-of-session compaction over a history large enough to need it, with an optional model profile.
        /// </summary>
        private sealed class EndOfSessionFixture
        {
            public EndOfSessionFixture(ChatCompletionResult choice, string profileReasoningEffort = null, string provider = "lmstudio")
            {
                var settings = new Mock<ISettingsManager>();
                settings.Setup(s => s.Current).Returns(new AppSettings
                {
                    EnableHistoryCompaction = true,
                    Provider = provider,
                    ProviderId = null
                });

                var snapshot = new List<ChatMessage>();
                for (int i = 0; i < 50; i++)
                    snapshot.Add(new ChatMessage("user", "message " + i + " " + LongText(300)));

                History = new Mock<IChatHistoryManager>();
                History.Setup(h => h.GetHistoryCopy()).Returns(snapshot);
                History.SetupGet(h => h.CurrentSessionId).Returns(SessionId);
                History.Setup(h => h.ReplaceHistoryAndPersistAsync(It.IsAny<string>(), It.IsAny<IEnumerable<ChatMessage>>(), It.IsAny<int>(), It.IsAny<string>()))
                    .ReturnsAsync(true);

                var client = new Mock<IOpenApiAdapter>();
                client.Setup(c => c.SendChatAsync(It.IsAny<MessageContext>(), It.IsAny<ModelContext>(), It.IsAny<CancellationToken>()))
                    .Callback<MessageContext, ModelContext, CancellationToken>((ctx, mc, ct) =>
                    {
                        CapturedMessages = ctx;
                        CapturedModel = mc;
                    })
                    .ReturnsAsync(choice);

                var models = new Mock<LMLocal.Infrastructure.ModelsConfig.IModelsConfigManager>();
                models.Setup(m => m.GetAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new ModelsConfigFile
                {
                    Models = new List<ModelDefinition>
                    {
                        new ModelDefinition { ModelId = "m", ProviderType = provider, ProviderId = null, ReasoningEffort = profileReasoningEffort }
                    }
                });

                var activeModel = new Mock<IActiveModelContext>();
                activeModel.SetupGet(a => a.MaxContextLength).Returns(4096);

                Compactor = new HistoryCompactor(History.Object, client.Object, settings.Object, activeModel.Object, null, models.Object, providerPolicy: new LMLocal.Infrastructure.LlmApi.Provider.ProviderPolicy());
            }

            public HistoryCompactor Compactor { get; }

            public Mock<IChatHistoryManager> History { get; }

            public MessageContext CapturedMessages { get; private set; }

            public ModelContext CapturedModel { get; private set; }

            public async Task<AfterAnswerCompaction> PrepareAsync()
            {
                var plan = await Compactor.PrepareAfterAnswerAsync("m", CancellationToken.None).ConfigureAwait(false);
                Assert.That(plan, Is.Not.Null, "the fixture must be over the threshold");
                return plan;
            }
        }
    }
}
