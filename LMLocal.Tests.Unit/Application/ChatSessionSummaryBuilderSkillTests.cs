using System;
using System.Collections.Generic;
using System.Globalization;
using LMLocal.Application.Chat;
using LMLocal.Core.Models;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Application
{
    /// <summary>The card of a session shows what the user typed, not the skill text the model received.</summary>
    [TestFixture]
    public class ChatSessionSummaryBuilderSkillTests
    {
        [Test]
        public void BuildOne_SkillMessage_UsesTheTypedText()
        {
            var entry = new ChatLogEntry
            {
                Message = new ChatMessage(
                    "user",
                    "Skill \"ui-design\" (folder: C:\\repo\\.lmlocal\\skills\\ui-design)\n\nHow UI is built here\n\nmake the dialog")
                {
                    DisplayText = "/ui-design make the dialog"
                },
                TimestampUtc = ParseTimestamp("2026-01-01T10:00:00Z")
            };

            var log = new ChatSessionLog { SessionId = "session-1", Entries = new List<ChatLogEntry> { entry } };

            var card = ChatSessionSummaryBuilder.BuildOne(log);

            Assert.That(card, Is.Not.Null);
            Assert.That(card.Prompt, Does.Contain("make the dialog"));
            Assert.That(card.Prompt, Does.Not.Contain("How UI is built here"));
        }

        private static DateTime ParseTimestamp(string iso8601)
        {
            if (string.IsNullOrEmpty(iso8601)) return DateTime.MinValue;

            return DateTime.Parse(iso8601, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind).ToUniversalTime();
        }
    }
}
