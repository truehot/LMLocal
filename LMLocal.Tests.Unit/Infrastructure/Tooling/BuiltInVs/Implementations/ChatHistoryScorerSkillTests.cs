using System;
using System.Collections.Generic;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Search.ChatHistory;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Tooling.BuiltInVs.Implementations
{
    /// <summary>The history search indexes what the user typed, not the skill text the model received.</summary>
    [TestFixture]
    public class ChatHistoryScorerSkillTests
    {
        private static readonly DateTime T0 = new DateTime(2024, 1, 1, 10, 0, 0, DateTimeKind.Utc);

        [Test]
        public void ProjectSession_SkillMessage_IndexesTheTypedText()
        {
            var entries = new List<ChatLogEntry>
            {
                new ChatLogEntry
                {
                    Message = new ChatMessage(
                        "user",
                        "Skill \"ui-design\" (folder: C:\\repo\\.lmlocal\\skills\\ui-design)\n\nHow UI is built here")
                    {
                        DisplayText = "/ui-design make the dialog"
                    },
                    TimestampUtc = T0
                },
                new ChatLogEntry
                {
                    Message = new ChatMessage("assistant", "done"),
                    TimestampUtc = T0.AddMinutes(1)
                }
            };

            var session = ChatHistoryScorer.ProjectSession("session-1", entries);

            Assert.That(session.Turns.Count, Is.EqualTo(1));
            Assert.That(session.Turns[0].Question, Is.EqualTo("/ui-design make the dialog"));
        }
    }
}
