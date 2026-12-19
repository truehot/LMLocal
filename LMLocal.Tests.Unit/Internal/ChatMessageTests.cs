using System;
using System.Collections.Generic;
using LMLocal.Core.Models;
using NUnit.Framework;

namespace LMLocal.Tests.Unit
{
    [TestFixture]
    public class ChatMessageTests
    {
        [Test]
        public void CopyWith_CopiesEveryFieldExceptProviderState()
        {
            var replacementCalls = new List<ChatToolCall>
            {
                new ChatToolCall { Id = "c2", Name = "g", Arguments = "{}" }
            };
            var timestamp = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
            var original = new ChatMessage("assistant", "old", "tool-call-id")
            {
                ToolCalls = new List<ChatToolCall> { new ChatToolCall { Id = "c1", Name = "f", Arguments = "{}" } },
                ModelId = "model",
                Timestamp = timestamp,
                DisplayText = "display",
                SkillName = "skill",
                ReasoningContent = "reasoning",
                ProviderState = new ProviderState("source", "[]")
            };

            var copy = original.CopyWith("new", replacementCalls);

            Assert.That(copy.Role, Is.EqualTo("assistant"));
            Assert.That(copy.Content, Is.EqualTo("new"));
            Assert.That(copy.ToolCallId, Is.EqualTo("tool-call-id"));
            Assert.That(copy.ToolCalls, Is.SameAs(replacementCalls));
            Assert.That(copy.ModelId, Is.EqualTo("model"));
            Assert.That(copy.Timestamp, Is.EqualTo(timestamp));
            Assert.That(copy.DisplayText, Is.EqualTo("display"));
            Assert.That(copy.SkillName, Is.EqualTo("skill"));
            Assert.That(copy.ReasoningContent, Is.EqualTo("reasoning"));
            Assert.That(copy.ProviderState, Is.Null);
            Assert.That(original.ProviderState, Is.Not.Null, "the source message keeps its provider state");
        }
    }
}
