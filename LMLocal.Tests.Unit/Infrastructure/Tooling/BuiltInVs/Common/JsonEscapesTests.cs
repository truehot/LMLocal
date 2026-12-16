using System.Collections.Generic;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Tooling.BuiltInVs.Common
{
    [TestFixture]
    public class JsonEscapesTests
    {
        [TestCase("say \\\"hi\\\"", "say \"hi\"")]
        [TestCase("C:\\\\tmp", "C:\\tmp")]
        [TestCase("a\\nb", "a\nb")]
        [TestCase("a\\r\\nb", "a\r\nb")]
        [TestCase("col1\\tcol2", "col1\tcol2")]
        [TestCase("a\\/b", "a/b")]
        [TestCase("\\\\\\\"", "\\\"")]  // \\\" -> \"  (single left-to-right pass)
        [TestCase("\\\\n", "\\n")]      // \\n  -> \n literal, not a newline
        public void TryUnescape_RemovesOneLevel(string input, string expected)
        {
            Assert.That(JsonEscapes.TryUnescape(input, out var result), Is.True);
            Assert.That(result, Is.EqualTo(expected));
        }

        [TestCase("plain text")]
        [TestCase("regex \\d+ \\w")]
        [TestCase("trailing \\")]
        [TestCase("")]
        [TestCase(null)]
        public void TryUnescape_NothingToUnescape_ReturnsFalseAndKeepsText(string input)
        {
            Assert.That(JsonEscapes.TryUnescape(input, out var result), Is.False);
            Assert.That(result, Is.EqualTo(input));
        }

        // ── Partial match: how far the unescaped text matches the file ────────

        [Test]
        public void FindPartialMatch_FirstLine_ColumnCountsTheFilesIndent()
        {
            var file = Lines("    value = \"abcdef\";");
            const string raw = "    value = \\\"abcXdef\\\";";

            var match = JsonEscapes.FindPartialMatch(file, raw, Unescape(raw), 1, new[] { 1 });

            Assert.That(match, Is.Not.Null);
            Assert.That(match.Position, Is.EqualTo(1));
            Assert.That(match.Line, Is.EqualTo(1));
            Assert.That(match.Column, Is.EqualTo(17), "the indentation of the file's line 1 is part of the column");
            Assert.That(match.FileChar, Is.EqualTo("'d' (U+0064)"));
            Assert.That(match.UnescapedChar, Is.EqualTo("'X' (U+0058)"));
        }

        [Test]
        public void FindPartialMatch_SecondLine_IndentIsAlreadyInTheColumn()
        {
            var file = Lines("first", "    second = \"abcdef\";");
            const string raw = "first\n    second = \\\"abcXdef\\\";";

            var match = JsonEscapes.FindPartialMatch(file, raw, Unescape(raw), 1, new[] { 1 });

            Assert.That(match, Is.Not.Null);
            Assert.That(match.Line, Is.EqualTo(2));
            Assert.That(match.Column, Is.EqualTo(18), "on line 2+ the indentation is part of the compared line and must not be added twice");
            Assert.That(match.FileChar, Is.EqualTo("'d' (U+0064)"));
            Assert.That(match.UnescapedChar, Is.EqualTo("'X' (U+0058)"));
        }

        [Test]
        public void FindPartialMatch_ShorterLine_ReportsEndOfLineNotTheNewline()
        {
            var file = Lines("    x = \"abcdef\";");
            const string raw = "    x = \\\"abc";

            var match = JsonEscapes.FindPartialMatch(file, raw, Unescape(raw), 1, new[] { 1 });

            Assert.That(match, Is.Not.Null);
            Assert.That(match.Column, Is.EqualTo(13));
            Assert.That(match.FileChar, Is.EqualTo("'d' (U+0064)"));
            Assert.That(match.UnescapedChar, Is.EqualTo("end of line"));
        }

        [Test]
        public void FindPartialMatch_NormalizedCharacterOnTheFirstLine_DoesNotBreakTheMatch()
        {
            var file = Lines("    x = \"ab\u00A0cd\";");
            const string raw = "x = \\\"ab cdX\\\"";

            var match = JsonEscapes.FindPartialMatch(file, raw, Unescape(raw), 1, new[] { 1 });

            Assert.That(match, Is.Not.Null);
            Assert.That(match.Column, Is.EqualTo(15), "a no-break space in the file compares as a plain space, so the difference is at 'X'");
            Assert.That(match.FileChar, Is.EqualTo("'\"' (U+0022)"));
            Assert.That(match.UnescapedChar, Is.EqualTo("'X' (U+0058)"));
        }

        [Test]
        public void FindPartialMatch_AdvantageOfOneCharacter_ReturnsNull()
        {
            const string raw = "var s = \\\"b\\\";";

            Assert.That(JsonEscapes.FindPartialMatch(Lines("var s = \"a\";"), raw, Unescape(raw), 1, new[] { 1 }), Is.Null,
                "an escaped quote that happens to equal the file's own quote wins a single character");
        }

        [Test]
        public void FindPartialMatch_AdvantageOfThreeCharacters_ReturnsNull()
        {
            const string raw = "var s = \\\"abX\";";

            Assert.That(JsonEscapes.FindPartialMatch(Lines("var s = \"abQ\";"), raw, Unescape(raw), 1, new[] { 1 }), Is.Null);
        }

        [Test]
        public void FindPartialMatch_AdvantageOfFourCharacters_IsDiagnosed()
        {
            const string raw = "var s = \\\"abcX";

            var match = JsonEscapes.FindPartialMatch(Lines("var s = \"abcde\";"), raw, Unescape(raw), 1, new[] { 1 });

            Assert.That(match, Is.Not.Null);
            Assert.That(match.FileChar, Is.EqualTo("'d' (U+0064)"));
            Assert.That(match.UnescapedChar, Is.EqualTo("'X' (U+0058)"));
        }

        [Test]
        public void FindPartialMatch_SeveralPositions_TieGoesToTheLowerLine()
        {
            var file = Lines("    a = \"0123456789\";", "m", "    a = \"0123456789\";");
            const string raw = "    a = \\\"012X";

            var match = JsonEscapes.FindPartialMatch(file, raw, Unescape(raw), 2, new[] { 1, 3 });

            Assert.That(match, Is.Not.Null);
            Assert.That(match.Position, Is.EqualTo(1), "both positions are one line away from start_line, so the lower one wins");
        }

        [Test]
        public void FindPartialMatch_SeveralPositions_TieGoesToTheNearestStartLine()
        {
            var file = Lines("    a = \"0123456789\";", "m", "    a = \"0123456789\";");
            const string raw = "    a = \\\"012X";

            var match = JsonEscapes.FindPartialMatch(file, raw, Unescape(raw), 3, new[] { 1, 3 });

            Assert.That(match, Is.Not.Null);
            Assert.That(match.Position, Is.EqualTo(3));
        }

        [Test]
        public void FindPartialMatch_PositionsOutsideTheFile_AreSkipped()
        {
            var file = Lines("    a = \"0123456789\";");
            const string raw = "    a = \\\"012X";

            var match = JsonEscapes.FindPartialMatch(file, raw, Unescape(raw), 1, new[] { 0, 2, 99, 1 });

            Assert.That(match, Is.Not.Null);
            Assert.That(match.Position, Is.EqualTo(1));
        }

        [Test]
        public void FindPartialMatch_FullMatchWithoutDifference_ReturnsNull()
        {
            const string raw = "var s = \\\"a\\\";";

            Assert.That(JsonEscapes.FindPartialMatch(Lines("var s = \"a\";"), raw, Unescape(raw), 1, new[] { 1 }), Is.Null,
                "a whole match is what the full check reports, not a partial one");
        }

        [Test]
        public void FindPartialMatch_TextAsSentMatchesNoWorse_ReturnsNull()
        {
            const string text = "var s = \"b\";";

            Assert.That(JsonEscapes.FindPartialMatch(Lines("var s = \"a\";"), text, text, 1, new[] { 1 }), Is.Null,
                "identical texts: removing escaping gains nothing");
        }

        [Test]
        public void FindPartialMatch_TextLongerThanTheFile_ReportsTheEndOfTheFile()
        {
            var file = Lines("aaaa", "bbbb");
            const string raw = "aaaa\\nbbbb\\ncccc";

            var match = JsonEscapes.FindPartialMatch(file, raw, Unescape(raw), 1, new[] { 1 });

            Assert.That(match, Is.Not.Null);
            Assert.That(match.PastEndOfFile, Is.True);
            Assert.That(match.Line, Is.EqualTo(2), "the last line of the file that matches");
            Assert.That(match.FileLineCount, Is.EqualTo(2));
        }

        [Test]
        public void FindPartialMatch_EllipsisBeforeTheDifference_DoesNotShiftTheColumn()
        {
            const string raw = "\\\"abc...X\\\"";

            var match = JsonEscapes.FindPartialMatch(Lines("\"abc…d\""), raw, Unescape(raw), 1, new[] { 1 });

            Assert.That(match, Is.Not.Null);
            Assert.That(match.Column, Is.EqualTo(6), "the ellipsis compares as three dots but takes one column of the file");
            Assert.That(match.FileChar, Is.EqualTo("'d' (U+0064)"));
            Assert.That(match.UnescapedChar, Is.EqualTo("'X' (U+0058)"));
        }

        [Test]
        public void FindPartialMatch_DifferentEmoji_DescribesWholeCodePoints()
        {
            const string raw = "x = \\\"abcd\U0001F601\\\";";

            var match = JsonEscapes.FindPartialMatch(Lines("x = \"abcd\U0001F603\";"), raw, Unescape(raw), 1, new[] { 1 });

            Assert.That(match, Is.Not.Null);
            Assert.That(match.Column, Is.EqualTo(10));
            Assert.That(match.FileChar, Is.EqualTo("U+1F603"));
            Assert.That(match.UnescapedChar, Is.EqualTo("U+1F601"));
        }

        [Test]
        public void FindPartialMatch_SharedHighSurrogate_DoesNotReachTheMargin()
        {
            const string raw = "\\\"ab\U0001F601\\\"";

            Assert.That(JsonEscapes.FindPartialMatch(Lines("\"ab\U0001F603\""), raw, Unescape(raw), 1, new[] { 1 }), Is.Null,
                "three whole characters over none; the equal high surrogate of two different emoji is not a fourth");
        }

        [Test]
        public void FindPartialMatch_LineBreakPastTheEndOfTheFile_IsNotCounted()
        {
            const string raw = "x\\\"yz\\nq";

            Assert.That(JsonEscapes.FindPartialMatch(Lines("x\"yz"), raw, Unescape(raw), 1, new[] { 1 }), Is.Null,
                "4 characters over 1 is short of the margin once the line break past the file's end is not counted");
        }

        private static List<string> Lines(params string[] lines) => new List<string>(lines);

        private static string Unescape(string text)
        {
            Assert.That(JsonEscapes.TryUnescape(text, out string unescaped), Is.True);
            return unescaped;
        }
    }
}
