using System.Linq;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Search.FileContent;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Tooling.BuiltInVs.Common
{
    [TestFixture]
    public class SearchQueryFallbackTests
    {
        [TestCase("ToolCallRecord")]
        [TestCase("finish_reason == \"length\"")]
        [TestCase("error or warning")]
        [TestCase("ORDER BY name")]
        [TestCase("a|b")]
        [TestCase("")]
        [TestCase("   ")]
        [TestCase(null)]
        public void Create_PlainLiteral_HasNoFallback(string text)
        {
            var f = SearchQueryFallback.Create(text);

            Assert.That(f.Kind, Is.EqualTo(SearchFallbackKind.None));
            Assert.That(f.HasTerms, Is.False);
        }

        [Test]
        public void Create_OrSeparated_SplitsIntoDistinctTermsInOrder()
        {
            var f = SearchQueryFallback.Create("Summarize OR Summary OR summarize OR Summar");

            Assert.That(f.Kind, Is.EqualTo(SearchFallbackKind.OrSplit));
            Assert.That(f.Terms, Is.EqualTo(new[] { "Summarize", "Summary", "Summar" }));
        }

        [TestCase("ChatService | MainChat")]
        [TestCase("ChatService || MainChat")]
        [TestCase("  ChatService   OR   MainChat  ")]
        public void Create_PipeAndWhitespaceVariants_Split(string text)
        {
            var f = SearchQueryFallback.Create(text);

            Assert.That(f.Kind, Is.EqualTo(SearchFallbackKind.OrSplit));
            Assert.That(f.Terms, Is.EqualTo(new[] { "ChatService", "MainChat" }));
        }

        [Test]
        public void Create_OrWithQuotedPhrases_UnquotesEachTerm()
        {
            var f = SearchQueryFallback.Create("context_length_exceeded OR \"max context\" OR token");

            Assert.That(f.Terms, Is.EqualTo(new[] { "context_length_exceeded", "max context", "token" }));
        }

        [Test]
        public void Create_QuotedTextWithOrInside_UnquotesBeforeSplitting()
        {
            var f = SearchQueryFallback.Create("\"foo OR bar\"");

            Assert.That(f.Kind, Is.EqualTo(SearchFallbackKind.OrSplit));
            Assert.That(f.Terms, Is.EqualTo(new[] { "foo", "bar" }));
        }

        [Test]
        public void Create_SeparatelyQuotedTerms_AreNotTreatedAsOneQuotedValue()
        {
            var f = SearchQueryFallback.Create("\"foo\" OR \"bar baz\"");

            Assert.That(f.Kind, Is.EqualTo(SearchFallbackKind.OrSplit));
            Assert.That(f.Terms, Is.EqualTo(new[] { "foo", "bar baz" }));
        }

        [Test]
        public void Create_QuotedValueWithUnescapedInnerQuote_IsKeptAsLiteral()
        {
            Assert.That(SearchQueryFallback.Create("\"a\" == \"b\"").HasTerms, Is.False);
        }

        [Test]
        public void Create_WholeTextQuoted_Unquotes()
        {
            var f = SearchQueryFallback.Create("\"WebView2MessageType.\"");

            Assert.That(f.Kind, Is.EqualTo(SearchFallbackKind.Unquoted));
            Assert.That(f.Terms, Is.EqualTo(new[] { "WebView2MessageType." }));
        }

        [Test]
        public void Create_WholeTextQuoted_UnescapesInnerQuotes()
        {
            var f = SearchQueryFallback.Create("\"Name == \\\"read\"");

            Assert.That(f.Terms, Is.EqualTo(new[] { "Name == \"read" }));
        }

        [TestCase("\"\"")]
        [TestCase("\"")]
        [TestCase(" \" ")]
        public void Create_EmptyOrLoneQuote_HasNoFallback(string text)
        {
            Assert.That(SearchQueryFallback.Create(text).HasTerms, Is.False);
        }

        // Seen in subagent logs: the task said "new DefaultFileSystem(" and the explorer searched new DefaultFileSystem(" .
        [TestCase("new DefaultFileSystem(\"", "new DefaultFileSystem(")]
        [TestCase("\"ChatLogSerializer", "ChatLogSerializer")]
        [TestCase("  \"Interlocked ", "Interlocked")]
        public void Create_UnpairedQuoteAtEdge_IsRemoved(string text, string expected)
        {
            var f = SearchQueryFallback.Create(text);

            Assert.That(f.Kind, Is.EqualTo(SearchFallbackKind.StrayQuoteRemoved));
            Assert.That(f.Terms, Is.EqualTo(new[] { expected }));
        }

        [TestCase("Name == \"read")]
        [TestCase("say \"hi\"")]
        public void Create_QuoteInsideOrPaired_IsNotStray(string text)
        {
            Assert.That(SearchQueryFallback.Create(text).Kind, Is.Not.EqualTo(SearchFallbackKind.StrayQuoteRemoved));
        }

        // Seen in subagent logs: a task text escaped as JSON was searched literally and matched nothing.
        [TestCase("Description = \\\"Builds", "Description = \"Builds")]
        [TestCase("ChatHistory\\\\", "ChatHistory\\")]
        [TestCase("Foo(\\\"", "Foo(\"")]
        public void Create_JsonEscapedText_UnescapesOneLevel(string text, string expected)
        {
            var f = SearchQueryFallback.Create(text);

            Assert.That(f.Kind, Is.EqualTo(SearchFallbackKind.JsonUnescaped));
            Assert.That(f.Terms, Is.EqualTo(new[] { expected }));
        }

        [Test]
        public void Create_WholeTextQuoted_IsUnquotedBeforeUnescaping()
        {
            var f = SearchQueryFallback.Create("\"a \\\"b\\\"\"");

            Assert.That(f.Kind, Is.EqualTo(SearchFallbackKind.Unquoted));
            Assert.That(f.Terms, Is.EqualTo(new[] { "a \"b\"" }));
        }

        [Test]
        public void Create_BackslashOfNoJsonEscape_HasNoFallback()
        {
            Assert.That(SearchQueryFallback.Create(@"Docs\*.md").HasTerms, Is.False);
        }

        // A path segment after a backslash is not JSON escaping: the search would look for a line break or a tab.
        [TestCase(@"Docs\run_tests.md")]
        [TestCase(@"bin\net472")]
        [TestCase(@"src\tools")]
        [TestCase(@"Scripts\/x")]
        public void Create_OnlyOtherJsonEscapeSequences_HasNoFallback(string text)
        {
            Assert.That(SearchQueryFallback.Create(text).HasTerms, Is.False);
        }

        [Test]
        public void Create_QuoteEscapeWithLineBreakEscape_UnescapesBoth()
        {
            var f = SearchQueryFallback.Create(@"Text = \""a\nb\""");

            Assert.That(f.Kind, Is.EqualTo(SearchFallbackKind.JsonUnescaped));
            Assert.That(f.Terms, Is.EqualTo(new[] { "Text = \"a\nb\"" }));
        }

        [Test]
        public void BuildNote_StrayQuote_MentionsRemovedQuote()
        {
            var note = SearchQueryFallback.Create("new Foo(\"").BuildNote(2);

            Assert.That(note, Does.Contain("unpaired double quote").And.Contain("'new Foo('").And.Contain("not for the original text"));
        }

        [Test]
        public void BuildNote_JsonUnescaped_MentionsEscapingAndTheUnescapedTerm()
        {
            var f = SearchQueryFallback.Create("Description = \\\"Builds");

            var found = f.BuildNote(1);
            var none = f.BuildNote(0);

            Assert.That(found, Does.Contain("looks JSON-escaped").And.Contain("'Description = \"Builds'").And.Contain("not for the original text"));
            Assert.That(found.Count(c => c == (char)92), Is.EqualTo(4), "the escaping examples in the note must not be escaped twice");
            Assert.That(none, Does.Contain("found no matches either"));
        }

        [Test]
        public void FindTerm_ReturnsFirstMatchingTermCaseInsensitive()
        {
            var f = SearchQueryFallback.Create("Alpha OR Beta");

            Assert.That(f.FindTerm("has beta and alpha"), Is.EqualTo("Alpha"));
            Assert.That(f.FindTerm("only BETA here"), Is.EqualTo("Beta"));
            Assert.That(f.FindTerm("nothing"), Is.Null);
            Assert.That(f.FindTerm(null), Is.Null);
        }

        [Test]
        public void BuildNote_OrSplit_ListsTermsAndOutcome()
        {
            var f = SearchQueryFallback.Create("Alpha OR Beta");

            var found = f.BuildNote(3);
            var none = f.BuildNote(0);

            Assert.That(found, Does.Contain("'Alpha', 'Beta'").And.Contain("does not support OR").And.Contain("matched_term"));
            Assert.That(found, Does.Contain("not for the original text"));
            Assert.That(none, Does.Contain("found no matches either"));
        }

        [Test]
        public void BuildNote_Unquoted_MentionsRemovedQuotes()
        {
            var note = SearchQueryFallback.Create("\"Interlocked\"").BuildNote(1);

            Assert.That(note, Does.Contain("quotes were removed").And.Contain("'Interlocked'"));
        }

        [Test]
        public void BuildNote_None_IsNull()
        {
            Assert.That(SearchQueryFallback.None.BuildNote(0), Is.Null);
        }
    }
}
