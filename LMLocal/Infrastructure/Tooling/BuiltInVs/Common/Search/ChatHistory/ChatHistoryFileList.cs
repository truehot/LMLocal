using System;
using System.Collections.Generic;
using System.Linq;

namespace LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Search.ChatHistory
{
    /// <summary>
    /// Builds the files field of one search result: the files the turn was about, bare names restored to their path from the turn's calls,
    /// and the files with a path word starting with a query word first.
    /// </summary>
    internal static class ChatHistoryFileList
    {
        /// <summary>
        /// Files of the matched turn, capped; null when the turn left no file behind.
        /// </summary>
        public static List<string> Build(ChatHistorySession session, ChatHistoryTurn turn, ChatHistoryQuery query)
        {
            if (turn == null)
                return null;

            List<string> turnFiles = CollectTurnFiles(turn);
            List<string> current = ResolveBareNames(CollectCurrentFiles(session, turn), turnFiles);
            List<string> ranked = LiftByQuery(turnFiles, current, query?.FileTerms);

            var files = new List<string>(ranked.Count);
            foreach (string path in ranked)
            {
                if (!IsDeleted(turn, path))
                    AddUnique(files, path);
            }

            if (files.Count > ChatHistoryScorer.MaxFilesInResult)
                files = files.Take(ChatHistoryScorer.MaxFilesInResult).ToList();

            return files.Count == 0 ? null : files;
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
