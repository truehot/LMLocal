using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Search.ChatHistory;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Tooling.BuiltInVs.Implementations
{
    /// <summary>
    /// The shortened fields of one search result: a long question keeps its first and last line, a long answer keeps its
    /// headings with the lines under them.
    /// </summary>
    [TestFixture]
    public class ChatHistoryExcerptTests
    {
        // ---------------------------------------------------------------
        // Question.
        // ---------------------------------------------------------------

        [Test]
        public void Question_Short_IsKeptWhole()
        {
            Assert.That(ChatHistoryExcerpt.Question("посмотри план"), Is.EqualTo("посмотри план"));
        }

        [Test]
        public void Question_Empty_IsNull()
        {
            Assert.That(ChatHistoryExcerpt.Question(null), Is.Null);
            Assert.That(ChatHistoryExcerpt.Question("   "), Is.Null);
        }

        [Test]
        public void Question_Long_KeepsTheFirstAndTheLastLine()
        {
            string first = new string('a', 200);
            string last = new string('b', 200);
            string question = first + "\n" + new string('m', 100) + "\n" + last;

            string excerpt = ChatHistoryExcerpt.Question(question);

            Assert.That(excerpt, Is.EqualTo(new string('a', ChatHistoryExcerpt.MaxLineLength)
                + " … "
                + new string('b', ChatHistoryExcerpt.MaxLineLength) + "..."));
        }

        [Test]
        public void Question_LongInOneLine_KeepsItsFirstCharacters()
        {
            string question = new string('x', 500);

            Assert.That(ChatHistoryExcerpt.Question(question), Is.EqualTo(new string('x', ChatHistoryExcerpt.MaxLength) + "..."));
        }

        [Test]
        public void Question_EmptyLinesAreSkipped()
        {
            string question = new string('a', 200) + "\n\n\n" + new string('b', 200);

            Assert.That(ChatHistoryExcerpt.Question(question), Does.EndWith(new string('b', ChatHistoryExcerpt.MaxLineLength) + "..."));
        }

        [Test]
        public void Question_CarriageReturns_AreTreatedAsLineBreaks()
        {
            string question = new string('a', 200) + "\r\n" + new string('b', 200);

            string excerpt = ChatHistoryExcerpt.Question(question);

            Assert.That(excerpt, Does.StartWith(new string('a', ChatHistoryExcerpt.MaxLineLength) + " … "));
            Assert.That(excerpt, Does.Not.Contain("\r"));
        }

        // ---------------------------------------------------------------
        // Answer.
        // ---------------------------------------------------------------

        [Test]
        public void Answer_WithoutHeadings_IsCutToItsOpening()
        {
            string answer = new string('x', 500);

            Assert.That(ChatHistoryExcerpt.Answer(answer), Is.EqualTo(new string('x', ChatHistoryExcerpt.MaxLength) + "..."));
        }

        [Test]
        public void Answer_Short_IsKeptWhole()
        {
            Assert.That(ChatHistoryExcerpt.Answer("done"), Is.EqualTo("done"));
        }

        [Test]
        public void Answer_TwoHeadings_KeepTwoLinesUnderEach()
        {
            string answer = "intro\n"
                + "## First\n"
                + "line one\nline two\nline three\n"
                + "## Second\n"
                + "line four\nline five\nline six\n"
                + new string('z', 250);

            string excerpt = ChatHistoryExcerpt.Answer(answer);

            Assert.That(excerpt, Is.EqualTo("intro\n## First\nline one\nline two\n## Second\nline four\nline five"));
        }

        [Test]
        public void Answer_TextBeforeTheFirstHeading_IsKept()
        {
            string answer = "План реализован.\n"
                + "## Что сделано\n"
                + new string('a', 400);

            string excerpt = ChatHistoryExcerpt.Answer(answer);

            Assert.That(excerpt, Does.StartWith("План реализован.\n## Что сделано\n"));
        }

        [Test]
        public void Answer_NumberedLine_IsKeptWhole()
        {
            string answer = "Готово.\n"
                + "## Изменения\n"
                + "1. Новый файл `ChatLog.cs`.\n"
                + "2. Метод `ReadChatsAsync`.\n"
                + new string('x', 400);

            string excerpt = ChatHistoryExcerpt.Answer(answer);

            Assert.That(excerpt, Does.Contain("1. Новый файл `ChatLog.cs`."), "a line ends at a line break, not at a dot");
            Assert.That(excerpt, Does.Contain("2. Метод `ReadChatsAsync`."));
            Assert.That(excerpt, Does.Not.Contain("1.\n"), "the numbered line is never cut after its number");
        }

        [Test]
        public void Answer_EmptyLinesAndSeparators_DoNotUseUpTheKeptLines()
        {
            string answer = "intro\n"
                + "## Head\n"
                + "\n---\n|---|---|\n"
                + "kept one\nkept two\nkept three\n"
                + new string('x', 400);

            string excerpt = ChatHistoryExcerpt.Answer(answer);

            Assert.That(excerpt, Does.Contain("kept one"));
            Assert.That(excerpt, Does.Contain("kept two"));
            Assert.That(excerpt, Does.Not.Contain("kept three"));
            Assert.That(excerpt, Does.Not.Contain("---"));
        }

        [Test]
        public void Answer_LastHeading_KeepsWhatFitsAndCutsTheRest()
        {
            string filler = new string('a', 200);
            string answer = filler + "\n## Head\n" + new string('b', 120) + "\n" + new string('c', 60);

            string excerpt = ChatHistoryExcerpt.Answer(answer);

            Assert.That(excerpt.Length, Is.EqualTo(ChatHistoryExcerpt.MaxLength + "...".Length));
            Assert.That(excerpt, Does.StartWith(filler));
            Assert.That(excerpt, Does.Contain("## Head"));
            Assert.That(excerpt, Does.Not.Contain("ccc"));
        }

        [Test]
        public void Answer_LastHeading_IsDroppedWhenLessThanTheMinimumRemains()
        {
            string filler = new string('a', 280);
            string answer = filler + "\n## Head\n" + new string('b', 120);

            string excerpt = ChatHistoryExcerpt.Answer(answer);

            Assert.That(excerpt, Is.EqualTo(filler));
        }

        [Test]
        public void Answer_HeadingWithoutLines_IsKept()
        {
            string answer = "intro\n## Empty section\n## Other\n" + new string('x', 400);

            string excerpt = ChatHistoryExcerpt.Answer(answer);

            Assert.That(excerpt, Does.Contain("intro\n## Empty section\n## Other"), "a heading without lines of its own is kept");
            Assert.That(excerpt.Length, Is.EqualTo(ChatHistoryExcerpt.MaxLength + "...".Length));
        }

        [Test]
        public void Answer_LastHeading_IsKeptWhenExactlyTheMinimumRemains()
        {
            int fillerLength = ChatHistoryExcerpt.MaxLength - ChatHistoryExcerpt.MinTailLength - "\n## Head\n".Length;
            string answer = new string('a', fillerLength) + "\n## Head\n" + new string('b', 60);

            string excerpt = ChatHistoryExcerpt.Answer(answer);

            Assert.That(excerpt, Does.Contain("## Head"));
            Assert.That(excerpt, Does.EndWith(new string('b', ChatHistoryExcerpt.MinTailLength) + "..."));
            Assert.That(excerpt.Length, Is.EqualTo(ChatHistoryExcerpt.MaxLength + "...".Length));
        }

        [Test]
        public void Answer_HeadingLeftWithoutText_IsDroppedWhenTheNextSectionDoesNotFit()
        {
            string intro = new string('a', 240);
            string answer = intro + "\n## Problems\n### " + new string('b', 60) + "\n" + new string('c', 100);

            Assert.That(ChatHistoryExcerpt.Answer(answer), Is.EqualTo(intro));
        }

        [Test]
        public void Answer_FirstHeadingLongerThanTheLimit_IsCutToItsOpening()
        {
            string answer = "# " + new string('h', 400) + "\ntext";

            Assert.That(ChatHistoryExcerpt.Answer(answer), Is.EqualTo(answer.Substring(0, ChatHistoryExcerpt.MaxLength) + "..."));
        }
    }
}
