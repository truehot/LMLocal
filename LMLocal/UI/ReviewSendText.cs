using LMLocal.Core.Common;

namespace LMLocal
{
    /// <summary>Text a review card sends to the chat: the selection, or the whole file, as a fenced block with its path.</summary>
    internal static class ReviewSendText
    {
        /// <summary>Selection when it holds more than whitespace, else the whole file; null when both are empty.</summary>
        internal static string Build(string selected, string fullText, string fullPath, string relativePath)
        {
            string content = !string.IsNullOrWhiteSpace(selected) ? selected : fullText;
            if (string.IsNullOrWhiteSpace(content))
                return null;

            return MarkdownCodeBlockFormatter.FormatFileAsMarkdown(content, fullPath, relativePath);
        }
    }
}
