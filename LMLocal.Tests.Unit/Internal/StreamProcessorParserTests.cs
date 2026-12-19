using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.LlmApi.Protocols.ChatCompletions;
using LMLocal.Infrastructure.LlmApi.Protocols.OpenAiResponses;
using LMLocal.Infrastructure.Streaming;
using Moq;
using NUnit.Framework;

namespace LMLocal.Tests.Unit
{
    /// <summary>The processor reads the stream with the parser it is given, not with a parser of its own.</summary>
    [TestFixture]
    public class StreamProcessorParserTests
    {
        private class FixedParser : ISseParser
        {
            public bool RequiresCompletion => false;

            public List<StreamChunk> ExtractDeltas(string line)
            {
                return new List<StreamChunk> { new TextStreamChunk("from-parser:" + line, ChunkKind.Content) };
            }
        }

        private class StubParser : ISseParser
        {
            private readonly List<StreamChunk> _chunks;

            public StubParser(bool requiresCompletion, params StreamChunk[] chunks)
            {
                RequiresCompletion = requiresCompletion;
                _chunks = new List<StreamChunk>(chunks ?? new StreamChunk[0]);
            }

            public bool RequiresCompletion { get; }

            public List<StreamChunk> ExtractDeltas(string line)
            {
                return new List<StreamChunk>(_chunks);
            }
        }

        private class BlockingReadStream : Stream
        {
            private readonly ManualResetEventSlim _gate = new ManualResetEventSlim(false);
            private volatile bool _disposed;

            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => 0;
            public override long Position { get => 0; set => throw new NotSupportedException(); }

            public override void Flush() { }

            public override int Read(byte[] buffer, int offset, int count)
            {
                _gate.Wait();
                if (_disposed)
                    throw new ObjectDisposedException(nameof(BlockingReadStream));
                return 0;
            }

            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();

            protected override void Dispose(bool disposing)
            {
                _disposed = true;
                _gate.Set();
                base.Dispose(disposing);
            }
        }

        private static async Task<StreamCompletionResult> ProcessAsync(string input, ISseParser parser, CancellationToken cancellationToken = default(CancellationToken))
        {
            var settings = new Mock<ISettingsManager>();
            settings.Setup(s => s.Current).Returns(new AppSettings { StreamInactivityTimeoutSeconds = 0 });
            var processor = new StreamProcessor(Mock.Of<ITokenSpeedCalculator>(), settings.Object);

            using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(input)))
            {
                return await processor.ProcessStreamAsync(stream, parser, cancellationToken, null, 1).ConfigureAwait(false);
            }
        }

        [Test]
        public async Task ProcessStreamAsync_UsesGivenParser()
        {
            var result = await ProcessAsync("abc\n", new FixedParser()).ConfigureAwait(false);

            Assert.That(result.ContentResponse, Is.EqualTo("from-parser:abc"));
        }

        [Test]
        public async Task ProcessStreamAsync_CompletionProviderState_ReachesResult()
        {
            var state = new ProviderState("source", "[{\"type\":\"message\"}]");
            var parser = new StubParser(true, new CompletionStreamChunk(finishReason: "stop", providerState: state));

            var result = await ProcessAsync("x\n", parser).ConfigureAwait(false);

            Assert.That(result.ProviderState, Is.SameAs(state));
            Assert.That(result.StopReason, Is.EqualTo(StreamStopReason.Completed));
            Assert.That(result.ErrorMessage, Is.Null);
        }

        [Test]
        public async Task ProcessStreamAsync_RequiresCompletionWithoutCompletion_ReturnsError()
        {
            var parser = new StubParser(true, new TextStreamChunk("half", ChunkKind.Content));

            var result = await ProcessAsync("abc\n", parser).ConfigureAwait(false);

            Assert.That(result.StopReason, Is.EqualTo(StreamStopReason.Error));
            Assert.That(result.ErrorMessage, Is.EqualTo("The response stream ended before the model finished."));
            Assert.That(result.FinishReason, Is.Null);
        }

        [Test]
        public async Task ProcessStreamAsync_WithoutRequiresCompletionAndNoCompletion_ReturnsCompleted()
        {
            var parser = new StubParser(false, new TextStreamChunk("half", ChunkKind.Content));

            var result = await ProcessAsync("abc\n", parser).ConfigureAwait(false);

            Assert.That(result.StopReason, Is.EqualTo(StreamStopReason.Completed));
            Assert.That(result.ErrorMessage, Is.Null);
            Assert.That(result.ContentResponse, Is.EqualTo("half"));
        }

        [Test]
        public async Task ProcessStreamAsync_ChatCompletionsWithoutCompletion_ReturnsCompleted()
        {
            var result = await ProcessAsync("data: {\"choices\":[{\"delta\":{\"content\":\"hi\"}}]}\n", new ChatCompletionsSseParser()).ConfigureAwait(false);

            Assert.That(result.StopReason, Is.EqualTo(StreamStopReason.Completed));
            Assert.That(result.ErrorMessage, Is.Null);
            Assert.That(result.ContentResponse, Is.EqualTo("hi"));
        }

        [Test]
        public async Task ProcessStreamAsync_ResponsesCallWithLostDelta_UsesTheArgumentsOfTheFinishedItem()
        {
            const string input = "data: {\"type\":\"response.output_item.added\",\"output_index\":0,\"item\":{\"type\":\"function_call\",\"call_id\":\"call_a\",\"name\":\"create_file\",\"arguments\":\"\"}}\n" +
                                 "data: {\"type\":\"response.function_call_arguments.delta\",\"output_index\":0,\"delta\":\"{\\\"path\\\":\\\"a.cs\\\"}\"}\n" +
                                 "data: {\"type\":\"response.output_item.done\",\"output_index\":0,\"item\":{\"type\":\"function_call\",\"call_id\":\"call_a\",\"name\":\"create_file\",\"arguments\":\"{\\\"path\\\":\\\"src/a.cs\\\"}\"}}\n" +
                                 "data: {\"type\":\"response.completed\",\"response\":{\"status\":\"completed\"}}\n";

            var result = await ProcessAsync(input, new ResponsesSseParser("source")).ConfigureAwait(false);

            Assert.That(result.ErrorMessage, Is.Null);
            Assert.That(result.ToolCalls.Count, Is.EqualTo(1));
            Assert.That(result.ToolCalls[0].ArgumentsJson, Is.EqualTo("{\"path\":\"src/a.cs\"}"));
        }

        [Test]
        public async Task ProcessStreamAsync_ResponsesStreamWithoutTerminalEvent_IsAnError()
        {
            const string input = "data: {\"type\":\"response.output_text.delta\",\"delta\":\"half\"}\n" +
                                 "data: {\"type\":\"response.output_item.added\",\"output_index\":1,\"item\":{\"id\":\"fc_1\",\"type\":\"function_call\",\"call_id\":\"call_a\",\"name\":\"find_files\",\"arguments\":\"\"}}\n" +
                                 "data: {\"type\":\"response.function_call_arguments.delta\",\"output_index\":1,\"delta\":\"{}\"}\n";

            var result = await ProcessAsync(input, new ResponsesSseParser("source")).ConfigureAwait(false);

            Assert.That(result.StopReason, Is.EqualTo(StreamStopReason.Error));
            Assert.That(result.ErrorMessage, Is.EqualTo("The response stream ended before the model finished."));
            Assert.That(result.FinishReason, Is.Null);
        }

        [TestCase("server_error", "api_error", "The provider reported an error: server_error")]
        [TestCase("", "api_error", "The provider reported an error: api_error")]
        [TestCase(null, null, "The provider reported an error without a description.")]
        public async Task ProcessStreamAsync_ErrorWithoutMessageAfterToolCall_ReturnsErrorWithText(string code, string type, string expected)
        {
            var parser = new StubParser(
                false,
                new ToolCallMetadataChunk(0, "c1", "find", "{}"),
                new ErrorStreamChunk(null, type, code));

            var result = await ProcessAsync("x\n", parser).ConfigureAwait(false);

            Assert.That(result.StopReason, Is.EqualTo(StreamStopReason.Error));
            Assert.That(result.ErrorMessage, Is.EqualTo(expected));
        }

        [Test]
        public async Task ProcessStreamAsync_RequiresCompletionCancelled_ReturnsCancelled()
        {
            var settings = new Mock<ISettingsManager>();
            settings.Setup(s => s.Current).Returns(new AppSettings { StreamInactivityTimeoutSeconds = 0 });
            var processor = new StreamProcessor(Mock.Of<ITokenSpeedCalculator>(), settings.Object);

            using (var stream = new BlockingReadStream())
            using (var cts = new CancellationTokenSource())
            {
                cts.CancelAfter(50);

                var result = await processor.ProcessStreamAsync(stream, new StubParser(true), cts.Token, null, 1).ConfigureAwait(false);

                Assert.That(result.StopReason, Is.EqualTo(StreamStopReason.Cancelled));
                Assert.That(result.ErrorMessage, Is.Null);
            }
        }

        [Test]
        public void ProcessStreamAsync_NullParser_Throws()
        {
            var settings = new Mock<ISettingsManager>();
            settings.Setup(s => s.Current).Returns(new AppSettings());
            var processor = new StreamProcessor(Mock.Of<ITokenSpeedCalculator>(), settings.Object);

            using (var stream = new MemoryStream())
            {
                Assert.That(
                    async () => await processor.ProcessStreamAsync(stream, null, CancellationToken.None, null, 1),
                    Throws.ArgumentNullException);
            }
        }
    }
}
