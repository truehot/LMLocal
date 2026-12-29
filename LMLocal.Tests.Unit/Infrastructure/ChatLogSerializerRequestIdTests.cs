using System;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.Persistence;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure
{
    /// <summary>
    /// The chat log keeps the id of the request on its user message, so a chat loaded after a restart still knows which
    /// request changed the files; a message written by an earlier version simply has no id.
    /// </summary>
    [TestFixture]
    public class ChatLogSerializerRequestIdTests
    {
        [Test]
        public void BuildMessageLine_WithRequestId_WritesIt_AndParseReadsItBack()
        {
            var message = new ChatMessage("user", "hello") { RequestId = "request-1" };

            string line = ChatLogSerializer.BuildMessageLine(message, "session", new DateTime(2026, 1, 1));

            Assert.That(line, Does.Contain("\"request_id\":\"request-1\""));

            var parsed = ChatLogSerializer.ParseChatMessage(ChatLogSerializer.ParseLine(line));

            Assert.That(parsed.RequestId, Is.EqualTo("request-1"));
            Assert.That(parsed.Content, Is.EqualTo("hello"));
        }

        [Test]
        public void BuildMessageLine_WithoutRequestId_WritesNoField()
        {
            var message = new ChatMessage("assistant", "answer");

            string line = ChatLogSerializer.BuildMessageLine(message, "session", new DateTime(2026, 1, 1));

            Assert.That(line, Does.Not.Contain("request_id"));
        }

        [Test]
        public void ParseChatMessage_LineOfAnEarlierVersion_HasNoRequestId()
        {
            var obj = ChatLogSerializer.ParseLine("{\"type\":\"message\",\"role\":\"user\",\"content\":\"hello\"}");

            var parsed = ChatLogSerializer.ParseChatMessage(obj);

            Assert.That(parsed.RequestId, Is.Null);
            Assert.That(parsed.Content, Is.EqualTo("hello"));
        }
    }
}
