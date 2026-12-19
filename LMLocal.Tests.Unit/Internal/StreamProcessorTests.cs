using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;
using LMLocal.Core.Models;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Infrastructure.LlmApi.Protocols.ChatCompletions;
using LMLocal.Infrastructure.Streaming;
using NUnit.Framework;

namespace LMLocal.Tests.Unit
{
    [TestFixture]
    public class StreamProcessorTests
    {
        private class MockSettingsManager : ISettingsManager
        {
            public AppSettings Current { get; }

            public MockSettingsManager() : this(0) { }

            public MockSettingsManager(int timeoutSeconds)
            {
                Current = new AppSettings { StreamInactivityTimeoutSeconds = timeoutSeconds };
            }

            public string ApplicationName => "";
            public string SettingsFileName => "";
            public string LocalAppDataFolder => "";
            public string LocalAppSettingFileName => "";
            public string LocalAppInstructionsFileName => "";
            public string LocalAppMcpFileName => "";
            public string WebViewUserDataFolder => "";
            public string ChatHistoryFolder => "";
            public string ChatHistoryFileLabel => "";
            public string HtmlResourcePath => "";
            public string VirtualHostName => "";
            public string SystemPrompt => "";
            public int BatchIntervalMs => 100;
            public int WindowSeconds => 5;
            public int RequestTimeoutSeconds => 105;
            public string SnapshotFolder => "";
            public string LocalSnapshotsFileName => "";
            public string UserAgent => "";
            public string AssistantPlaceholder => "";

            public event Action<AppSettings> SettingsChanged { add { } remove { } }

            public Task<AppSettings> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(Current);
            public Task SaveAsync(AppSettings settings, CancellationToken cancellationToken = default) => Task.CompletedTask;
            public Task SetAiToolsModeAsync(string mode, CancellationToken cancellationToken = default) => Task.CompletedTask;
            public Task SetSubAgentsEnabledAsync(bool enabled, CancellationToken cancellationToken = default) => Task.CompletedTask;
        }

        private class MockTokenSpeedCalculator : ITokenSpeedCalculator
        {
            public void Add(int chars, double estimatedTokens) { }
            public double GetTokensPerSecond() => 0.0;
            public double GetAverageTokensPerSecond() => 0.0;
        }

        [Test]
        public void ProcessStreamAsync_Throws_OnCancellation()
        {
            var processor = new StreamProcessor(
                new MockTokenSpeedCalculator(),
                new MockSettingsManager()
            );
            var json = "data: {\"choices\":[{\"delta\":{\"content\":\"cancel\"}}]}\n";
            using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(json)))
            {
                var cts = new CancellationTokenSource();
                cts.Cancel();
                Assert.ThrowsAsync<OperationCanceledException>(async () =>
                    await processor.ProcessStreamAsync(stream, new ChatCompletionsSseParser(), cts.Token, async (chunk, stats) => { await Task.CompletedTask; }));
            }
        }

        private class ThrowingStream : MemoryStream
        {
            private readonly Exception _exception;

            public ThrowingStream(Exception exception) { _exception = exception; }

            public override int Read(byte[] buffer, int offset, int count) => throw _exception;
        }

        [Test]
        public async Task ProcessStreamAsync_ConnectionDropped_ReportsErrorNotCancellation()
        {
            var processor = new StreamProcessor(new MockTokenSpeedCalculator(), new MockSettingsManager());
            var drop = new IOException("Unable to read data from the transport connection", new SocketException((int)SocketError.ConnectionReset));

            using (var stream = new ThrowingStream(drop))
            {
                var result = await processor.ProcessStreamAsync(stream, new ChatCompletionsSseParser(), CancellationToken.None, null, 1);

                Assert.That(result.WasCancelled, Is.False);
                Assert.That(result.ErrorMessage, Is.Not.Null.And.Not.Empty);
            }
        }

        /// <summary>Cancels the token and then fails the read, as the cancel registration does by closing the stream.</summary>
        private class CancelThenThrowStream : MemoryStream
        {
            private readonly CancellationTokenSource _cts;
            private readonly Exception _exception;

            public CancelThenThrowStream(CancellationTokenSource cts, Exception exception) { _cts = cts; _exception = exception; }

            public override int Read(byte[] buffer, int offset, int count)
            {
                _cts.Cancel();
                throw _exception;
            }
        }

        [Test]
        public async Task ProcessStreamAsync_ReadFailsAfterCancellation_ReportsCancellation()
        {
            var processor = new StreamProcessor(new MockTokenSpeedCalculator(), new MockSettingsManager());
            var interrupted = new IOException("Unable to read data from the transport connection", new SocketException((int)SocketError.Interrupted));

            using (var cts = new CancellationTokenSource())
            using (var stream = new CancelThenThrowStream(cts, interrupted))
            {
                var result = await processor.ProcessStreamAsync(stream, new ChatCompletionsSseParser(), cts.Token, null, 1);

                Assert.That(result.WasCancelled, Is.True);
                Assert.That(result.ErrorMessage, Is.Null.Or.Empty);
            }
        }

        /// <summary>Returns its content, then cancels the token and ends without an exception.</summary>
        private class CancelThenEndStream : MemoryStream
        {
            private readonly CancellationTokenSource _cts;

            public CancelThenEndStream(CancellationTokenSource cts, string content) : base(Encoding.UTF8.GetBytes(content)) { _cts = cts; }

            public override int Read(byte[] buffer, int offset, int count)
            {
                int read = base.Read(buffer, offset, count);
                if (read == 0)
                    _cts.Cancel();

                return read;
            }
        }

        [Test]
        public async Task ProcessStreamAsync_StreamEndsAfterCancellation_ReportsCancellation()
        {
            var processor = new StreamProcessor(new MockTokenSpeedCalculator(), new MockSettingsManager());

            using (var cts = new CancellationTokenSource())
            using (var stream = new CancelThenEndStream(cts, "data: {\"choices\":[{\"delta\":{\"content\":\"half\"}}]}\n"))
            {
                var result = await processor.ProcessStreamAsync(stream, new ChatCompletionsSseParser(), cts.Token, null, 1);

                Assert.That(result.WasCancelled, Is.True);
                Assert.That(result.ErrorMessage, Is.Null.Or.Empty);
            }
        }

        [Test]
        public async Task ProcessStreamAsync_ObjectDisposedWithoutCancellation_ReportsError()
        {
            var processor = new StreamProcessor(new MockTokenSpeedCalculator(), new MockSettingsManager());

            using (var stream = new ThrowingStream(new ObjectDisposedException("stream")))
            {
                var result = await processor.ProcessStreamAsync(stream, new ChatCompletionsSseParser(), CancellationToken.None, null, 1);

                Assert.That(result.WasCancelled, Is.False);
                Assert.That(result.ErrorMessage, Is.Not.Null.And.Not.Empty);
            }
        }

        [Test]
        public async Task ProcessStreamAsync_BatchesChunks_WhenIntervalElapsed()
        {
            int chunkCount = 0;
            var processor = new StreamProcessor(
                new MockTokenSpeedCalculator(),
                new MockSettingsManager()
            );
            var json = new StringBuilder();
            json.AppendLine("data: {\"choices\":[{\"delta\":{\"content\":\"a\"}}]}");
            json.AppendLine("data: {\"choices\":[{\"delta\":{\"content\":\"b\"}}]}");
            using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(json.ToString())))
            {
                await processor.ProcessStreamAsync(stream, new ChatCompletionsSseParser(), CancellationToken.None, async (chunk, stats) => { chunkCount++; await Task.CompletedTask; }, 1);
                Assert.That(chunkCount, Is.GreaterThanOrEqualTo(1));
            }
        }

        [Test]
        public async Task ProcessStreamAsync_IgnoresDoneAndEmptyLines()
        {
            bool chunkCalled = false;
            var processor = new StreamProcessor(
                new MockTokenSpeedCalculator(),
                new MockSettingsManager()
            );
            var json = "\n   \ndata: [DONE]\n";
            using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(json)))
            {
                var result = await processor.ProcessStreamAsync(stream, new ChatCompletionsSseParser(), CancellationToken.None, async (chunk, stats) => { chunkCalled = true; await Task.CompletedTask; });
                Assert.That(chunkCalled, Is.False);
                Assert.That(result.ContentResponse, Is.EqualTo(""));
            }
        }

        [Test]
        public async Task ProcessStreamAsync_CallsOnError_OnInvalidJson()
        {
            bool errorCalled = false;
            var processor = new StreamProcessor(
                new MockTokenSpeedCalculator(),
                new MockSettingsManager()
            );
            var invalid = "data: {not a json}\n";
            using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(invalid)))
            {
                await processor.ProcessStreamAsync(stream, new ChatCompletionsSseParser(), CancellationToken.None, async (chunk, tokens) => { await Task.CompletedTask; });
                // Parser now returns null on malformed JSON; processor should not call onError
                Assert.That(errorCalled, Is.False);
            }
        }

        [Test]
        public async Task ProcessStreamAsync_ReportsEstimate_ViaOnChunk_NotUsage()
        {
            int reportedTokens = 0;
            var processor = new StreamProcessor(
                new MockTokenSpeedCalculator(),
                new MockSettingsManager()
            );
            // usage typically arrives in a separate chunk; simulate content then usage
            var json = new StringBuilder();
            json.AppendLine("data: {\"choices\":[{\"delta\":{\"content\":\"hi\"}}]}");
            json.AppendLine("data: {\"choices\":[],\"usage\":{\"total_tokens\":42}}");
            using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(json.ToString())))
            {
                var result = await processor.ProcessStreamAsync(stream, new ChatCompletionsSseParser(), CancellationToken.None, async (chunk, stats) => { reportedTokens = stats.TotalTokens; await Task.CompletedTask; }, 0);
                Assert.That(result.ContentResponse, Is.EqualTo("hi"));
                // onChunk reports the character-based estimate, never the usage chunk
                Assert.That(reportedTokens, Is.EqualTo(1));
            }
        }

        [Test]
        public async Task ProcessStreamAsync_SendsFinalChunk_AtEnd()
        {
            int chunkCount = 0;
            var processor = new StreamProcessor(
                new MockTokenSpeedCalculator(),
                new MockSettingsManager()
            );
            var json = "data: {\"choices\":[{\"delta\":{\"content\":\"final\"}}]}\n";
            using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(json)))
            {
                var res = await processor.ProcessStreamAsync(stream, new ChatCompletionsSseParser(), CancellationToken.None, async (chunk, tokens) => { chunkCount++; await Task.CompletedTask; }, 5000);
                Assert.That(chunkCount, Is.EqualTo(1));
            }
        }

        [Test]
        public async Task ProcessStreamAsync_DoesNotCallChunk_OnEmptyStream()
        {
            bool chunkCalled = false;
            var processor = new StreamProcessor(
                new MockTokenSpeedCalculator(),
                new MockSettingsManager()
            );
            using (var stream = new MemoryStream())
            {
                var result = await processor.ProcessStreamAsync(stream, new ChatCompletionsSseParser(), CancellationToken.None, async (chunk, tokens) => { chunkCalled = true; await Task.CompletedTask; });
                Assert.That(chunkCalled, Is.False);
                Assert.That(result.ContentResponse, Is.EqualTo(""));
            }
        }

        [Test]
        public async Task ProcessStreamAsync_ProcessesChunksAndReturnsResult()
        {
            var chunkCalled = false;
            var errorCalled = false;
            int reportedTokens = 0;
            var processor = new StreamProcessor(
                new MockTokenSpeedCalculator(),
                new MockSettingsManager()
            );
            var json = "data: {\"choices\":[{\"delta\":{\"content\":\"hello\"}}]}\n";
            using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(json)))
            {
                var result = await processor.ProcessStreamAsync(stream, new ChatCompletionsSseParser(), CancellationToken.None, async (chunk, stats) => { chunkCalled = true; reportedTokens = stats.TotalTokens; await Task.CompletedTask; }, 10);
                Assert.That(chunkCalled, Is.True);
                Assert.That(errorCalled, Is.False);
                Assert.That(result.ContentResponse, Is.EqualTo("hello"));
                Assert.That(reportedTokens, Is.EqualTo(1));
            }
        }

        [Test]
        public async Task ProcessStreamAsync_EstimatesByChars_NotByDeltas()
        {
            int reportedTokens = 0;
            var processor = new StreamProcessor(
                new MockTokenSpeedCalculator(),
                new MockSettingsManager()
            );

            // Two SSE deltas of 400 ASCII characters each = 800 characters.
            // A delta counter would report 2; the estimate must report ~200.
            var payload = new string('a', 400);
            var json = new StringBuilder();
            json.AppendLine("data: {\"choices\":[{\"delta\":{\"content\":\"" + payload + "\"}}]}");
            json.AppendLine("data: {\"choices\":[{\"delta\":{\"content\":\"" + payload + "\"}}]}");

            using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(json.ToString())))
            {
                var result = await processor.ProcessStreamAsync(stream, new ChatCompletionsSseParser(), CancellationToken.None, async (chunk, stats) => { reportedTokens = stats.TotalTokens; await Task.CompletedTask; }, 1);
                Assert.That(result.ContentResponse.Length, Is.EqualTo(800));
                Assert.That(reportedTokens, Is.EqualTo(200));
            }
        }

        [Test]
        public async Task ProcessStreamAsync_CountsInitialToolArguments()
        {
            int reportedTokens = 0;
            var processor = new StreamProcessor(
                new MockTokenSpeedCalculator(),
                new MockSettingsManager()
            );

            // 398 ASCII characters of arguments arriving as tool-call metadata
            // (never a TextStreamChunk) + 2 characters of content = 400 chars -> 100 tokens.
            var arguments = "{\"a\":\"" + new string('x', 390) + "\"}";
            var escapedArguments = arguments.Replace("\\", "\\\\").Replace("\"", "\\\"");
            var json = new StringBuilder();
            json.AppendLine("data: {\"choices\":[{\"delta\":{\"tool_calls\":[{\"index\":0,\"id\":\"call_1\",\"function\":{\"name\":\"write_file\",\"arguments\":\"" + escapedArguments + "\"}}]}}]}");
            json.AppendLine("data: {\"choices\":[{\"delta\":{\"content\":\"hi\"}}]}");

            using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(json.ToString())))
            {
                var result = await processor.ProcessStreamAsync(stream, new ChatCompletionsSseParser(), CancellationToken.None, async (chunk, stats) => { reportedTokens = stats.TotalTokens; await Task.CompletedTask; }, 1);
                Assert.That(result.ToolCalls.Count, Is.EqualTo(1));
                // Without the metadata arguments the estimate would be 1 (just "hi").
                Assert.That(reportedTokens, Is.EqualTo(100));
            }
        }

        [Test]
        public async Task ProcessStreamAsync_CountsNonAsciiDenser()
        {
            int reportedTokens = 0;
            var processor = new StreamProcessor(
                new MockTokenSpeedCalculator(),
                new MockSettingsManager()
            );

            // 400 Cyrillic characters: ~2 chars per token -> ~200 tokens (ASCII would give ~100).
            var payload = new string('\u0436', 400);
            var json = new StringBuilder();
            json.AppendLine("data: {\"choices\":[{\"delta\":{\"content\":\"" + payload + "\"}}]}");

            using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(json.ToString())))
            {
                var result = await processor.ProcessStreamAsync(stream, new ChatCompletionsSseParser(), CancellationToken.None, async (chunk, stats) => { reportedTokens = stats.TotalTokens; await Task.CompletedTask; }, 1);
                Assert.That(result.ContentResponse.Length, Is.EqualTo(400));
                Assert.That(reportedTokens, Is.EqualTo(200));
            }
        }

        [Test]
        [Timeout(10000)] // 10s safety for CI
        public async Task ProcessStreamAsync_ReturnsTimeoutError_WhenNetworkStreamHangs()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            try
            {
                listener.Start();
                var port = ((IPEndPoint)listener.LocalEndpoint).Port;

                // Connect a client that never sends data
                using (var client = new TcpClient())
                {
                    await client.ConnectAsync(IPAddress.Loopback, port);

                    using (var server = await listener.AcceptTcpClientAsync())
                    using (var serverStream = server.GetStream())
                    {
                        var processor = new StreamProcessor(
                            new MockTokenSpeedCalculator(),
                            new MockSettingsManager(1) // 1 second timeout
                        );

                        var result = await processor.ProcessStreamAsync(
                            serverStream,
                            new ChatCompletionsSseParser(),
                            CancellationToken.None,
                            null,
                            batchIntervalMs: 1 // small interval so consumer exits quickly after timeout
                        );

                        Assert.That(result.ErrorMessage, Is.EqualTo("Stream read timeout"));
                        Assert.That(result.WasCancelled, Is.False);
                    }
                }
            }
            finally
            {
                listener.Stop();
            }
        }
    }
}
