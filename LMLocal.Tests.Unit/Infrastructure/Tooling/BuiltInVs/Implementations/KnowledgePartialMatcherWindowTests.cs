using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Search.Knowledge;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Tooling.BuiltInVs.Implementations
{
    /// <summary>
    /// The snippet window of <see cref="KnowledgePartialMatcher.BuildDetails"/>: which center wins, the half-open window bounds,
    /// and agreement with the former per-occurrence scan on generated sections.
    /// </summary>
    [TestFixture]
    public class KnowledgePartialMatcherWindowTests
    {
        [Test]
        public void BuildDetails_WindowIsHalfOpenAroundTheCenter()
        {
            // 'beta' sits exactly at center + radius, so it must not count for the window of 'alpha'; for the window of 'beta' it does.
            const string content = "alpha---beta\n";
            var terms = new[] { "alpha", "beta" };
            var match = KnowledgePartialMatcher.Analyze("notes.md", content, terms);

            var details = KnowledgePartialMatcher.BuildDetails(content, match, terms, 8);

            Assert.That(details.CenterIndex, Is.EqualTo(content.IndexOf("beta", StringComparison.Ordinal)));
        }

        [Test]
        public void BuildDetails_WindowIncludesAnOccurrenceExactlyAtCenterMinusRadius()
        {
            // 'beta' sits exactly at center - radius of 'alpha', so it counts for that window; the window of 'beta' misses 'alpha'.
            const string content = "beta----alpha\n";
            var terms = new[] { "alpha", "beta" };
            var match = KnowledgePartialMatcher.Analyze("notes.md", content, terms);

            var details = KnowledgePartialMatcher.BuildDetails(content, match, terms, 8);

            Assert.That(details.CenterIndex, Is.EqualTo(content.IndexOf("alpha", StringComparison.Ordinal)));
            Assert.That(details.MatchedTerms, Is.EqualTo(terms));
        }

        [Test]
        public void BuildDetails_TwoTermsWithTheSameStemCountAtTheirOwnPositions()
        {
            const string content = "config\n";
            var terms = new[] { "config", "configs" };
            var match = KnowledgePartialMatcher.Analyze("notes.md", content, terms);

            var details = KnowledgePartialMatcher.BuildDetails(content, match, terms, 150);

            Assert.That(KnowledgePartialMatcher.Stem("configs"), Is.EqualTo("config"));
            Assert.That(details.CenterIndex, Is.EqualTo(0));
            Assert.That(details.MatchedTerms, Is.EqualTo(terms));
        }

        [Test]
        public void BuildDetails_EqualCount_KeepsTheFirstCenter()
        {
            const string content = "alpha---beta---gamma\n";
            var terms = new[] { "alpha", "beta", "gamma" };
            var match = KnowledgePartialMatcher.Analyze("notes.md", content, terms);

            var details = KnowledgePartialMatcher.BuildDetails(content, match, terms, 3);

            Assert.That(details.CenterIndex, Is.EqualTo(0));
        }

        [Test]
        public void BuildDetails_EqualWordCount_KeepsTheSectionWithTheDenserWindow()
        {
            string content = "# A\n\nalpha beta\n\n# B\n\nalpha " + new string('x', 400) + " beta\n";
            var terms = new[] { "alpha", "beta" };
            var match = KnowledgePartialMatcher.Analyze("notes.md", content, terms);

            var details = KnowledgePartialMatcher.BuildDetails(content, match, terms, 150);

            Assert.That(match.SectionCount, Is.EqualTo(2));
            Assert.That(details.Heading, Is.EqualTo("A"));
            Assert.That(details.CenterIndex, Is.EqualTo(content.IndexOf("alpha", StringComparison.Ordinal)));
            Assert.That(details.Line, Is.EqualTo(3));
        }

        [Test]
        public void BuildDetails_AgreesWithThePerOccurrenceScanOnGeneratedSections()
        {
            var random = new Random(20261202);
            string[] vocabulary = { "alpha", "beta", "gamma", "delta", "config", "configs", "policy", "policies" };
            var terms = new[] { "alpha", "beta", "gamma", "config", "configs" };

            int compared = 0;
            foreach (int radius in new[] { 0, 1, 150 })
            {
                for (int iteration = 0; iteration < 80; iteration++)
                {
                    string content = GenerateContent(random, vocabulary);
                    string fileName = random.Next(2) == 0 ? "alpha-gamma.md" : "notes.md";

                    var match = KnowledgePartialMatcher.Analyze(fileName, content, terms);
                    if (!match.IsMatch)
                        continue;

                    var actual = KnowledgePartialMatcher.BuildDetails(content, match, terms, radius);
                    var expected = ReferenceBuildDetails(content, match, terms, radius);

                    Assert.That(actual.CenterIndex, Is.EqualTo(expected.CenterIndex), "center, radius " + radius);
                    Assert.That(actual.Line, Is.EqualTo(expected.Line), "line, radius " + radius);
                    Assert.That(actual.Heading, Is.EqualTo(expected.Heading), "heading, radius " + radius);
                    Assert.That(actual.MatchedTerms, Is.EqualTo(expected.MatchedTerms), "matched terms, radius " + radius);
                    compared++;
                }
            }

            Assert.That(compared, Is.GreaterThan(60), "the generated content must reach the fallback often enough to be meaningful");
        }

        private static string GenerateContent(Random random, string[] vocabulary)
        {
            var sb = new StringBuilder();
            int sections = random.Next(1, 4);
            for (int s = 0; s < sections; s++)
            {
                if (random.Next(3) == 0)
                    sb.Append("  ");
                sb.Append("# Section").Append(s).Append('\n');

                int lines = random.Next(1, 4);
                for (int l = 0; l < lines; l++)
                {
                    sb.Append('\n');
                    int words = random.Next(1, 7);
                    for (int w = 0; w < words; w++)
                        sb.Append(vocabulary[random.Next(vocabulary.Length)]).Append(' ');
                    sb.Append('\n');
                }
            }

            return sb.ToString();
        }

        /// <summary>
        /// The former implementation, kept as the reference: one distinct-term set per occurrence instead of a sliding window.
        /// </summary>
        private static KnowledgePartialDetails ReferenceBuildDetails(string normalizedContent, KnowledgePartialMatch match, IReadOnlyList<string> terms, int radius)
        {
            string content = normalizedContent ?? string.Empty;
            string[] stems = terms.Select(KnowledgePartialMatcher.Stem).ToArray();

            ReferenceFindBestWindow(content, match, stems, radius, onlyNameTerms: false,
                out int bestCenter, out KnowledgeSectionRange bestSection, out bool[] bestFound);

            if (bestCenter < 0)
            {
                ReferenceFindBestWindow(content, match, stems, radius, onlyNameTerms: true,
                    out bestCenter, out bestSection, out _);
            }

            var matchedTerms = new List<string>();
            for (int t = 0; t < terms.Count; t++)
            {
                if (match.InName[t] || bestFound[t])
                    matchedTerms.Add(terms[t]);
            }

            if (bestCenter < 0)
                return new KnowledgePartialDetails(-1, 0, null, matchedTerms);

            int line = 1;
            for (int i = 0; i < bestCenter; i++)
            {
                if (content[i] == '\n')
                    line++;
            }

            return new KnowledgePartialDetails(bestCenter, line, ReferenceSectionHeading(content, bestSection), matchedTerms);
        }

        private static void ReferenceFindBestWindow(
            string content,
            KnowledgePartialMatch match,
            string[] stems,
            int radius,
            bool onlyNameTerms,
            out int bestCenter,
            out KnowledgeSectionRange bestSection,
            out bool[] bestFound)
        {
            int bestCovered = -1;
            bestCenter = -1;
            bestSection = match.BestSections[0];
            bestFound = new bool[stems.Length];

            foreach (var section in match.BestSections)
            {
                var occurrences = new List<KeyValuePair<int, int>>();
                var found = new bool[stems.Length];
                for (int t = 0; t < stems.Length; t++)
                {
                    if (match.InName[t] != onlyNameTerms)
                        continue;

                    int index = section.Start;
                    while ((index = KnowledgePartialMatcher.IndexOfWordStart(content, stems[t], index, section.End)) >= 0)
                    {
                        occurrences.Add(new KeyValuePair<int, int>(index, t));
                        found[t] = true;
                        index++;
                    }
                }

                occurrences.Sort((a, b) => a.Key.CompareTo(b.Key));

                int covered = 0;
                int center = -1;
                foreach (var occurrence in occurrences)
                {
                    int count = ReferenceCountDistinctTerms(occurrences, occurrence.Key - radius, occurrence.Key + radius);
                    if (count > covered)
                    {
                        covered = count;
                        center = occurrence.Key;
                    }
                }

                if (covered > bestCovered)
                {
                    bestCovered = covered;
                    bestCenter = center;
                    bestSection = section;
                    bestFound = found;
                }
            }
        }

        private static int ReferenceCountDistinctTerms(List<KeyValuePair<int, int>> occurrences, int from, int to)
        {
            var terms = new HashSet<int>();
            foreach (var occurrence in occurrences)
            {
                if (occurrence.Key >= from && occurrence.Key < to)
                    terms.Add(occurrence.Value);
            }
            return terms.Count;
        }

        private static string ReferenceSectionHeading(string content, KnowledgeSectionRange section)
        {
            int lineEnd = content.IndexOf('\n', section.Start);
            if (lineEnd < 0 || lineEnd > section.End)
                lineEnd = section.End;
            string firstLine = content.Substring(section.Start, lineEnd - section.Start).Trim();
            return KnowledgeScorer.IsHeadingLine(firstLine) ? firstLine.TrimStart('#').Trim() : null;
        }
    }
}
