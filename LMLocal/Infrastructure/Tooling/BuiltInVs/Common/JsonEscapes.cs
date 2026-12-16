using System;
using System.Collections.Generic;
using System.Text;
using LMLocal.Core.Common;

namespace LMLocal.Infrastructure.Tooling.BuiltInVs.Common
{
    /// <summary>
    /// Detects text that a model passed with one extra level of JSON string escaping (e.g. <c>\"</c> for <c>"</c>), a known failure mode when tool arguments are written from JSON-looking text.
    /// </summary>
    internal static class JsonEscapes
    {
        /// <summary>
        /// Minimum number of extra characters the unescaped text must match beyond the text as sent before it is diagnosed as JSON-escaped: one escaped quote that happens to equal the file's own quote wins a single character and is not a diagnosis.
        /// </summary>
        public const int MinPartialAdvantage = 4;

        /// <summary>
        /// Removes one level of JSON string escaping in a single left-to-right pass: <c>\\</c>, <c>\"</c>, <c>\/</c>, <c>\n</c>, <c>\r</c>, <c>\t</c>. Any other backslash sequence is kept as-is.
        /// </summary>
        public static bool TryUnescape(string text, out string unescaped)
        {
            unescaped = text;
            if (string.IsNullOrEmpty(text) || text.IndexOf('\\') < 0)
                return false;

            var sb = new StringBuilder(text.Length);
            bool changed = false;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c != '\\' || i + 1 >= text.Length)
                {
                    sb.Append(c);
                    continue;
                }

                char next = text[i + 1];
                string replacement;
                switch (next)
                {
                    case '\\': replacement = "\\"; break;
                    case '"': replacement = "\""; break;
                    case '/': replacement = "/"; break;
                    case 'n': replacement = "\n"; break;
                    case 'r': replacement = "\r"; break;
                    case 't': replacement = "\t"; break;
                    default: replacement = null; break;
                }

                if (replacement == null)
                {
                    sb.Append(c);
                    continue;
                }

                sb.Append(replacement);
                changed = true;
                i++;
            }

            if (!changed)
                return false;

            unescaped = sb.ToString();
            return true;
        }

        /// <summary>
        /// Finds the position where <paramref name="unescaped"/> (the text with one level of JSON escaping removed) matches the file further than <paramref name="text"/> as sent, and locates the first place the unescaped text differs from the file. Positions outside the file are skipped; the longest match wins, ties go to the position nearest to <paramref name="startLine"/> and then to the lower one.
        /// </summary>
        public static JsonEscapePartialMatch FindPartialMatch(
            IReadOnlyList<string> fileLines, string text, string unescaped, int startLine, IReadOnlyList<int> positions)
        {
            if (fileLines == null || fileLines.Count == 0 || positions == null)
                return null;

            string[] rawLines = LineSplitter.Split(text);
            string[] unescapedLines = LineSplitter.Split(unescaped);
            if (unescapedLines.Length == 0)
                return null;

            JsonEscapePartialMatch best = null;
            var seen = new HashSet<int>();
            foreach (int position in positions)
            {
                if (position < 1 || position > fileLines.Count || !seen.Add(position))
                    continue;

                int rawPrefix = Compare(fileLines, position, rawLines).Prefix;
                Comparison probe = Compare(fileLines, position, unescapedLines);
                if (probe.FullyMatched || probe.Prefix < rawPrefix + MinPartialAdvantage)
                    continue;

                int distance = Math.Abs(position - startLine);
                bool better = best == null
                              || probe.Prefix > best.Prefix
                              || (probe.Prefix == best.Prefix && distance < Math.Abs(best.Position - startLine))
                              || (probe.Prefix == best.Prefix && distance == Math.Abs(best.Position - startLine) && position < best.Position);
                if (!better)
                    continue;

                best = new JsonEscapePartialMatch
                {
                    Position = position,
                    Prefix = probe.Prefix,
                    Line = probe.Line,
                    Column = probe.Column,
                    FileChar = probe.FileChar,
                    UnescapedChar = probe.UnescapedChar,
                    PastEndOfFile = probe.PastEndOfFile,
                    FileLineCount = fileLines.Count
                };
            }

            return best;
        }

        /// <summary>
        /// Compares the lines of a text with the file from a position on, line by line, and counts the characters that coincide plus one per line break both texts cross.
        /// </summary>
        private static Comparison Compare(IReadOnlyList<string> fileLines, int position, string[] textLines)
        {
            int prefix = 0;
            for (int i = 0; i < textLines.Length; i++)
            {
                int fileIndex = position - 1 + i;
                if (fileIndex >= fileLines.Count)
                    return new Comparison { Prefix = prefix, PastEndOfFile = true, Line = fileIndex };

                LineDifference diff = LineMatcher.FindFirstDifference(fileLines[fileIndex], textLines[i], ignoreIndent: i == 0);
                prefix += diff.Common;

                if (!diff.Equal)
                {
                    return new Comparison
                    {
                        Prefix = prefix,
                        Line = fileIndex + 1,
                        Column = diff.Column,
                        FileChar = diff.FileChar,
                        UnescapedChar = diff.TextChar
                    };
                }

                if (i + 1 < textLines.Length && fileIndex + 1 < fileLines.Count)
                    prefix += 1;
            }

            return new Comparison { Prefix = prefix, FullyMatched = true };
        }

        /// <summary>Outcome of comparing one text with the file from a position: the matched length and, unless the whole text matched, the first difference.</summary>
        private struct Comparison
        {
            public int Prefix;
            public bool FullyMatched;
            public bool PastEndOfFile;
            public int Line;
            public int Column;
            public string FileChar;
            public string UnescapedChar;
        }
    }

    /// <summary>
    /// A position where the text with one level of JSON escaping removed matches the file further than the text as sent, with the first place the unescaped text differs from the file.
    /// </summary>
    internal sealed class JsonEscapePartialMatch
    {
        public int Position { get; set; }
        public int Prefix { get; set; }
        public int Line { get; set; }
        public int Column { get; set; }
        public string FileChar { get; set; }
        public string UnescapedChar { get; set; }
        public bool PastEndOfFile { get; set; }
        public int FileLineCount { get; set; }
    }
}
