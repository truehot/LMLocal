using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Core.Exceptions;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.HttpWrapper;
using LMLocal.Infrastructure.LlmApi;
using LMLocal.Infrastructure.Security;
using Moq;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure
{
    [TestFixture]
    public class LlmHttpSenderTests
    {
        private class EchoHandler : HttpMessageHandler
        {
            private readonly HttpResponseMessage _response;

            public EchoHandler(HttpResponseMessage response) { _response = response; }

            public HttpRequestMessage Captured { get; private set; }

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                Captured = request;
                return Task.FromResult(_response);
            }
        }

        private class TrackedResponse : HttpResponseMessage
        {
            public TrackedResponse(HttpStatusCode statusCode) : base(statusCode) { }

            public bool IsDisposed { get; private set; }

            protected override void Dispose(bool disposing)
            {
                IsDisposed = true;
                base.Dispose(disposing);
            }
        }

        private static ISettingsManager Settings(string userAgent = "LMLocal/1.0")
        {
            var mock = new Mock<ISettingsManager>();
            mock.Setup(s => s.UserAgent).Returns(userAgent);
            mock.Setup(s => s.Current).Returns(new AppSettings());
            return mock.Object;
        }

        [Test]
        public async Task SendAsync_AppliesUserAgentKeyAndProfileHeaders()
        {
            var handler = new EchoHandler(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") });
            var sender = new LlmHttpSender(new TestHttpClientWrapper(new HttpClient(handler)), Settings());
            var headers = new List<KeyValuePair<string, string>> { new KeyValuePair<string, string>("X-Profile", "p1") };

            using (var request = new HttpRequestMessage(HttpMethod.Get, "http://localhost:1234/v1/models"))
            using (await sender.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, "sk-1", headers, "Test", CancellationToken.None))
            {
                Assert.That(handler.Captured.Headers.UserAgent.ToString(), Is.EqualTo("LMLocal/1.0"));
                Assert.That(handler.Captured.Headers.Authorization.Scheme, Is.EqualTo("Bearer"));
                Assert.That(handler.Captured.Headers.Authorization.Parameter, Is.EqualTo("sk-1"));
                Assert.That(string.Join(",", handler.Captured.Headers.GetValues("X-Profile")), Is.EqualTo("p1"));
            }
        }

        [Test]
        public void SendAsync_ProtectedKey_ThrowsWithoutSending()
        {
            var mockWrapper = new Mock<IHttpClientWrapper>();
            var sender = new LlmHttpSender(mockWrapper.Object, Settings());

            var ex = Assert.ThrowsAsync<ApiException>(async () =>
            {
                using (var request = new HttpRequestMessage(HttpMethod.Get, "http://localhost:1234/v1/models"))
                    await sender.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ApiKeyProtection.ValuePrefix + "AAAA", null, "Test", CancellationToken.None);
            });

            Assert.That(ex.ErrorInfo.Message, Is.EqualTo(ApiKeyProtection.UnreadableKeyMessage));
            mockWrapper.Verify(w => w.SendAsync(It.IsAny<HttpRequestMessage>(), It.IsAny<HttpCompletionOption>(), It.IsAny<CancellationToken>()), Times.Never);
        }

        [Test]
        public void SendAsync_ErrorWithBody_ParsesMessageCodeAndRetryAfter()
        {
            var response = new HttpResponseMessage((HttpStatusCode)429) { Content = new StringContent("{\"error\":{\"message\":\"slow down\"}}", Encoding.UTF8, "application/json") };
            response.Headers.RetryAfter = new RetryConditionHeaderValue(new System.TimeSpan(0, 0, 7));
            var sender = new LlmHttpSender(new TestHttpClientWrapper(new HttpClient(new EchoHandler(response))), Settings());

            var ex = Assert.ThrowsAsync<ApiException>(async () =>
            {
                using (var request = new HttpRequestMessage(HttpMethod.Get, "http://localhost:1234/v1/models"))
                    await sender.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, null, null, "Test", CancellationToken.None);
            });

            Assert.That(ex.ErrorInfo.Message, Is.EqualTo("slow down"));
            Assert.That(ex.ErrorInfo.Code, Is.EqualTo(429));
            Assert.That(ex.ErrorInfo.RetryAfterSeconds, Is.EqualTo(7.0));
            Assert.That(ex.HttpStatusCode, Is.EqualTo(429));
        }

        [Test]
        public void SendAsync_ErrorWithoutBody_UsesEmptyResponseMessage()
        {
            var response = new HttpResponseMessage(HttpStatusCode.BadGateway) { Content = new StringContent(string.Empty) };
            var sender = new LlmHttpSender(new TestHttpClientWrapper(new HttpClient(new EchoHandler(response))), Settings());

            var ex = Assert.ThrowsAsync<ApiException>(async () =>
            {
                using (var request = new HttpRequestMessage(HttpMethod.Get, "http://localhost:1234/v1/models"))
                    await sender.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, null, null, "Test", CancellationToken.None);
            });

            Assert.That(ex.ErrorInfo.Message, Is.EqualTo("Empty response"));
            Assert.That(ex.ErrorInfo.Code, Is.EqualTo(502));
        }

        [TestCase(429)]
        [TestCase(502)]
        public void SendAsync_ErrorStatus_DisposesTheResponse(int statusCode)
        {
            var response = new TrackedResponse((HttpStatusCode)statusCode) { Content = new StringContent("{}") };
            var sender = new LlmHttpSender(new Mock<IHttpClientWrapper>().Object, Settings());

            Assert.ThrowsAsync<ApiException>(async () =>
            {
                using (var request = new HttpRequestMessage(HttpMethod.Get, "http://localhost:1234/v1/models"))
                    await sender.SendAsync((req, opt, ct) => Task.FromResult<HttpResponseMessage>(response), request, HttpCompletionOption.ResponseHeadersRead, null, null, "Test", CancellationToken.None);
            });

            Assert.That(response.IsDisposed, Is.True, "an open response keeps its connection and uses up the limit of the host");
        }

        [Test]
        public async Task SendAsync_Success_LeavesTheResponseOpen()
        {
            var response = new TrackedResponse(HttpStatusCode.OK) { Content = new StringContent("{}") };
            var sender = new LlmHttpSender(new Mock<IHttpClientWrapper>().Object, Settings());

            using (var request = new HttpRequestMessage(HttpMethod.Get, "http://localhost:1234/v1/models"))
            using (var result = await sender.SendAsync((req, opt, ct) => Task.FromResult<HttpResponseMessage>(response), request, HttpCompletionOption.ResponseHeadersRead, null, null, "Test", CancellationToken.None))
            {
                Assert.That(result, Is.SameAs(response));
                Assert.That(response.IsDisposed, Is.False);
            }
        }

        [Test]
        public async Task SendAndReadAsync_PassesCompletionOptionToTheClient()
        {
            HttpCompletionOption? captured = null;
            var sender = new LlmHttpSender(new Mock<IHttpClientWrapper>().Object, Settings());

            var text = await sender.SendAndReadAsync(
                (req, opt, ct) =>
                {
                    captured = opt;
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("ok") });
                },
                new HttpRequestMessage(HttpMethod.Get, "http://localhost:1234/v1/models"),
                HttpCompletionOption.ResponseContentRead,
                null,
                null,
                "Test",
                CancellationToken.None).ConfigureAwait(false);

            Assert.That(text, Is.EqualTo("ok"));
            Assert.That(captured, Is.EqualTo(HttpCompletionOption.ResponseContentRead));
        }

        private sealed class StalledBodyContent : HttpContent
        {
            private readonly TaskCompletionSource<bool> _stall = new TaskCompletionSource<bool>();

            public void Abort()
            {
                _stall.TrySetException(new IOException("The connection was closed."));
            }

            protected override Task SerializeToStreamAsync(Stream stream, TransportContext context)
            {
                return _stall.Task;
            }

            protected override bool TryComputeLength(out long length)
            {
                length = 0;
                return false;
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing) Abort();
                base.Dispose(disposing);
            }
        }

        private sealed class CompletingBodyContent : HttpContent
        {
            private readonly Action _onRead;

            public CompletingBodyContent(Action onRead)
            {
                _onRead = onRead;
            }

            protected override Task SerializeToStreamAsync(Stream stream, TransportContext context)
            {
                _onRead();
                var bytes = Encoding.UTF8.GetBytes("ok");
                return stream.WriteAsync(bytes, 0, bytes.Length);
            }

            protected override bool TryComputeLength(out long length)
            {
                length = 2;
                return true;
            }
        }

        [Test]
        public void SendAndReadAsync_CancelledWhileTheBodyIsRead_ThrowsOperationCanceledAndDisposesTheResponse()
        {
            var response = new TrackedResponse(HttpStatusCode.OK) { Content = new StalledBodyContent() };
            var sender = new LlmHttpSender(new Mock<IHttpClientWrapper>().Object, Settings());

            using (var cts = new CancellationTokenSource())
            using (var request = new HttpRequestMessage(HttpMethod.Post, "http://localhost:1234/v1/chat/completions"))
            {
                var read = sender.SendAndReadAsync(
                    (req, opt, ct) => Task.FromResult<HttpResponseMessage>(response),
                    request,
                    HttpCompletionOption.ResponseHeadersRead,
                    null,
                    null,
                    "Test",
                    cts.Token);

                cts.CancelAfter(100);

                Assert.ThrowsAsync<OperationCanceledException>(async () => await read.ConfigureAwait(false));
                Assert.That(response.IsDisposed, Is.True, "a cancelled read must release its connection");
            }
        }

        [Test]
        public void SendAsync_CancelledWhileTheErrorBodyIsRead_ThrowsOperationCanceledAndDisposesTheResponse()
        {
            var response = new TrackedResponse(HttpStatusCode.BadGateway) { Content = new StalledBodyContent() };
            var sender = new LlmHttpSender(new Mock<IHttpClientWrapper>().Object, Settings());

            using (var cts = new CancellationTokenSource())
            using (var request = new HttpRequestMessage(HttpMethod.Post, "http://localhost:1234/v1/chat/completions"))
            {
                var send = sender.SendAsync(
                    (req, opt, ct) => Task.FromResult<HttpResponseMessage>(response),
                    request,
                    HttpCompletionOption.ResponseHeadersRead,
                    null,
                    null,
                    "Test",
                    cts.Token);

                cts.CancelAfter(100);

                Assert.ThrowsAsync<OperationCanceledException>(async () => await send.ConfigureAwait(false));
                Assert.That(response.IsDisposed, Is.True, "a cancelled read must release its connection");
            }
        }

        [Test]
        public void SendAndReadAsync_ReadFailsWithoutCancellation_PropagatesTheOriginalError()
        {
            var content = new StalledBodyContent();
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
            var sender = new LlmHttpSender(new Mock<IHttpClientWrapper>().Object, Settings());

            using (var request = new HttpRequestMessage(HttpMethod.Post, "http://localhost:1234/v1/chat/completions"))
            {
                var read = sender.SendAndReadAsync(
                    (req, opt, ct) => Task.FromResult(response),
                    request,
                    HttpCompletionOption.ResponseHeadersRead,
                    null,
                    null,
                    "Test",
                    CancellationToken.None);

                content.Abort();

                Assert.ThrowsAsync<HttpRequestException>(async () => await read.ConfigureAwait(false));
            }
        }

        [Test]
        public void SendAndReadAsync_CancelledWhileTheBodyIsRead_DoesNotReturnTheCompletedBody()
        {
            var sender = new LlmHttpSender(new Mock<IHttpClientWrapper>().Object, Settings());

            using (var cts = new CancellationTokenSource())
            using (var request = new HttpRequestMessage(HttpMethod.Post, "http://localhost:1234/v1/chat/completions"))
            {
                var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new CompletingBodyContent(cts.Cancel) };

                var read = sender.SendAndReadAsync(
                    (req, opt, ct) => Task.FromResult(response),
                    request,
                    HttpCompletionOption.ResponseHeadersRead,
                    null,
                    null,
                    "Test",
                    cts.Token);

                Assert.ThrowsAsync<OperationCanceledException>(async () => await read.ConfigureAwait(false));
            }
        }
    }
}
