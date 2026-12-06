using System;
using System.Collections.Generic;
using System.Linq;

namespace LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Search.ChatHistory
{
    /// <summary>
    /// Files of one search result: the ones the turn created or changed, and the ones it only read or named.
    /// </summary>
    internal sealed class ChatHistoryFileSelection
    {
        /// <summary>Files the turn changed, capped; null when it changed nothing.</summary>
        public List<string> Changed { get; set; }

        /// <summary>Number of changed files, when more of them exist than <see cref="Changed"/> lists; otherwise null.</summary>
        public int? ChangedTotal { get; set; }

        /// <summary>Other files the turn worked with, capped; null when there are none.</summary>
        public List<string> Context { get; set; }
    }

    /// <summary>
    /// Builds the file fields of one search result: the files the turn changed and the rest, those matching the query first.
    /// </summary>
    internal static class ChatHistoryFileList
    {
        /// <summary>Maximum number of changed files listed in one result.</summary>
        public const int MaxChangedFiles = 5;

        /// <summary>Maximum number of unchanged files listed next to the changed ones.</summary>
        public const int MaxContextFiles = 3;

        /// <summary>Maximum number of files listed when the turn changed nothing, so one result still shows the whole picture.</summary>
        public const int MaxContextFilesWithoutChanges = 8;

        /// <summary>
        /// Files of the matched turn split into the changed and the remaining ones; null when the turn left no file behind.
        /// </summary>
        public static ChatHistoryFileSelection Build(ChatHistorySession session, ChatHistoryTurn turn, ChatHistoryQuery query)
        {
            if (turn == null)
                return null;

            List<string> turnFiles = CollectTurnFiles(turn);
            List<string> current = ResolveBareNames(CollectCurrentFiles(session, turn), turnFiles);

            List<string> changedSource = CollectChangedFiles(turn);
            List<string> changed = Rank(changedSource, changedSource, turn, query);
            List<string> context = Rank(turnFiles, current, turn, query);

            context.RemoveAll(path => Contains(changed, path));

            List<string> changedFiles = Take(changed, MaxChangedFiles);
            List<string> contextFiles = Take(context, changed.Count > 0 ? MaxContextFiles : MaxContextFilesWithoutChanges);

            if (changedFiles == null && contextFiles == null)
                return null;

            return new ChatHistoryFileSelection
            {
                Changed = changedFiles,
                ChangedTotal = changed.Count > MaxChangedFiles ? changed.Count : (int?)null,
                Context = contextFiles
            };
        }

        /// <summary>
        /// Files in result order: those whose path word starts with a query word first, deleted ones dropped, duplicates by path collapsed.
        /// </summary>
        private static List<string> Rank(List<string> candidates, List<string> files, ChatHistoryTurn turn, ChatHistoryQuery query)
        {
            var ranked = new List<string>();

            if (files == null)
                return ranked;

            foreach (string path in LiftByQuery(candidates, files, query?.FileTerms))
            {
                if (!IsDeleted(turn, path))
                    AddUnique(ranked, path);
            }

            return ranked;
        }

        /// <summary>
        /// The first <paramref name="max"/> files, or null when there are none.
        /// </summary>
        private static List<string> Take(List<string> files, int max)
        {
            if (files.Count == 0)
                return null;

            return files.Count <= max ? files : files.GetRange(0, max);
        }

        /// <summary>
        /// Files the turn created or changed, in order of first appearance.
        /// </summary>
        private static List<string> CollectChangedFiles(ChatHistoryTurn turn)
        {
            var files = new List<string>();

            Append(files, turn.ChangedFiles);

            return files;
        }

        /// <summary>
        /// Files the result has always listed: the session's first question (the topic), then the matched turn's inserted files and the files its answer names.
        /// </summary>
        private static List<string> CollectCurrentFiles(ChatHistorySession session, ChatHistoryTurn turn)
        {
            var files = new List<string>();

            if (session != null && session.Turns.Count > 0)
                Append(files, session.Turns[0].QuestionFiles);

            Append(files, turn.QuestionFiles);
            Append(files, turn.AnswerFiles);

            return files;
        }

        /// <summary>
        /// Files the turn's own calls touched, in order of first appearance.
        /// </summary>
        private static List<string> CollectTurnFiles(ChatHistoryTurn turn)
        {
            var files = new List<string>();

            Append(files, turn.QuestionFiles);
            Append(files, turn.ToolFiles);

            return files;
        }

        /// <summary>
        /// Replaces a bare name by the path of the turn when exactly one of its files ends with that name.
        /// </summary>
        private static List<string> ResolveBareNames(List<string> files, List<string> turnFiles)
        {
            var resolved = new List<string>(files.Count);

            foreach (string path in files)
            {
                string match = ChatHistoryPathMatcher.IsBareName(path) ? FindSingleMatch(path, turnFiles) : null;
                AddUnique(resolved, match ?? path);
            }

            return resolved;
        }

        /// <summary>
        /// The only turn file ending with the bare name, or null when none or several do — then the name is left as it is.
        /// </summary>
        private static string FindSingleMatch(string bareName, List<string> turnFiles)
        {
            string match = null;

            foreach (string path in turnFiles)
            {
                if (!ChatHistoryPathMatcher.SameFile(path, bareName))
                    continue;

                if (match != null)
                    return null;

                match = path;
            }

            return match;
        }

        /// <summary>
        /// Puts the candidates whose path words start with a query word first, most matched words on top; without a match the current order stands.
        /// </summary>
        private static List<string> LiftByQuery(List<string> turnFiles, List<string> current, string[] terms)
        {
            if (terms == null || terms.Length == 0)
                return current;

            var candidates = new List<string>(turnFiles);
            foreach (string path in current)
                AddUnique(candidates, path);

            var matched = new List<KeyValuePair<string, int>>();
            foreach (string path in candidates)
            {
                int count = MatchedTermCount(path, terms);
                if (count > 0)
                    matched.Add(new KeyValuePair<string, int>(path, count));
            }

            if (matched.Count == 0)
                return current;

            var ranked = new List<string>();
            foreach (var pair in matched.OrderByDescending(p => p.Value))
                AddUnique(ranked, pair.Key);

            foreach (string path in current)
                AddUnique(ranked, path);

            return ranked;
        }

        private static int MatchedTermCount(string path, string[] terms)
        {
            string[] words = ChatHistoryPathMatcher.Words(path);
            int count = 0;

            foreach (string term in terms)
            {
                foreach (string word in words)
                {
                    if (!word.StartsWith(term, StringComparison.OrdinalIgnoreCase))
                        continue;

                    count++;
                    break;
                }
            }

            return count;
        }

        private static bool IsDeleted(ChatHistoryTurn turn, string path)
        {
            if (turn.DeletedFiles == null)
                return false;

            foreach (string deleted in turn.DeletedFiles)
            {
                if (ChatHistoryPathMatcher.SameFile(deleted, path))
                    return true;
            }

            return false;
        }

        private static void Append(List<string> files, List<string> source)
        {
            if (source == null)
                return;

            foreach (string path in source)
                AddUnique(files, path);
        }

        private static void AddUnique(List<string> paths, string path)
        {
            if (string.IsNullOrEmpty(path) || Contains(paths, path))
                return;

            paths.Add(path);
        }

        private static bool Contains(List<string> paths, string path)
        {
            foreach (string existing in paths)
            {
                if (ChatHistoryPathMatcher.SameFile(existing, path))
                    return true;
            }

            return false;
        }
    }
}
