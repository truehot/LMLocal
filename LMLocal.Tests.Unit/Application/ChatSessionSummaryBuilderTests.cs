using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using LMLocal.Application.Chat;
using LMLocal.Core.Common;
using LMLocal.Core.Models;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Application
{
    /// <summary>
    /// Rules that turn one parsed chat log into a card of the chat history dialog — prompt, activity timestamp, message
    /// count, models and solution — and the order the cards are shown in. No file system is involved.
    /// </summary>
    [TestFixture]
    public class ChatSessionSummaryBuilderTests
    {
        private const string SessionId = "session-1";

        private static ChatLogEntry Entry(string role, string content, string timestamp, string modelId = null)
        {
            return new ChatLogEntry
            {
                Message = new ChatMessage(role, content) { ModelId = modelId },
                TimestampUtc = ParseTimestamp(timestamp)
            };
        }


        private static DateTime ParseTimestamp(string iso8601)
        {
            if (string.IsNullOrEmpty(iso8601)) return DateTime.MinValue;

            return DateTime.Parse(iso8601, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind).ToUniversalTime();
        }

        private static ChatSessionSummary Card(string sessionId, string activity)
        {
            return new ChatSessionSummary { SessionId = sessionId, Timestamp = activity };
        }

        private static ChatSessionLog Log(string sessionId, params ChatLogEntry[] entries)
        {
            return new ChatSessionLog { SessionId = sessionId, Entries = entries.ToList() };
        }

        private static ChatSessionLog LogWithSolution(string sessionId, string solution, params ChatLogEntry[] entries)
        {
            return new ChatSessionLog
            {
                SessionId = sessionId,
                Info = new ChatSessionInfo { SessionId = sessionId, Solution = solution },
                Entries = entries.ToList()
            };
        }

        private static string PlanWithWords(string title, string words)
        {
            string plan = MarkdownCodeBlockFormatter.FormatFileAsMarkdown("# " + title + "\n\nbody", @"Docs\plan.md");

            return plan + "\n\n" + words;
        }

        private static ChatSessionSummary BuildSingle(params ChatLogEntry[] entries)
        {
            ChatSessionSummary summary = ChatSessionSummaryBuilder.BuildOne(Log(SessionId, entries));

            Assert.That(summary, Is.Not.Null);
            return summary;
        }

        [Test]
        public void Order_WithoutCards_ReturnsEmpty()
        {
            Assert.That(ChatSessionSummaryBuilder.Order(null), Is.Empty);
            Assert.That(ChatSessionSummaryBuilder.Order(new List<ChatSessionSummary>()), Is.Empty);
        }

        [Test]
        public void Order_WithNonPositiveLimit_ReturnsEmpty()
        {
            var cards = new List<ChatSessionSummary> { Card("s1", "2025-01-01T10:00:00Z") };

            Assert.That(ChatSessionSummaryBuilder.Order(cards, 0), Is.Empty);
            Assert.That(ChatSessionSummaryBuilder.Order(cards, -1), Is.Empty);
        }

        [Test]
        public void BuildOne_LogWithoutEntries_IsSkipped()
        {
            Assert.That(ChatSessionSummaryBuilder.BuildOne(null), Is.Null);
            Assert.That(ChatSessionSummaryBuilder.BuildOne(new ChatSessionLog { SessionId = "empty", Entries = new List<ChatLogEntry>() }), Is.Null);
            Assert.That(ChatSessionSummaryBuilder.BuildOne(new ChatSessionLog { SessionId = "null" }), Is.Null);
        }

        [Test]
        public void BuildOne_Prompt_IsLastUserMessage()
        {
            var summary = BuildSingle(
                Entry("user", "first question", "2025-01-01T10:00:00Z"),
                Entry("assistant", "answer", "2025-01-01T10:00:01Z", "alpha"),
                Entry("user", "second question", "2025-01-01T10:00:02Z"));

            Assert.That(summary.Prompt, Is.EqualTo("second question"));
        }

        [Test]
        public void BuildOne_Prompt_IsTheLastUserMessage_AfterCompactionPair()
        {
            // A compaction starts the session with a service pair; the question typed afterwards is the last user
            // text, so the "last one wins" rule alone already gives the card its topic.
            var summary = BuildSingle(
                Entry("user", ChatMessagePlaceholders.SummaryRequest, "2025-01-01T10:00:00Z"),
                Entry("assistant", "Summary of the earlier part of this session: ...", "2025-01-01T10:00:01Z"),
                Entry("user", "real question", "2025-01-01T10:00:02Z"));

            Assert.That(summary.Prompt, Is.EqualTo("real question"));
        }

        [TestCase(ChatMessagePlaceholders.SummaryRequest)]
        [TestCase(ChatMessagePlaceholders.ForcedSummaryUser)]
        public void BuildOne_Prompt_SkipsTheServiceText_EvenWhenItIsTheLastUserMessage(string serviceText)
        {
            // Only an actual skip keeps the topic: here the last user line is a text the app wrote itself.
            var summary = BuildSingle(
                Entry("user", "real question", "2025-01-01T10:00:00Z"),
                Entry("assistant", "answer", "2025-01-01T10:00:01Z", "alpha"),
                Entry("user", serviceText, "2025-01-01T10:00:02Z"));

            Assert.That(summary.Prompt, Is.EqualTo("real question"));
        }

        [Test]
        public void BuildOne_Prompt_SkipsTheServiceText_SurroundedByWhitespace()
        {
            var summary = BuildSingle(
                Entry("user", "real question", "2025-01-01T10:00:00Z"),
                Entry("user", "  " + ChatMessagePlaceholders.SummaryRequest + "\n", "2025-01-01T10:00:02Z"));

            Assert.That(summary.Prompt, Is.EqualTo("real question"));
        }

        [TestCase(ChatMessagePlaceholders.SummaryRequest)]
        [TestCase(ChatMessagePlaceholders.ForcedSummaryUser)]
        public void BuildOne_Prompt_FallsBackToTheServiceText_WhenTheSessionHasNothingElse(string serviceText)
        {
            // A compacted session the user never wrote in: an empty title would be worse than the service text.
            var summary = BuildSingle(
                Entry("user", serviceText, "2025-01-01T10:00:00Z"),
                Entry("assistant", "summary body", "2025-01-01T10:00:01Z"));

            Assert.That(summary.Prompt, Is.EqualTo(serviceText));
        }

        [Test]
        public void BuildOne_Prompt_IgnoresWhitespaceOnlyUserLines()
        {
            var summary = BuildSingle(
                Entry("user", "real question", "2025-01-01T10:00:00Z"),
                Entry("user", "   ", "2025-01-01T10:00:02Z"));

            Assert.That(summary.Prompt, Is.EqualTo("real question"));
        }

        [Test]
        public void BuildOne_Prompt_IsTruncatedAboveTheNameLimit()
        {
            var summary = BuildSingle(Entry("user", new string('x', SessionNameBuilder.MaxNameLength + 1), "2025-01-01T10:00:00Z"));

            Assert.That(summary.Prompt.Length, Is.EqualTo(SessionNameBuilder.MaxNameLength + 3),
                "prompt must be cut to the name limit plus an ellipsis");
            Assert.That(summary.Prompt.EndsWith("..."), Is.True);
        }

        [TestCase(SessionNameBuilder.MaxNameLength - 1)]
        [TestCase(SessionNameBuilder.MaxNameLength)]
        public void BuildOne_PromptUpToTheLimit_IsNotTruncated(int length)
        {
            var summary = BuildSingle(Entry("user", new string('x', length), "2025-01-01T10:00:00Z"));

            Assert.That(summary.Prompt.Length, Is.EqualTo(length));
            Assert.That(summary.Prompt.EndsWith("..."), Is.False);
        }

        [Test]
        public void BuildOne_Prompt_LeadsWithTheTitleOfTheAttachedPlan()
        {
            var summary = BuildSingle(
                Entry("user", PlanWithWords("План вкладок", "посмотри план"), "2025-01-01T10:00:00Z"),
                Entry("assistant", "answer", "2025-01-01T10:00:01Z", "alpha"),
                Entry("user", "продолжи", "2025-01-01T10:00:02Z"));

            Assert.That(summary.Prompt, Is.EqualTo("План вкладок · продолжи"),
                "the title comes from the last attached document of the session, so a follow-up keeps its topic");
        }

        [Test]
        public void BuildOne_SessionWithoutUserMessage_HasEmptyPrompt()
        {
            var summary = BuildSingle(Entry("assistant", "no user before", "2025-01-01T10:00:00Z", "alpha"));

            Assert.That(summary.Prompt, Is.Empty);
        }

        [Test]
        public void BuildOne_MessageCount_CountsEveryEntry()
        {
            var summary = BuildSingle(
                Entry("user", "q", "2025-01-01T10:00:00Z"),
                Entry("assistant", null, "2025-01-01T10:00:01Z", "alpha"),
                Entry("tool", "result", "2025-01-01T10:00:02Z"),
                Entry("assistant", "a", "2025-01-01T10:00:03Z", "alpha"));

            Assert.That(summary.MessageCount, Is.EqualTo(4));
        }

        [Test]
        public void BuildOne_Models_AreDistinctAssistantIdsInChronologicalOrder()
        {
            var summary = BuildSingle(
                Entry("user", "q", "2025-01-01T10:00:00Z"),
                Entry("assistant", null, "2025-01-01T10:00:01Z", "alpha"),
                Entry("tool", "result", "2025-01-01T10:00:02Z"),
                Entry("assistant", "a", "2025-01-01T10:00:03Z", "alpha"),
                Entry("user", "follow up", "2025-01-01T10:00:04Z"),
                Entry("assistant", "a2", "2025-01-01T10:00:05Z", "beta"));

            Assert.That(summary.Models, Is.EqualTo(new[] { "alpha", "beta" }),
                "models must be unique, in order of first use, and must not come from user/tool lines");
        }

        [Test]
        public void BuildOne_Models_DoNotComeFromNonAssistantLines()
        {
            var summary = BuildSingle(
                Entry("user", "q", "2025-01-01T10:00:00Z", "user-model"),
                Entry("tool", "result", "2025-01-01T10:00:01Z", "tool-model"));

            Assert.That(summary.Models, Is.Empty);
        }

        [Test]
        public void BuildOne_Models_AreEmptyForLegacyLogsWithoutModelId()
        {
            var summary = BuildSingle(
                Entry("user", "q", "2025-01-01T10:00:00Z"),
                Entry("assistant", "a", "2025-01-01T10:00:01Z"));

            Assert.That(summary.Models, Is.Empty, "legacy logs carry no model field - nothing must be invented");
        }

        [Test]
        public void BuildOne_Models_SkipBlankIds()
        {
            var summary = BuildSingle(
                Entry("assistant", "a", "2025-01-01T10:00:00Z", "   "),
                Entry("assistant", "b", "2025-01-01T10:00:01Z", "alpha"));

            Assert.That(summary.Models, Is.EqualTo(new[] { "alpha" }));
        }

        [Test]
        public void BuildOne_Timestamp_IsTheLastActivityInRoundTripFormat()
        {
            var summary = BuildSingle(
                Entry("user", "q", "2025-01-01T10:00:00Z"),
                Entry("assistant", "a", "2025-01-01T11:30:00Z", "alpha"));

            Assert.That(ParseTimestamp(summary.Timestamp), Is.EqualTo(new DateTime(2025, 1, 1, 11, 30, 0, DateTimeKind.Utc)));
            Assert.That(summary.Timestamp, Does.EndWith("Z"), "the frontend parses the value with new Date()");
        }

        [Test]
        public void BuildOne_Timestamp_IsEmptyWhenTheLogCarriesNoTimestamp()
        {
            var summary = BuildSingle(Entry("user", "q", null));

            Assert.That(summary.Timestamp, Is.Empty);
        }

        [Test]
        public void Order_ByLastActivity_NewestFirst()
        {
            var cards = new List<ChatSessionSummary>
            {
                Card("older", "2025-01-01T09:00:00Z"),
                Card("newer", "2025-01-02T09:00:00Z"),
                Card("middle", "2025-01-01T20:00:00Z")
            };

            var ordered = ChatSessionSummaryBuilder.Order(cards);

            Assert.That(ordered.Select(summary => summary.SessionId), Is.EqualTo(new[] { "newer", "middle", "older" }));
        }

        [Test]
        public void Order_WithLimit_KeepsTheMostRecentlyActiveSessions()
        {
            var cards = new List<ChatSessionSummary>
            {
                Card("s1", "2025-01-01T10:00:00Z"),
                Card("s2", "2025-01-01T10:00:01Z"),
                Card("s3", "2025-01-01T10:00:02Z")
            };

            var ordered = ChatSessionSummaryBuilder.Order(cards, 2);

            Assert.That(ordered.Select(summary => summary.SessionId), Is.EqualTo(new[] { "s3", "s2" }));
        }

        [Test]
        public void Order_WithoutLimit_KeepsTheNumberOfSessionsTheListShows()
        {
            var cards = Enumerable.Range(0, ChatLogConstants.DefaultSessionListLimit + 5)
                .Select(index => Card($"s{index:D3}", new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddMinutes(index).ToString("o")))
                .ToList();

            var ordered = ChatSessionSummaryBuilder.Order(cards);

            Assert.That(ordered, Has.Count.EqualTo(ChatLogConstants.DefaultSessionListLimit));
            Assert.That(ordered.First().SessionId, Is.EqualTo($"s{ChatLogConstants.DefaultSessionListLimit + 4:D3}"), "the newest activity is kept");
        }

        [Test]
        public void BuildOne_NoSolutionInTheHeader_LeavesTheCardWithoutOne()
        {
            var summary = BuildSingle(Entry("user", "q", "2025-01-01T10:00:00Z"));

            Assert.That(summary.Solution, Is.Null);
        }

        [Test]
        public void BuildOne_SolutionFileInTheHeader_NamesTheCardAfterIt()
        {
            var summary = ChatSessionSummaryBuilder.BuildOne(
                LogWithSolution(SessionId, @"D:\Work\lmlocal\LMLocal.sln", Entry("user", "q", "2025-01-01T10:00:00Z")));

            Assert.That(summary, Is.Not.Null);
            Assert.That(summary.Solution.Name, Is.EqualTo("LMLocal"));
            Assert.That(summary.Solution.Path, Is.EqualTo(@"D:\Work\lmlocal\LMLocal.sln"),
                "the badge carries the file path its tooltip shows");
        }

        [Test]
        public void BuildOne_SolutionFolderInTheHeader_NamesTheCardAfterTheFolder()
        {
            var summary = ChatSessionSummaryBuilder.BuildOne(
                LogWithSolution(SessionId, @"D:\Work\lmlocal", Entry("user", "q", "2025-01-01T10:00:00Z")));

            Assert.That(summary, Is.Not.Null);
            Assert.That(summary.Solution.Name, Is.EqualTo("lmlocal"), "a folder opened without a .sln is the solution");
        }
    }
}
