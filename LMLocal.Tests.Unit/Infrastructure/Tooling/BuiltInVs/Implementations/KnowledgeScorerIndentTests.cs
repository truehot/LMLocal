using System;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Search.Knowledge;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Tooling.BuiltInVs.Implementations
{
    /// <summary>
    /// Indented headings and body lines: the reported match index points into the original, untrimmed text.
    /// </summary>
    [TestFixture]
    public class KnowledgeScorerIndentTests
    {
        [Test]
        public void Score_IndentedBodyLine_ReportsTheMatchIndexInTheOriginalText()
        {
            const string content = "  # Title\n\n    alpha beta\n";

            var score = KnowledgeScorer.Score("Doc.md", content, "alpha");

            Assert.That(score.Kind, Is.EqualTo(KnowledgeMatchKind.BodyExact));
            Assert.That(score.BestMatchIndex, Is.EqualTo(content.IndexOf("alpha", StringComparison.Ordinal)));
            Assert.That(score.BestMatchLine, Is.EqualTo(3));
        }

        [Test]
        public void Score_TabIndentedLines_AreCountedFromTheTab()
        {
            const string content = "# Title\n\nalpha\n\talpha again\n";

            var score = KnowledgeScorer.Score("Doc.md", content, "alpha");

            Assert.That(score.Kind, Is.EqualTo(KnowledgeMatchKind.BodyExact));
            Assert.That(score.SubScore, Is.EqualTo(2));
            Assert.That(score.BestMatchIndex, Is.EqualTo(content.IndexOf("alpha", StringComparison.Ordinal)));
            Assert.That(score.BestMatchLine, Is.EqualTo(3));
        }

        [Test]
        public void Score_LineIndentedWithUnicodeSpaces_ReportsTheMatchIndexAfterThem()
        {
            const string content = "\u00A0\u00A0\u2003alpha\n";

            var score = KnowledgeScorer.Score("Doc.md", content, "alpha");

            Assert.That(score.Kind, Is.EqualTo(KnowledgeMatchKind.BodyExact));
            Assert.That(score.BestMatchIndex, Is.EqualTo(content.IndexOf("alpha", StringComparison.Ordinal)));
        }

        [Test]
        public void Score_IndentedHeading_ReportsThePhraseIndexInTheOriginalText()
        {
            const string content = "# Doc\n\n  ## Alpha Beta\n";

            var score = KnowledgeScorer.Score("Doc.md", content, "alpha beta");

            Assert.That(score.Kind, Is.EqualTo(KnowledgeMatchKind.HeadingExact));
            Assert.That(score.BestMatchIndex, Is.EqualTo(content.IndexOf("Alpha Beta", StringComparison.Ordinal)));
        }
    }
}
