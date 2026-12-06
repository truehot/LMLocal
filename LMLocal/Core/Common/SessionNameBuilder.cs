using System;
using System.Collections.Generic;
using System.Linq;

namespace LMLocal.Core.Common
{
    /// <summary>
    /// Builds the session name shown in the chat history and in the usage stats: the title of an attached Markdown document and the user's own words.
    /// </summary>
    internal static class SessionNameBuilder
    {
        /// <summary>Longest name built from one part, in characters.</summary>
        public const int MaxNameLength = 150;

        /// <summary>Longest title or words when the name holds both, and longest line of a shortened name, in characters.</summary>
        public const int MaxPartLength = 75;

        /// <summary>Mark put between the document title and the user words.</summary>
        private const string PartSeparator = " · ";

        private static readonly char[] PathSeparators = { '/', '\\' };

        /// <summary>
        /// Name built from the words of the first or of the last message that has any; empty when no message yields a name.
        /// </summary>
        public static string Build(IReadOnlyList<string> messages, bool fromLastMessage)
        {
            string words = null;
            string title = null;
            string filePath = null;

            foreach (string message in fromLastMessage ? messages.Reverse() : messages)
            {
                var filePaths = new List<string>();
                var titles = new List<string>();
                string text = MarkdownCodeBlockFormatter.RemoveCodeBlocks(RemoveToolResults(message), filePaths, titles).Trim();

                if (words == null && text.Length > 0)
                    words = text;

                title = title ?? titles.LastOrDefault();
                filePath = filePath ?? filePaths.LastOrDefault();

                if (words != null && (title != null || !fromLastMessage))
                    break;
            }

            if (words != null && title != null)
                return PromptText.Truncate(title, MaxPartLength) + PartSeparator + PromptText.Truncate(words, MaxPartLength);

            return PromptText.Excerpt(words ?? title ?? FileNameOf(filePath), MaxNameLength, MaxPartLength);
        }

        private static string RemoveToolResults(string message)
        {
            int index = message?.IndexOf(ChatMessagePlaceholders.ToolResultsSeparator, StringComparison.Ordinal) ?? -1;
            return index < 0 ? message : message.Substring(0, index);
        }

        private static string FileNameOf(string path)
        {
            return path?.Substring(path.LastIndexOfAny(PathSeparators) + 1);
        }
    }
}
