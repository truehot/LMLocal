using System;
using System.Collections.Generic;

namespace LMLocal.Core.Common
{
    /// <summary>
    /// Truncation and line rules for text read from the chat log and shown in the UI (session name, search heading).
    /// </summary>
    public static class PromptText
    {
        /// <summary>Mark put between the first and the last line of a shortened text.</summary>
        public const string LineBreakMark = " … ";

        /// <summary>
        /// Truncates <paramref name="content"/> to <paramref name="maxLength"/> chars, appending an ellipsis when truncated.
        /// </summary>
        public static string Truncate(string content, int maxLength)
        {
            if (string.IsNullOrEmpty(content)) return string.Empty;
            if (maxLength < 0) throw new ArgumentOutOfRangeException(nameof(maxLength));

            return content.Length > maxLength
                ? content.Substring(0, maxLength) + "..."
                : content;
        }

        /// <summary>
        /// Shortens text read from the chat log to <paramref name="maxLength"/> chars: the whole text when it fits,
        /// otherwise its first and last line, each cut at <paramref name="maxLineLength"/>; text of one line alone is cut
        /// at <paramref name="maxLength"/>. Empty lines and rule lines are no text of their own.
        /// </summary>
        public static string Excerpt(string content, int maxLength, int maxLineLength)
        {
            if (maxLength < 0) throw new ArgumentOutOfRangeException(nameof(maxLength));
            if (maxLineLength < 0) throw new ArgumentOutOfRangeException(nameof(maxLineLength));

            string text = NormalizeText(content);
            if (text.Length == 0)
                return string.Empty;

            if (text.Length <= maxLength)
                return text;

            List<string> lines = SplitTextLines(text);
            if (lines.Count < 2)
                return Truncate(text, maxLength);

            string first = lines[0].Length <= maxLineLength ? lines[0] : lines[0].Substring(0, maxLineLength);
            return first + LineBreakMark + Truncate(lines[lines.Count - 1], maxLineLength);
        }

        /// <summary>
        /// The text with its line breaks normalized to '\n' and the surrounding whitespace removed; empty for a whitespace-only text.
        /// </summary>
        public static string NormalizeText(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return string.Empty;

            return text.Replace("\r\n", "\n").Replace('\r', '\n').Trim();
        }

        /// <summary>
        /// True for a line that only draws a rule or a table separator, so it is no text of its own.
        /// </summary>
        public static bool IsSeparatorLine(string line)
        {
            if (string.IsNullOrEmpty(line))
                return false;

            foreach (char c in line)
            {
                if (c != '-' && c != '|' && c != ':' && c != '=' && c != '*' && c != '_' && c != ' ')
                    return false;
            }

            return true;
        }

        /// <summary>
        /// Non-empty lines of the text, rules and table separators skipped.
        /// </summary>
        private static List<string> SplitTextLines(string text)
        {
            var lines = new List<string>();

            foreach (string rawLine in text.Split('\n'))
            {
                string line = rawLine.Trim();
                if (line.Length == 0 || IsSeparatorLine(line))
                    continue;

                lines.Add(line);
            }

            return lines;
        }
    }
}
