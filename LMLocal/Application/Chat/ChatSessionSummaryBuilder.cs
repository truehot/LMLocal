using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LMLocal.Application.Solutions;
using LMLocal.Core.Common;
using LMLocal.Core.Models;

namespace LMLocal.Application.Chat
{
    /// <summary>
    /// Projects raw, already-parsed chat logs into the lightweight session summaries shown in the chat history
    /// dialog.
    /// </summary>
    internal static class ChatSessionSummaryBuilder
    {
        private const string UserRole = "user";
        private const string AssistantRole = "assistant";

        /// <summary>
        /// The cards of the sessions with the most recent activity first, at most <paramref name="limit"/> of them.
        /// </summary>
        public static List<ChatSessionSummary> Order(IEnumerable<ChatSessionSummary> summaries, int limit = ChatLogConstants.DefaultSessionListLimit)
        {
            if (summaries == null || limit <= 0)
                return new List<ChatSessionSummary>();

            return summaries
                .OrderByDescending(summary => summary.Timestamp, StringComparer.Ordinal)
                .ThenByDescending(summary => summary.SessionId, StringComparer.Ordinal)
                .Take(limit)
                .ToList();
        }

        /// <summary>
        /// Builds one summary from a single session whose entries are already in chronological order, so the model list is a plain dedupe and needs no timestamp bookkeeping; null for a session without entries.
        /// </summary>
        public static ChatSessionSummary BuildOne(ChatSessionLog log)
        {
            if (log?.Entries == null || log.Entries.Count == 0)
                return null;

            var userTexts = new List<string>();
            var serviceTexts = new List<string>();
            DateTime lastActivity = DateTime.MinValue;
            var models = new List<string>();
            var seenModels = new HashSet<string>(StringComparer.Ordinal);

            foreach (var entry in log.Entries)
            {
                if (entry?.Message == null)
                    continue;

                if (entry.TimestampUtc > lastActivity)
                    lastActivity = entry.TimestampUtc;

                string role = entry.Message.Role ?? string.Empty;

                if (string.Equals(role, UserRole, StringComparison.OrdinalIgnoreCase))
                {
                    string text = (!string.IsNullOrWhiteSpace(entry.Message.DisplayText)
                        ? entry.Message.DisplayText
                        : ContentTextExtractor.ExtractTextContent(entry.Message.Content)).Trim();

                    if (text.Length == 0)
                        continue;

                    if (ChatMessagePlaceholders.IsServiceText(text))
                        serviceTexts.Add(text);
                    else
                        userTexts.Add(text);
                }
                else if (string.Equals(role, AssistantRole, StringComparison.OrdinalIgnoreCase))
                {
                    string modelId = entry.Message.ModelId;
                    if (!string.IsNullOrWhiteSpace(modelId) && seenModels.Add(modelId))
                        models.Add(modelId);
                }
            }

            return new ChatSessionSummary
            {
                SessionId = log.SessionId ?? string.Empty,
                Prompt = BuildName(userTexts, serviceTexts),
                Timestamp = lastActivity == DateTime.MinValue ? string.Empty : lastActivity.ToString("o"),
                MessageCount = log.Entries.Count,
                Models = models,
                Solution = SolutionOf(log.Info)
            };
        }

        /// <summary>
        /// The solution of the card, read off the first line of the session; null when the session records none.
        /// </summary>
        private static SolutionIdentity SolutionOf(ChatSessionInfo info)
        {
            string path = info?.Solution;

            if (string.IsNullOrWhiteSpace(path))
                return null;

            SolutionReference reference = ToReference(path);

            return SolutionGroups.Create(new[] { reference }).Resolve(reference);
        }

        /// <summary>
        /// A recorded solution path is either the .sln file or, for a folder opened without one, the folder itself.
        /// </summary>
        private static SolutionReference ToReference(string solutionPath)
        {
            string path = solutionPath.Trim().TrimEnd('\\', '/');

            return path.EndsWith(".sln", StringComparison.OrdinalIgnoreCase)
                ? new SolutionReference(Path.GetDirectoryName(path), path)
                : new SolutionReference(path, null);
        }

        /// <summary>
        /// The name the card shows: built from the words and the last attached document of the session, and from the
        /// service texts only for a compacted session the user never wrote in, where an empty name would be worse.
        /// </summary>
        private static string BuildName(List<string> userTexts, List<string> serviceTexts)
        {
            string name = SessionNameBuilder.Build(userTexts, fromLastMessage: true);

            return name.Length > 0 ? name : SessionNameBuilder.Build(serviceTexts, fromLastMessage: true);
        }
    }
}
