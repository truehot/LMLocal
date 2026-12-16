using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Newtonsoft.Json;

namespace LMLocal.Infrastructure.Tooling.BuiltInVs.Common
{
    /// <summary>
    /// Shared helpers for file editing tools (replace_file_lines, insert_file_lines).
    /// </summary>
    internal static class LineMatcher
    {
        /// <summary>
        /// Number of lines to search around the expected position when a mismatch occurs.
        /// </summary>
        public const int MaxSearchWindowLines = 50;

        /// <summary>
        /// Maximum number of empty lines a file tool may append to reach a position past the end of the file.
        /// </summary>
        public const int MaxPaddingLines = 50;

        /// <summary>
        /// Number of surrounding lines included in each candidate's Text for context.
        /// </summary>
        public const int CandidateContextLines = 2;

        /// <summary>
        /// Compares two lines with trailing whitespace ignored.
        /// </summary>
        public static bool LinesEqual(string a, string b) => a.TrimEnd() == b.TrimEnd();

        /// <summary>
        /// Compares two lines ignoring leading and trailing whitespace. Used for the first line of old_lines as a fallback when models omit the initial indentation.
        /// </summary>
        public static bool LinesEqualIgnoringLeadingWhitespace(string a, string b) => a.TrimStart().TrimEnd() == b.TrimStart().TrimEnd();

        /// <summary>
        /// Canonical comparison for MATCHING.
        /// </summary>
        public static bool LinesEqualCanonical(string a, string b) => CharacterMap.Canonicalize(a).TrimEnd() == CharacterMap.Canonicalize(b).TrimEnd();

        /// <summary>
        /// Canonical comparison of the first block line with leading indentation ignored — the canonical analogue of <see cref="LinesEqualIgnoringLeadingWhitespace"/> (both sides trimmed, i.e. <c>Trim()</c>).
        /// </summary>
        public static bool LinesEqualCanonicalIgnoringLeadingWhitespace(string a, string b)
            => CharacterMap.Canonicalize(a).Trim() == CharacterMap.Canonicalize(b).Trim();

        /// <summary>
        /// EXACT canonical equality (no <c>TrimEnd</c>), used by restore only.
        /// </summary>
        public static bool LinesEqualCanonicalExact(string a, string b)
            => CharacterMap.Canonicalize(a) == CharacterMap.Canonicalize(b);

        /// <summary>
        /// Searches for a single line in the file lines within ±SearchWindow of aroundLine. Returns 1-indexed line numbers of all matches.
        /// </summary>
        public static List<int> FindMatches(List<string> lines, string line, int aroundLine)
        {
            int lower = Math.Max(0, aroundLine - 1 - MaxSearchWindowLines);
            int upper = Math.Min(lines.Count - 1, aroundLine - 1 + MaxSearchWindowLines);
            var result = new List<int>();
            for (int i = lower; i <= upper; i++)
            {
                if (LinesEqual(lines[i], line)) result.Add(i + 1); // 1-indexed
            }
            return result;
        }

        /// <summary>
        /// Canonical variant of <see cref="FindMatches"/>, used by insert_file_lines as the last resort before giving up on <c>expected_line</c>.
        /// </summary>
        public static List<int> FindMatchesCanonical(List<string> lines, string line, int aroundLine)
        {
            int lower = Math.Max(0, aroundLine - 1 - MaxSearchWindowLines);
            int upper = Math.Min(lines.Count - 1, aroundLine - 1 + MaxSearchWindowLines);
            var result = new List<int>();
            for (int i = lower; i <= upper; i++)
            {
                if (LinesEqualCanonical(lines[i], line)) result.Add(i + 1); // 1-indexed
            }
            return result;
        }

        /// <summary>
        /// Builds candidate entries with surrounding context lines for each position.
        /// </summary>
        public static List<LineCandidate> BuildCandidates(List<string> lines, List<int> positions, int blockLength = 1)
        {
            var result = new List<LineCandidate>();
            foreach (int p in positions)
            {
                int from = Math.Max(0, p - 1 - CandidateContextLines);
                int to = Math.Min(lines.Count - 1, p - 1 + blockLength - 1 + CandidateContextLines);
                var sb = new System.Text.StringBuilder();
                for (int i = from; i <= to; i++)
                {
                    if (sb.Length > 0) sb.Append('\n');
                    sb.Append(lines[i]);
                }
                result.Add(new LineCandidate { StartLine = p, Text = sb.ToString() });
            }
            return result;
        }

        /// <summary>
        /// Picks the position whose block matches the most leading lines of oldLines (ties: nearest to startLine, then the lower one)
        /// and describes where it first differs. Lines are compared canonically, so characters that matching already normalizes are never reported.
        /// </summary>
        public static (int bestPosition, string description) DescribeClosestMismatch(
            List<string> lines, string[] oldLines, List<int> positions, int startLine)
        {
            int best = positions[0], bestPrefix = -1;
            foreach (int p in positions)
            {
                int prefix = 0;
                while (prefix < oldLines.Length && p - 1 + prefix < lines.Count
                       && LinesEqualCanonical(lines[p - 1 + prefix], oldLines[prefix]))
                    prefix++;
                if (prefix > bestPrefix || (prefix == bestPrefix && Math.Abs(p - startLine) < Math.Abs(best - startLine)))
                {
                    best = p;
                    bestPrefix = prefix;
                }
            }

            if (bestPrefix >= oldLines.Length)
                return (best, null);

            int lineInBlock = bestPrefix + 1;
            int fileLine = best + bestPrefix;
            string head = $"Closest match starts at line {best}: line {lineInBlock} of old_lines (file line {fileLine})";
            if (fileLine > lines.Count)
                return (best, $"{head} is past the end of the file ({lines.Count} lines).");

            LineDifference diff = FindFirstDifference(lines[fileLine - 1], oldLines[bestPrefix], ignoreIndent: false);
            if (diff.Equal)
                return (best, $"{head} differs only in how its characters are composed (Unicode normalization).");

            return (best, $"{head} differs at column {diff.Column}: the file has {diff.FileChar}, old_lines has {diff.TextChar}.");
        }

        /// <summary>
        /// Printable ASCII as a literal with its code, anything else (spaces, controls, non-ASCII) as a code only.
        /// </summary>
        private static string DescribeChar(string text, int index)
        {
            if (index >= text.Length)
                return "end of line";
            int code = char.IsHighSurrogate(text[index]) && index + 1 < text.Length && char.IsLowSurrogate(text[index + 1])
                ? char.ConvertToUtf32(text[index], text[index + 1])
                : text[index];
            return code >= 0x21 && code <= 0x7E ? $"'{(char)code}' (U+{code:X4})" : $"U+{code:X4}";
        }

        /// <summary>
        /// First difference of two lines compared canonically, trailing whitespace ignored and leading whitespace too when <paramref name="ignoreIndent"/>. Column and characters refer to the lines as given, not to their canonical form, so a character that canonicalization lengthens or deletes does not shift the column and a surrogate pair is described as one code point.
        /// </summary>
        public static LineDifference FindFirstDifference(string fileLine, string textLine, bool ignoreIndent)
        {
            CanonicalLine file = CanonicalLine.Build(fileLine, ignoreIndent);
            CanonicalLine text = CanonicalLine.Build(textLine, ignoreIndent);

            int common = 0;
            while (common < file.Text.Length && common < text.Text.Length && file.Text[common] == text.Text[common])
                common++;

            if (common == file.Text.Length && common == text.Text.Length)
                return new LineDifference { Equal = true, Common = common };

            return new LineDifference
            {
                Common = Math.Min(file.ElementStartAt(common), text.ElementStartAt(common)),
                Column = file.ColumnAt(common),
                FileChar = file.DescribeAt(common),
                TextChar = text.DescribeAt(common)
            };
        }

        /// <summary>
        /// A line in canonical form with, for every canonical character, the span of the original line its text element (a code point with its combining marks) came from.
        /// </summary>
        private sealed class CanonicalLine
        {
            private string _original;
            private int[] _starts;
            private int[] _ends;
            private int _offset;
            private int _end;

            public string Text { get; private set; }

            /// <summary>Deletes and maps characters first, then applies NFC element by element, so every canonical character maps back to an original span; printable ASCII maps one to one.</summary>
            public static CanonicalLine Build(string line, bool ignoreIndent)
            {
                line = line ?? string.Empty;
                if (IsPlainAscii(line))
                {
                    string trimmed = line.TrimEnd();
                    int start = ignoreIndent ? trimmed.Length - trimmed.TrimStart().Length : 0;
                    return new CanonicalLine { _original = line, _offset = start, _end = trimmed.Length, Text = trimmed.Substring(start) };
                }

                string mapped = CharacterMap.MapWithOrigins(line, out int[] mappedOrigins);
                var starts = new List<int>();
                var ends = new List<int>();
                var canonicals = new List<string>();
                TextElementEnumerator elements = StringInfo.GetTextElementEnumerator(mapped);
                while (elements.MoveNext())
                {
                    string element = elements.GetTextElement();
                    int lastOrigin = mappedOrigins[elements.ElementIndex + element.Length - 1];
                    starts.Add(mappedOrigins[elements.ElementIndex]);
                    ends.Add(lastOrigin + (char.IsSurrogatePair(line, lastOrigin) ? 2 : 1));
                    canonicals.Add(CharacterMap.Canonicalize(element));
                }

                int last = canonicals.Count - 1;
                while (last >= 0 && string.IsNullOrWhiteSpace(canonicals[last]))
                    last--;

                int first = 0;
                if (ignoreIndent)
                {
                    while (first <= last && string.IsNullOrWhiteSpace(canonicals[first]))
                        first++;
                }

                var sb = new StringBuilder();
                var charStarts = new List<int>();
                var charEnds = new List<int>();
                for (int i = first; i <= last; i++)
                {
                    sb.Append(canonicals[i]);
                    for (int k = 0; k < canonicals[i].Length; k++)
                    {
                        charStarts.Add(starts[i]);
                        charEnds.Add(ends[i]);
                    }
                }

                int end = last >= 0 ? ends[last] : 0;
                return new CanonicalLine { _original = line, _starts = charStarts.ToArray(), _ends = charEnds.ToArray(), _end = end, Text = sb.ToString() };
            }

            /// <summary>1-based column in the original line of the span the canonical character at <paramref name="index"/> came from; past the end, the column after the last kept span.</summary>
            public int ColumnAt(int index) => (index < Text.Length ? StartOf(index) : _end) + 1;

            /// <summary>Index of the first canonical character that comes from the same original span as the one at <paramref name="index"/>, so a partly matched span is not counted.</summary>
            public int ElementStartAt(int index)
            {
                if (index >= Text.Length)
                    return index;

                while (index > 0 && StartOf(index - 1) == StartOf(index))
                    index--;
                return index;
            }

            /// <summary>Every code point of the original span behind the canonical character at <paramref name="index"/>, or "end of line".</summary>
            public string DescribeAt(int index)
            {
                if (index >= Text.Length)
                    return "end of line";

                int start = StartOf(index);
                string span = _original.Substring(start, EndOf(index) - start);
                var parts = new List<string>();
                for (int i = 0; i < span.Length; i += char.IsSurrogatePair(span, i) ? 2 : 1)
                    parts.Add(DescribeChar(span, i));
                return string.Join(" ", parts);
            }

            private int StartOf(int index) => _starts == null ? _offset + index : _starts[index];

            private int EndOf(int index) => _ends == null ? _offset + index + 1 : _ends[index];

            private static bool IsPlainAscii(string line)
            {
                foreach (char c in line)
                {
                    if ((c < 0x20 && c != '\t') || c > 0x7E)
                        return false;
                }
                return true;
            }
        }
    }

    /// <summary>
    /// Outcome of <see cref="LineMatcher.FindFirstDifference"/>: whether the lines are canonically equal, how many canonical characters coincide and, when not equal, where they first differ.
    /// </summary>
    internal struct LineDifference
    {
        public bool Equal;

        /// <summary>Canonical characters that coincide before the difference.</summary>
        public int Common;

        /// <summary>1-based column of the difference in the file line as given.</summary>
        public int Column;

        public string FileChar;
        public string TextChar;
    }

    /// <summary>
    /// Represents a candidate line position returned when the tool finds multiple possible matches for old_lines / expected_line.
    /// </summary>
    internal class LineCandidate
    {
        [JsonProperty("start_line")]
        public int StartLine { get; set; }

        [JsonProperty("text")]
        public string Text { get; set; }
    }
}
