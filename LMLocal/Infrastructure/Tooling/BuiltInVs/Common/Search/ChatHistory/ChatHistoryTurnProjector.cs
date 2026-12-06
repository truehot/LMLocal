using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using LMLocal.Core.Common;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Search.Knowledge;

namespace LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Search.ChatHistory
{
    /// <summary>
    /// Reduces a logged message to what is worth searching: the prose, the file paths named there and the title of an attached document.
    /// </summary>
    internal static class ChatHistoryTurnProjector
    {
        /// <summary>Line of the consolidated tool-result dump that lists the files changed in the step.</summary>
        private const string ChangedFilesPrefix = "Changed in this step (re-read before use):";

        /// <summary>Marker the changed-files line puts after a deleted file.</summary>
        private const string DeletedSuffix = " (deleted)";

        /// <summary>File extensions by which a path inside prose is recognised.</summary>
        private const string FileExtensions =
            "csx|cs|md|markdown|jsonl|json|xml|xaml|config|csproj|vcxproj|sln|vsct|" +
            "js|mjs|cjs|jsx|ts|tsx|css|scss|html|htm|razor|cshtml|yml|yaml|txt|sql|ps1|sh";

        private static readonly Regex FilePathRegex = new Regex(
            @"(?<![\w.\-])(?:[\w.\-]+[\\/])*[\w\-]+\.(?:" + FileExtensions + @")\b",
            RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

        /// <summary>
        /// Fills the question side of the turn: the user's own text without fenced blocks, the attached and changed files and the document title.
        /// </summary>
        public static void ProjectQuestion(string raw, ChatHistoryTurn turn)
        {
            if (turn == null)
                return;

            turn.Question = string.Empty;
            turn.QuestionFiles = new List<string>();
            turn.DocTitle = null;

            if (string.IsNullOrEmpty(raw))
                return;

            string text = KnowledgeScorer.NormalizeLineEndings(raw);

            int separator = text.IndexOf(ChatMessagePlaceholders.ToolResultsSeparator, StringComparison.Ordinal);
            if (separator >= 0)
            {
                CollectChangedFiles(text.Substring(separator + ChatMessagePlaceholders.ToolResultsSeparator.Length), turn);
                text = text.Substring(0, separator);
            }

            var documentTitles = new List<string>();
            text = MarkdownCodeBlockFormatter.RemoveCodeBlocks(text, turn.QuestionFiles, documentTitles);

            turn.DocTitle = documentTitles.Count > 0 ? documentTitles[0] : null;
            turn.Question = text.Trim();
        }

        /// <summary>
        /// Fills the answer side of the turn: its prose (every fenced block removed, inline code kept) and the paths the prose names.
        /// </summary>
        public static void ProjectAnswer(string raw, ChatHistoryTurn turn)
        {
            if (turn == null)
                return;

            turn.Answer = string.Empty;
            turn.AnswerFiles = new List<string>();

            if (string.IsNullOrEmpty(raw))
                return;

            turn.Answer = MarkdownCodeBlockFormatter.RemoveCodeBlocks(KnowledgeScorer.NormalizeLineEndings(raw)).Trim();
            CollectPaths(turn.Answer, turn.AnswerFiles);
        }

        /// <summary>
        /// Adds the files of the "Changed in this step" line of a consolidated tool-result dump; a path marked deleted is recorded as removed, not as changed.
        /// </summary>
        private static void CollectChangedFiles(string dump, ChatHistoryTurn turn)
        {
            if (string.IsNullOrEmpty(dump))
                return;

            foreach (string rawLine in dump.Split('\n'))
            {
                string line = rawLine.Trim();
                if (!line.StartsWith(ChangedFilesPrefix, StringComparison.Ordinal))
                    continue;

                string list = line.Substring(ChangedFilesPrefix.Length).Trim();
                foreach (string item in list.Split(','))
                {
                    string path = item.Trim();
                    bool deleted = path.EndsWith(DeletedSuffix, StringComparison.Ordinal);
                    if (deleted)
                        path = path.Substring(0, path.Length - DeletedSuffix.Length).Trim();

                    AddUnique(turn.QuestionFiles, path);

                    if (deleted)
                        AddUnique(turn.DeletedFiles, path);
                    else
                        AddUnique(turn.ChangedFiles, path);
                }
            }
        }

        /// <summary>
        /// Adds the file paths that appear in prose, in order of first appearance and without duplicates.
        /// </summary>
        private static void CollectPaths(string text, List<string> files)
        {
            if (string.IsNullOrEmpty(text))
                return;

            foreach (Match match in FilePathRegex.Matches(text))
                AddUnique(files, match.Value);
        }

        private static void AddUnique(List<string> files, string path)
        {
            if (string.IsNullOrEmpty(path))
                return;

            foreach (string existing in files)
            {
                if (string.Equals(existing, path, StringComparison.OrdinalIgnoreCase))
                    return;
            }

            files.Add(path);
        }
    }
}
