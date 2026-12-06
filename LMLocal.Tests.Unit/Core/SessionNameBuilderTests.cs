using LMLocal.Core.Common;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Core
{
    /// <summary>
    /// Rules that turn the user messages of a session into the name the chat history and the usage stats show: the
    /// title of an attached document and the words of the user, never a code block or a tool result.
    /// </summary>
    [TestFixture]
    public class SessionNameBuilderTests
    {
        private const string MarkdownPath = @"Docs\settings-tabs-plan.md";

        private const string CodePath = @"LMLocal\Core\Foo.cs";

        private static string AttachedMarkdown(string title, string body = "body of the plan")
        {
            return MarkdownCodeBlockFormatter.FormatFileAsMarkdown("# " + title + "\n\n" + body, MarkdownPath);
        }

        private static string AttachedFile(string path, string body = "var x = 1;")
        {
            return MarkdownCodeBlockFormatter.FormatFileAsMarkdown(body, path);
        }

        private static string WithWords(string attached, string words)
        {
            return attached + "\n\n" + words;
        }

        private static string Name(params string[] messages)
        {
            return SessionNameBuilder.Build(messages, fromLastMessage: true);
        }

        [Test]
        public void Build_AttachedMarkdown_LeadsTheNameWithItsTitle()
        {
            var message = WithWords(AttachedMarkdown("План: вкладки в диалоге Settings"), "посмотри и реализуй план");

            Assert.That(Name(message), Is.EqualTo("План: вкладки в диалоге Settings · посмотри и реализуй план"));
        }

        [Test]
        public void Build_AttachedOtherFile_KeepsOnlyTheWords()
        {
            Assert.That(Name(WithWords(AttachedFile(CodePath), "fix this")), Is.EqualTo("fix this"));
        }

        [Test]
        public void Build_AttachedMarkdownWithoutHeading_KeepsOnlyTheWords()
        {
            Assert.That(Name(WithWords(AttachedFile(MarkdownPath, "just notes"), "look at it")), Is.EqualTo("look at it"));
        }

        [Test]
        public void Build_NothingAttached_KeepsOnlyTheWords()
        {
            Assert.That(Name("look at the plan"), Is.EqualTo("look at the plan"));
        }

        [Test]
        public void Build_OnlyMarkdownDocument_IsItsTitle()
        {
            Assert.That(Name(AttachedMarkdown("Plan of the tabs")), Is.EqualTo("Plan of the tabs"));
        }

        [Test]
        public void Build_OnlyOtherFile_IsItsFileName()
        {
            Assert.That(Name(AttachedFile(CodePath)), Is.EqualTo("Foo.cs"));
        }

        [Test]
        public void Build_OnlyMarkdownWithoutHeading_IsItsFileName()
        {
            Assert.That(Name(AttachedFile(MarkdownPath, "just notes")), Is.EqualTo("settings-tabs-plan.md"));
        }

        [Test]
        public void Build_OnlyCode_TakesTheNameOfAnotherMessageOfTheSession()
        {
            Assert.That(Name("real words", "```\nvar x = 1;\n```"), Is.EqualTo("real words"));
        }

        [Test]
        public void Build_OnlyCodeWithoutAnotherMessage_IsEmpty()
        {
            Assert.That(Name("```\nvar x = 1;\n```"), Is.Empty);
        }

        [TestCase("```\nvar x = 1;\n```")]
        [TestCase("````\nvar x = 1;\n````")]
        [TestCase("````\n```\nvar x = 1;\n```\n````")]
        public void Build_CodeBlock_IsNeverPartOfTheName(string code)
        {
            Assert.That(Name(WithWords(code, "look at this")), Is.EqualTo("look at this"));
        }

        [Test]
        public void Build_ToolResults_AreNotPartOfTheName()
        {
            var message = "look at the plan"
                + "\n\n---\n\n## Tool Results\n\n```\nfile content\n```\n\nChanged in this step: a.cs";

            Assert.That(Name(message), Is.EqualTo("look at the plan"));
        }

        [Test]
        public void Build_HeadingWrittenByTheUser_StaysWords()
        {
            var message = "## Tool Results\n\nwhat does this heading mean?";

            Assert.That(Name(message), Is.EqualTo(message));
        }

        [Test]
        public void Build_FollowUpAfterADocument_TakesTheDocumentOfTheEarlierMessage()
        {
            var messages = new[]
            {
                WithWords(AttachedMarkdown("SubAgent pipelines — план реализации"), "look"),
                "продолжи"
            };

            Assert.That(SessionNameBuilder.Build(messages, fromLastMessage: true),
                Is.EqualTo("SubAgent pipelines — план реализации · продолжи"));
        }

        [Test]
        public void Build_FromTheFirstMessage_TakesItsWordsAndItsDocument()
        {
            var messages = new[]
            {
                WithWords(AttachedMarkdown("First plan"), "first words"),
                "second words"
            };

            Assert.That(SessionNameBuilder.Build(messages, fromLastMessage: false), Is.EqualTo("First plan · first words"));
        }

        [Test]
        public void Build_FromTheFirstMessage_IgnoresADocumentAttachedLater()
        {
            var messages = new[] { "first words", WithWords(AttachedMarkdown("Later plan"), "second words") };

            Assert.That(SessionNameBuilder.Build(messages, fromLastMessage: false), Is.EqualTo("first words"));
        }

        [Test]
        public void Build_WordsUpToTheNameLimit_AreWhole()
        {
            var words = new string('w', SessionNameBuilder.MaxNameLength);

            Assert.That(Name(words), Is.EqualTo(words));
        }

        [Test]
        public void Build_LongWords_KeepTheFirstAndTheLastLine()
        {
            var words = new string('a', 200) + "\nпоследняя строка";

            string expected = new string('a', SessionNameBuilder.MaxPartLength)
                + PromptText.LineBreakMark + "последняя строка";

            Assert.That(Name(words), Is.EqualTo(expected));
        }

        [Test]
        public void Build_LongWordsInOneLine_AreCutAtTheNameLimit()
        {
            var result = Name(new string('w', SessionNameBuilder.MaxNameLength + 5));

            Assert.That(result, Is.EqualTo(new string('w', SessionNameBuilder.MaxNameLength) + "..."));
        }

        [Test]
        public void Build_TitleAndWords_AreEachCutAtThePartLimit()
        {
            var message = WithWords(AttachedMarkdown(new string('t', 100)), new string('w', 100));

            string expected = new string('t', SessionNameBuilder.MaxPartLength) + "... · "
                + new string('w', SessionNameBuilder.MaxPartLength) + "...";

            Assert.That(Name(message), Is.EqualTo(expected));
        }
    }
}
