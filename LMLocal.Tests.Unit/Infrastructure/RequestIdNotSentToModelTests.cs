using System;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.LlmApi.Protocols;
using LMLocal.Infrastructure.LlmApi.Protocols.AnthropicMessages;
using LMLocal.Infrastructure.LlmApi.Protocols.ChatCompletions;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure
{
    /// <summary>
    /// The request id and the typed text of a message are history bookkeeping only: a protocol body carries neither of them.
    /// </summary>
    [TestFixture]
    public class RequestIdNotSentToModelTests
    {
        private const string RequestId = "request-7f3a";

        private static string BodyOf(IChatProtocol protocol)
        {
            var user = new ChatMessage("user", "hello")
            {
                RequestId = RequestId,
                DisplayText = "hello",
                Timestamp = new DateTime(2026, 1, 1)
            };

            var call = new ChatCall
            {
                Messages = new MessageContext(new[] { new ChatMessage("system", "sys"), user }),
                Model = new ModelContext("m"),
                StateSource = "source"
            };

            return protocol.BuildBody(call).Json;
        }

        [Test]
        public void ChatCompletions_DoesNotCarryTheRequestId()
        {
            string body = BodyOf(new ChatCompletionsProtocol());

            Assert.That(body, Does.Contain("hello"));
            Assert.That(body, Does.Not.Contain(RequestId));
        }

        [Test]
        public void Messages_DoesNotCarryTheRequestId()
        {
            string body = BodyOf(new MessagesProtocol());

            Assert.That(body, Does.Contain("hello"));
            Assert.That(body, Does.Not.Contain(RequestId));
        }
    }
}
