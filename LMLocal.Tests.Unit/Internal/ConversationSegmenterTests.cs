using System.Collections.Generic;
using LMLocal.Application.Chat;
using LMLocal.Core.Common;
using LMLocal.Core.Models;
using NUnit.Framework;

namespace LMLocal.Tests.Unit
{
    /// <summary>
    /// Covers where an end-of-session summary may cut the history: only at a real user prompt, never inside a tool round.
    /// </summary>
    [TestFixture]
    public class ConversationSegmenterTests
    {
        private static ChatMessage User(string text = "prompt")
        {
            return new ChatMessage("user", text);
        }

        private static ChatMessage Assistant(string text = "answer")
        {
            return new ChatMessage("assistant", text);
        }

        [Test]
        public void FindSummaryCut_ToolAtTheBoundary_CutsAtTheNextUser()
        {
            var messages = new List<ChatMessage>
            {
                User(), Assistant(), Assistant(), Assistant(),
                new ChatMessage("tool", "body", "c1"),
                Assistant(), User("next"), Assistant(), Assistant(), Assistant()
            };

            int cut = ConversationSegmenter.FindSummaryCut(messages, 4, _ => true);

            Assert.That(cut, Is.EqualTo(6));
        }

        [Test]
        public void FindSummaryCut_RemainderDoesNotFit_CutsAtTheNextUser()
        {
            var messages = new List<ChatMessage>
            {
                User(), Assistant(), User("second"), Assistant(), User("third"), Assistant()
            };

            int cut = ConversationSegmenter.FindSummaryCut(messages, 2, index => index >= 4);

            Assert.That(cut, Is.EqualTo(4));
        }

        [Test]
        public void FindSummaryCut_NoUserAfterTheBoundary_FallsBackToTheLastUser()
        {
            var messages = new List<ChatMessage>
            {
                User("first"), Assistant(), User("second"), Assistant(), Assistant()
            };

            int cut = ConversationSegmenter.FindSummaryCut(messages, 3, _ => true);

            Assert.That(cut, Is.EqualTo(2));
        }

        [TestCase(ChatMessagePlaceholders.ForcedSummaryUser)]
        [TestCase(ChatMessagePlaceholders.SummaryRequest)]
        public void FindSummaryCut_ServiceText_IsSkipped(string serviceText)
        {
            var messages = new List<ChatMessage>
            {
                User("first"), Assistant(), User(serviceText), Assistant(), User("real"), Assistant()
            };

            int cut = ConversationSegmenter.FindSummaryCut(messages, 2, _ => true);

            Assert.That(cut, Is.EqualTo(4));
        }

        [Test]
        public void FindSummaryCut_OnlyUserIsTheFirstMessage_ReturnsMinusOne()
        {
            var messages = new List<ChatMessage> { User("only"), Assistant(), Assistant() };

            int cut = ConversationSegmenter.FindSummaryCut(messages, 1, _ => true);

            Assert.That(cut, Is.EqualTo(-1));
        }
    }
}
