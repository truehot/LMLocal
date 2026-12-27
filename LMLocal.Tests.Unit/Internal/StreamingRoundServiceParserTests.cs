using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Application.Chat;
using LMLocal.Application.ChatSessionStream;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.LlmApi;
using LMLocal.Infrastructure.LlmApi.Responses;
using LMLocal.Infrastructure.ModelsConfig;
using Moq;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Internal
{
    /// <summary>The round hands the stream processor the parser that came with the stream.</summary>
    [TestFixture]
    public class StreamingRoundServiceParserTests
    {
        private class StubParser : ISseParser
        {
            public bool RequiresCompletion => false;

            public List<StreamChunk> ExtractDeltas(string line)
            {
                return new List<StreamChunk>();
            }
        }

        [Test]
        public async Task RunAsync_PassesTheParserOfTheStreamToTheProcessor()
        {
            var parser = new StubParser();
            ISseParser received = null;

            var settingsManager = new Mock<ISettingsManager>();
            settingsManager.Setup(s => s.Current).Returns(new AppSettings());
            settingsManager.Setup(s => s.BatchIntervalMs).Returns(100);

            var adapter = new Mock<IOpenApiAdapter>();
            adapter
                .Setup(a => a.SendChatStreamingAsync(It.IsAny<MessageContext>(), It.IsAny<ModelContext>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(() => new StreamingResponse(new MemoryStream(), new HttpResponseMessage(), new HttpRequestMessage(), new StringContent(string.Empty)) { Parser = parser });

            var processor = new Mock<IStreamProcessor>();
            processor
                .Setup(p => p.ProcessStreamAsync(It.IsAny<Stream>(), It.IsAny<ISseParser>(), It.IsAny<CancellationToken>(), It.IsAny<Func<TextStreamChunk, TokenGenerationStats, Task>>(), It.IsAny<int>()))
                .Callback<Stream, ISseParser, CancellationToken, Func<TextStreamChunk, TokenGenerationStats, Task>, int>((stream, sseParser, token, onChunk, interval) => received = sseParser)
                .ReturnsAsync(new StreamCompletionResult { ContentResponse = "ok", StopReason = StreamStopReason.Completed, FinishReason = "stop" });

            var factory = new Mock<IStreamProcessorFactory>();
            factory.Setup(f => f.Create(It.IsAny<string>())).Returns(processor.Object);

            var modelsConfig = new Mock<IModelsConfigManager>();
            modelsConfig
                .Setup(m => m.GetAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync(new ModelsConfigFile { Models = new List<ModelDefinition>() });

            var history = new Mock<IChatHistoryManager>();
            history.Setup(h => h.BuildUserMessagesWithHistory(It.IsAny<string>())).Returns(new List<ChatMessage>());

            var service = new StreamingRoundService(adapter.Object, settingsManager.Object, factory.Object, modelsConfig.Object);

            await service.RunAsync(new StreamRoundRequest { History = history.Object, Prompt = "hello", ModelId = "model" }, CancellationToken.None).ConfigureAwait(false);

            Assert.That(received, Is.SameAs(parser));
        }

        [Test]
        public async Task RunAsync_WithSkipModelProfile_DoesNotUseTheChatModelSettings()
        {
            ModelContext receivedModel = null;

            var settingsManager = new Mock<ISettingsManager>();
            settingsManager.Setup(s => s.Current).Returns(new AppSettings());
            settingsManager.Setup(s => s.BatchIntervalMs).Returns(100);

            var adapter = new Mock<IOpenApiAdapter>();
            adapter
                .Setup(a => a.SendChatStreamingAsync(It.IsAny<MessageContext>(), It.IsAny<ModelContext>(), It.IsAny<CancellationToken>()))
                .Callback<MessageContext, ModelContext, CancellationToken>((message, model, token) => receivedModel = model)
                .ReturnsAsync(() => new StreamingResponse(new MemoryStream(), new HttpResponseMessage(), new HttpRequestMessage(), new StringContent(string.Empty)) { Parser = new StubParser() });

            var processor = new Mock<IStreamProcessor>();
            processor
                .Setup(p => p.ProcessStreamAsync(It.IsAny<Stream>(), It.IsAny<ISseParser>(), It.IsAny<CancellationToken>(), It.IsAny<Func<TextStreamChunk, TokenGenerationStats, Task>>(), It.IsAny<int>()))
                .ReturnsAsync(new StreamCompletionResult { ContentResponse = "ok", StopReason = StreamStopReason.Completed, FinishReason = "stop" });

            var factory = new Mock<IStreamProcessorFactory>();
            factory.Setup(f => f.Create(It.IsAny<string>())).Returns(processor.Object);

            var modelsConfig = new Mock<IModelsConfigManager>();
            modelsConfig
                .Setup(m => m.GetAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync(new ModelsConfigFile { Models = new List<ModelDefinition>() });

            var history = new Mock<IChatHistoryManager>();
            history.Setup(h => h.BuildUserMessagesWithHistory(It.IsAny<string>())).Returns(new List<ChatMessage>());

            var service = new StreamingRoundService(adapter.Object, settingsManager.Object, factory.Object, modelsConfig.Object);

            await service.RunAsync(
                new StreamRoundRequest { History = history.Object, Prompt = "hello", ModelId = "model", SkipModelProfile = true },
                CancellationToken.None).ConfigureAwait(false);

            modelsConfig.Verify(m => m.GetAsync(It.IsAny<CancellationToken>()), Times.Never, "the settings of the chat model do not belong to the script model");
            Assert.That(receivedModel, Is.Not.Null);
            Assert.That(receivedModel.MaxOutputTokens, Is.Null);
            Assert.That(receivedModel.ContextLength, Is.Null);
            Assert.That(receivedModel.Reasoning, Is.Null);
        }
    }
}
