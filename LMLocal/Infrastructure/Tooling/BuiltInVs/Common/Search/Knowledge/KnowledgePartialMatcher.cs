using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Search.Knowledge
{
    /// <summary>
    /// Fallback word matching for search_solution_knowledge: a file is ranked by its record (file name + one section) with the most query words.
    /// </summary>
    internal static class KnowledgePartialMatcher
    {
        /// <summary>
        /// Most fallback results kept per search.
        /// </summary>
        public const int MaxResults = 15;

        private static readonly HashSet<string> StopWords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "in", "or", "and", "of", "to", "the", "a", "an", "for", "on", "is", "by", "with", "at", "as", "from"
        };

        private static readonly Regex FileExtensionRegex = new Regex(
            @"\.(md|cs|js|ts|css|html|json|jsonl|xml|txt|csproj|sln|vsct|xaml|config)\b",
            RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

        /// <summary>
        /// Query words that count in the fallback: without stop words, single letters, bare numbers and file extensions written after a dot.
        /// </summary>
        public static string[] GetSignificantTerms(string query)
        {
            return GetSignificantTerms(query, KnowledgeScorer.TokenizeQuery(query));
        }

        /// <summary>
        /// Query words that count in the fallback, reusing already tokenized query words.
        /// </summary>
        internal static string[] GetSignificantTerms(string query, string[] tokens)
        {
            if (tokens.Length == 0)
                return tokens;

            var extensions = new HashSet<string>(
                FileExtensionRegex.Matches(query ?? string.Empty).Cast<Match>().Select(m => m.Groups[1].Value),
                StringComparer.OrdinalIgnoreCase);

            return tokens.Where(t => !IsStopTerm(t, extensions)).ToArray();
        }

        /// <summary>
        /// Stems of <paramref name="terms"/>, aligned by index, so a search stems its words once instead of once per file and once per result.
        /// </summary>
        internal static string[] BuildStems(IReadOnlyList<string> terms)
        {
            int count = terms?.Count ?? 0;
            var stems = new string[count];
            for (int i = 0; i < count; i++)
                stems[i] = Stem(terms[i]);
            return stems;
        }

        /// <summary>
        /// Words a record needs: half of the significant words, but at least 2.
        /// </summary>
        public static int GetRequiredCount(int termCount)
        {
            return Math.Max(2, (termCount + 1) / 2);
        }

        /// <summary>
        /// Cheap pass over one file: the best record word count, how many sections reach it, and which terms occur anywhere in the file.
        /// </summary>
        public static KnowledgePartialMatch Analyze(string fileName, string normalizedContent, IReadOnlyList<string> terms)
        {
            return Analyze(fileName, normalizedContent, terms, BuildStems(terms));
        }

        /// <summary>
        /// Cheap pass over one file with already prepared stems.
        /// </summary>
        internal static KnowledgePartialMatch Analyze(string fileName, string normalizedContent, IReadOnlyList<string> terms, string[] stems)
        {
            int termCount = terms?.Count ?? 0;
            var inName = new bool[termCount];
            var present = new bool[termCount];
            if (termCount == 0)
                return new KnowledgePartialMatch(0, null, inName, present);

            string content = normalizedContent ?? string.Empty;
            string nameOnly = string.IsNullOrEmpty(fileName) ? string.Empty : Path.GetFileNameWithoutExtension(fileName);

            var inContent = new bool[termCount];
            int fileWords = 0;
            int nameWords = 0;
            for (int i = 0; i < termCount; i++)
            {
                inName[i] = nameOnly.IndexOf(stems[i], StringComparison.OrdinalIgnoreCase) >= 0;
                inContent[i] = IndexOfWordStart(content, stems[i], 0, content.Length) >= 0;
                present[i] = inName[i] || inContent[i];
                if (present[i])
                    fileWords++;
                if (inName[i])
                    nameWords++;
            }

            int required = GetRequiredCount(termCount);
            if (fileWords < required)
                return new KnowledgePartialMatch(0, null, inName, present);

            int bestWords = 0;
            var bestSections = new List<KnowledgeSectionRange>();
            foreach (var section in SplitSections(content))
            {
                int words = nameWords;
                for (int i = 0; i < termCount; i++)
                {
                    if (!inName[i] && inContent[i] && IndexOfWordStart(content, stems[i], section.Start, section.End) >= 0)
                        words++;
                }

                if (words < required || words < bestWords)
                    continue;

                if (words > bestWords)
                {
                    bestWords = words;
                    bestSections.Clear();
                }
                bestSections.Add(section);
            }

            return bestWords == 0
                ? new KnowledgePartialMatch(0, null, inName, present)
                : new KnowledgePartialMatch(bestWords, bestSections, inName, present);
        }

        /// <summary>
        /// Cheap pass over one file, reusing the words and stems of a prepared query.
        /// </summary>
        public static KnowledgePartialMatch Analyze(string fileName, string normalizedContent, KnowledgeQuery knowledgeQuery)
        {
            return Analyze(fileName, normalizedContent, knowledgeQuery?.PartialTerms, knowledgeQuery?.PartialStems);
        }

        /// <summary>
        /// Picks, among the best records, the one whose snippet window holds the most distinct found words, and the snippet center in it.
        /// </summary>
        public static KnowledgePartialDetails BuildDetails(string normalizedContent, KnowledgePartialMatch match, IReadOnlyList<string> terms, int radius)
        {
            return BuildDetails(normalizedContent, match, terms, BuildStems(terms), radius);
        }

        /// <summary>
        /// Picks the snippet center with already prepared stems: one sliding window over the occurrences instead of one pass per occurrence.
        /// </summary>
        internal static KnowledgePartialDetails BuildDetails(string normalizedContent, KnowledgePartialMatch match, IReadOnlyList<string> terms, string[] stems, int radius)
        {
            string content = normalizedContent ?? string.Empty;
            int termCount = terms.Count;
            int window = Math.Max(0, radius);

            var counts = new int[termCount];
            var occurrences = new List<KeyValuePair<int, int>>();

            FindBestWindow(content, match, stems, window, onlyNameTerms: false, counts, occurrences,
                out int bestCenter, out KnowledgeSectionRange bestSection, out bool[] bestFound);

            if (bestCenter < 0)
            {
                FindBestWindow(content, match, stems, window, onlyNameTerms: true, counts, occurrences,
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

            return new KnowledgePartialDetails(bestCenter, line, GetSectionHeading(content, bestSection), matchedTerms);
        }

        private static void FindBestWindow(
            string content,
            KnowledgePartialMatch match,
            string[] stems,
            int window,
            bool onlyNameTerms,
            int[] counts,
            List<KeyValuePair<int, int>> occurrences,
            out int bestCenter,
            out KnowledgeSectionRange bestSection,
            out bool[] bestFound)
        {
            int termCount = stems.Length;
            int bestCovered = -1;
            bestCenter = -1;
            bestSection = match.BestSections[0];
            bestFound = new bool[termCount];

            foreach (var section in match.BestSections)
            {
                occurrences.Clear();
                Array.Clear(counts, 0, counts.Length);

                var found = new bool[termCount];
                for (int t = 0; t < termCount; t++)
                {
                    if (match.InName[t] != onlyNameTerms)
                        continue;

                    int index = section.Start;
                    while ((index = IndexOfWordStart(content, stems[t], index, section.End)) >= 0)
                    {
                        occurrences.Add(new KeyValuePair<int, int>(index, t));
                        found[t] = true;
                        index++;
                    }
                }

                occurrences.Sort((a, b) => a.Key.CompareTo(b.Key));

                int covered = CountCoveredWindow(occurrences, counts, window, out int center);

                if (covered > bestCovered)
                {
                    bestCovered = covered;
                    bestCenter = center;
                    bestSection = section;
                    bestFound = found;
                }
            }
        }

        /// <summary>
        /// Walks the occurrences sorted by position as candidate window centers; each window is half-open [key - window, key + window) and the first window with the highest count wins.
        /// </summary>
        private static int CountCoveredWindow(List<KeyValuePair<int, int>> occurrences, int[] counts, int window, out int center)
        {
            int covered = 0;
            center = -1;

            int lo = 0;
            int hi = 0;
            int distinct = 0;
            for (int i = 0; i < occurrences.Count; i++)
            {
                int key = occurrences[i].Key;

                int to = key + window;
                while (hi < occurrences.Count && occurrences[hi].Key < to)
                {
                    if (counts[occurrences[hi].Value]++ == 0)
                        distinct++;
                    hi++;
                }

                int from = key - window;
                while (lo < occurrences.Count && occurrences[lo].Key < from)
                {
                    if (--counts[occurrences[lo].Value] == 0)
                        distinct--;
                    lo++;
                }

                if (distinct > covered)
                {
                    covered = distinct;
                    center = key;
                }
            }

            return covered;
        }

        /// <summary>
        /// Note for a response that contains fallback results; lists the significant words found in no scanned record.
        /// </summary>
        /// <param name="terms">Significant query words.</param>
        /// <param name="foundAnywhere">Per term: found somewhere in the scanned records.</param>
        /// <param name="noun">What was scanned ("document", "session"); names the place the words were not found in.</param>
        public static string BuildNote(IReadOnlyList<string> terms, bool[] foundAnywhere, string noun = "document")
        {
            var missing = new List<string>();
            for (int i = 0; i < terms.Count; i++)
            {
                if (foundAnywhere == null || i >= foundAnywhere.Length || !foundAnywhere[i])
                    missing.Add(terms[i]);
            }

            return BuildNoteForMissing(missing, noun);
        }

        /// <summary>
        /// Note for a response that contains fallback results, built from the words found nowhere — the form a cache can
        /// keep, so the note is rebuilt for whatever page is returned.
        /// </summary>
        public static string BuildNoteForMissing(IReadOnlyList<string> missingTerms, string noun)
        {
            string note = "Results with matched_terms contain only some of the query words.";
            if (missingTerms != null && missingTerms.Count > 0)
                note += " Not found in any " + noun + ": " + string.Join(", ", missingTerms.Select(t => "'" + t + "'")) + ".";
            return note;
        }

        /// <summary>
        /// Drops the trailing 's' of words longer than 4 letters so that a plural query word also finds the singular.
        /// </summary>
        internal static string Stem(string term)
        {
            return term.Length > 4 && term.EndsWith("s", StringComparison.OrdinalIgnoreCase)
                ? term.Substring(0, term.Length - 1)
                : term;
        }

        /// <summary>
        /// First case-insensitive occurrence of <paramref name="value"/> within [start, end) that starts a word.
        /// </summary>
        internal static int IndexOfWordStart(string text, string value, int start, int end)
        {
            int i = start;
            while (i < end && end - i >= value.Length)
            {
                int found = text.IndexOf(value, i, end - i, StringComparison.OrdinalIgnoreCase);
                if (found < 0)
                    return -1;
                if (found == 0 || !char.IsLetterOrDigit(text[found - 1]))
                    return found;
                i = found + 1;
            }
            return -1;
        }

        private static bool IsStopTerm(string token, HashSet<string> extensions)
        {
            if (StopWords.Contains(token) || extensions.Contains(token))
                return true;
            if (token.Length == 1 && char.IsLetter(token[0]))
                return true;
            return token.All(char.IsDigit);
        }

        private static List<KnowledgeSectionRange> SplitSections(string content)
        {
            var sections = new List<KnowledgeSectionRange>();
            int sectionStart = 0;
            int lineStart = 0;
            while (lineStart < content.Length)
            {
                int lineEnd = content.IndexOf('\n', lineStart);
                if (lineEnd < 0)
                    lineEnd = content.Length;

                if (lineStart > sectionStart && IsHeadingAt(content, lineStart, lineEnd))
                {
                    sections.Add(new KnowledgeSectionRange(sectionStart, lineStart));
                    sectionStart = lineStart;
                }
                lineStart = lineEnd + 1;
            }
            sections.Add(new KnowledgeSectionRange(sectionStart, content.Length));
            return sections;
        }

        private static bool IsHeadingAt(string content, int lineStart, int lineEnd)
        {
            int i = lineStart;
            while (i < lineEnd && char.IsWhiteSpace(content[i]))
                i++;
            if (i >= lineEnd || content[i] != '#')
                return false;
            return KnowledgeScorer.IsHeadingLine(content.Substring(i, lineEnd - i).Trim());
        }

        private static string GetSectionHeading(string content, KnowledgeSectionRange section)
        {
            int lineEnd = content.IndexOf('\n', section.Start);
            if (lineEnd < 0 || lineEnd > section.End)
                lineEnd = section.End;
            string firstLine = content.Substring(section.Start, lineEnd - section.Start).Trim();
            return KnowledgeScorer.IsHeadingLine(firstLine) ? firstLine.TrimStart('#').Trim() : null;
        }
    }

    /// <summary>
    /// Character range [Start, End) of one Markdown section in normalized content.
    /// </summary>
    internal readonly struct KnowledgeSectionRange
    {
        public int Start { get; }
        public int End { get; }

        public KnowledgeSectionRange(int start, int end)
        {
            Start = start;
            End = end;
        }
    }

    /// <summary>
    /// Result of <see cref="KnowledgePartialMatcher.Analyze"/> for one file.
    /// </summary>
    internal sealed class KnowledgePartialMatch
    {
        /// <summary>Query words in the best record; 0 when no record reaches the required count.</summary>
        public int WordCount { get; }

        /// <summary>Sections whose record has <see cref="WordCount"/> words.</summary>
        public IReadOnlyList<KnowledgeSectionRange> BestSections { get; }

        /// <summary>Per term: found in the file name.</summary>
        public bool[] InName { get; }

        /// <summary>Per term: found anywhere in the file (name or text).</summary>
        public bool[] PresentTerms { get; }

        public bool IsMatch => WordCount > 0;
        public int SectionCount => BestSections?.Count ?? 0;

        public KnowledgePartialMatch(int wordCount, IReadOnlyList<KnowledgeSectionRange> bestSections, bool[] inName, bool[] presentTerms)
        {
            WordCount = wordCount;
            BestSections = bestSections;
            InName = inName;
            PresentTerms = presentTerms;
        }
    }

    /// <summary>
    /// Snippet center, line, heading and found words of the chosen fallback record.
    /// </summary>
    internal readonly struct KnowledgePartialDetails
    {
        /// <summary>Index in normalized content, or -1 when the record's words are only in the file name.</summary>
        public int CenterIndex { get; }
        public int Line { get; }
        public string Heading { get; }
        public List<string> MatchedTerms { get; }

        public KnowledgePartialDetails(int centerIndex, int line, string heading, List<string> matchedTerms)
        {
            CenterIndex = centerIndex;
            Line = line;
            Heading = heading;
            MatchedTerms = matchedTerms;
        }
    }
}
