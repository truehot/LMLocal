using System;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.Persistence;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure
{
    /// <summary>The typed text and the skill name survive a write and a read of the chat log.</summary>
    [TestFixture]
    public class ChatLogSerializerSkillFieldsTests
    {
        [Test]
        public void BuildMessageLine_SkillMessage_WritesBothFields()
        {
            var message = new ChatMessage("user", "skill text")
            {
                DisplayText = "/ui-design make the dialog",
                SkillName = "ui-design"
            };

            string line = ChatLogSerializer.BuildMessageLine(message, "session-1", DateTime.UtcNow);

            Assert.That(line, Does.Contain("\"display_text\""));
            Assert.That(line, Does.Contain("\"skill_name\""));

            var parsed = ChatLogSerializer.ParseChatMessage(ChatLogSerializer.ParseLine(line));

            Assert.That(parsed.DisplayText, Is.EqualTo("/ui-design make the dialog"));
            Assert.That(parsed.SkillName, Is.EqualTo("ui-design"));
            Assert.That(parsed.Content, Is.EqualTo("skill text"));
        }

        [Test]
        public void BuildMessageLine_PlainMessage_WritesNeitherField()
        {
            var message = new ChatMessage("user", "hello");

            string line = ChatLogSerializer.BuildMessageLine(message, "session-1", DateTime.UtcNow);

            Assert.That(line, Does.Not.Contain("display_text"));
            Assert.That(line, Does.Not.Contain("skill_name"));
        }

        [Test]
        public void ParseChatMessage_OldRecordWithoutTheFields_ReadsAsNull()
        {
            const string line = "{\"type\":\"message\",\"session_id\":\"s\",\"role\":\"user\",\"content\":\"hello\"}";

            var parsed = ChatLogSerializer.ParseChatMessage(ChatLogSerializer.ParseLine(line));

            Assert.That(parsed, Is.Not.Null);
            Assert.That(parsed.Content, Is.EqualTo("hello"));
            Assert.That(parsed.DisplayText, Is.Null);
            Assert.That(parsed.SkillName, Is.Null);
        }
    }
}
