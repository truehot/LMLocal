using System;
using System.Collections.Generic;
using System.Text;

namespace LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Search.ChatHistory
{
    /// <summary>
    /// Compares the file paths a chat log mixes: the same file appears as a full path, as a bare name from the answer, and with either slash.
    /// </summary>
    internal static class ChatHistoryPathMatcher
    {
        /// <summary>
        /// True when both spellings denote the same file: equal up to case and slash direction, or one ending with the other on a folder boundary.
        /// </summary>
        public static bool SameFile(string a, string b)
        {
            if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b))
                return false;

            string left = Normalize(a);
            string right = Normalize(b);

            if (string.Equals(left, right, StringComparison.Ordinal))
                return true;

            return EndsWithSegment(left, right) || EndsWithSegment(right, left);
        }

        /// <summary>
        /// True when a path carries no folder — a file named in prose or in an answer.
        /// </summary>
        public static bool IsBareName(string path)
        {
            return !string.IsNullOrEmpty(path) && path.IndexOf('/') < 0 && path.IndexOf('\\') < 0;
        }

        /// <summary>
        /// Words a path is made of, lower case: split at separators and inside camelCase, so a query word can be matched against any of them by its start.
        /// </summary>
        public static string[] Words(string path)
        {
            var words = new List<string>();
            var current = new StringBuilder();

            if (string.IsNullOrEmpty(path))
                return words.ToArray();

            for (int i = 0; i < path.Length; i++)
            {
                char c = path[i];

                if (!char.IsLetterOrDigit(c))
                {
                    Flush(words, current);
                    continue;
                }

                if (current.Length > 0 && char.IsUpper(c))
                {
                    char previous = current[current.Length - 1];
                    bool afterLower = char.IsLower(previous) || char.IsDigit(previous);
                    bool acronymEnds = char.IsUpper(previous) && i + 1 < path.Length && char.IsLower(path[i + 1]);

                    if (afterLower || acronymEnds)
                        Flush(words, current);
                }

                current.Append(c);
            }

            Flush(words, current);
            return words.ToArray();
        }

        private static void Flush(List<string> words, StringBuilder current)
        {
            if (current.Length == 0)
                return;

            words.Add(current.ToString().ToLowerInvariant());
            current.Clear();
        }

        private static string Normalize(string path)
        {
            return path.Trim().Replace('\\', '/').ToLowerInvariant();
        }

        private static bool EndsWithSegment(string path, string tail)
        {
            return path.Length > tail.Length
                && path[path.Length - tail.Length - 1] == '/'
                && path.EndsWith(tail, StringComparison.Ordinal);
        }
    }
}
