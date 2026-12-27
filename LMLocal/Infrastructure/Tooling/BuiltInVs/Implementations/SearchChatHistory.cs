using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Core.Common;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Abstractions;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Parameters;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Search.ChatHistory;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Search.Knowledge;
using Microsoft.VisualStudio.Threading;
using static LMLocal.Core.Common.Pluralizer;

namespace LMLocal.Infrastructure.Tooling.BuiltInVs.Implementations
{
    /// <summary>
    /// Deterministic search over past chat-history sessions.
    /// </summary>
    internal interface ISearchChatHistory : IBuiltInTool
    {
    }

    internal class SearchChatHistory : ISearchChatHistory
    {
        private const int DefaultMaxResults = 3;
        private const int MaxMaxResults = 5;

        /// <summary>
        /// Version of the projected-session cache: the projection now carries the turn's changed files and the title of an attached document, so an entry of an older build must not be reused.
        /// </summary>
        internal const string SessionsCacheKey = "chat_history_sessions|v4";

        /// <summary>
        /// Upper bound on the number of chats projected and scored per search: the scan stops here, so only the newest chats of the opened sessions are found.
        /// </summary>
        internal const int MaxChatsToScan = 250;

        private readonly IChatPersistenceService _persistence;
        private readonly ISearchResultCache _searchCache;
        private readonly ISettingsManager _settingsManager;

        public string ToolName => "search_chat_history";
        public ToolAccessLevel AccessLevel => ToolAccessLevel.ReadOnly;
        public WorkspaceSupport SupportedWorkspaces => WorkspaceSupport.All;

        public SearchChatHistory(IChatPersistenceService persistence, ISearchResultCache searchCache, ISettingsManager settingsManager)
        {
            _persistence = persistence ?? throw new ArgumentNullException(nameof(persistence));
            _searchCache = searchCache ?? throw new ArgumentNullException(nameof(searchCache));
            _settingsManager = settingsManager ?? throw new ArgumentNullException(nameof(settingsManager));
        }

        public ToolDefinition GetToolInfo()
        {
            return new ToolDefinition
            {
                Name = ToolName,
                Description = "Searches archived, completed chat sessions from previous conversations. Use this tool when the current request may depend on something discussed in an earlier conversation, especially when the user refers to previous work, decisions, code, configuration, tests, prompts, or asks to continue, recover, verify, or recall something from before. It is also useful for checking whether the current request is a continuation of an earlier conversation. Search when the context is unclear or may have been lost because the current chat was cleared or restarted. The current active session is never returned. Prefer specific keyword phrases, technical terms, identifiers, or topics over full sentences. Whole-phrase or all-words matches come first, newest first; then partial matches, most matched words first. Each result gives doc_title (the document attached to the request), the question and the answer, both shortened; last_answer, the session's final answer when the match is in an earlier one; a snippet around the match when it is not visible in the question or answer; changed_files (created or changed, at most five; changed_total is the full count) and context_files (other files it worked with). Code blocks and files inserted into a message are not returned and are not searched. Results that carry matched_terms are weaker matches: only some of the query words were found. If the needed information is not found in past sessions, do not guess. Independent: several calls can go in one response.",
                Parameters = new ToolParameters
                {
                    Type = "object",
                    Properties = new Dictionary<string, ToolDetails>
                    {
                        { "query", new ToolDetails { Type = "string", Description = "A short keyword phrase, technical term, identifier, feature name, or topic to search for in past chat history. Prefer specific terms over full sentences." } },
                        { "max_results", new ToolDetails { Type = "integer", Description = "Maximum number of matching turns to return. Default 3, maximum 5. Newest matches come first." } }
                    },
                    Required = new List<string> { "query" }
                }
            };
        }

        public async Task<object> ExecuteAsync(Dictionary<string, object> parameters, CancellationToken cancellationToken = default)
        {
            int cacheVersion = _searchCache.Version;

            var (query, maxResults, error) = ExtractAndValidateParameters(parameters);
            if (error != null)
                return Failure(error);

            string cacheKey = BuildCacheKey(query);
            if (_searchCache.TryGet(cacheKey, cacheVersion, out CachedToolResults<ChatHistoryMatchResult> cachedResults)
                && cachedResults?.AllResults != null)
            {
                var cachedPage = cachedResults.AllResults.Take(maxResults).ToList();
                string cachedNote = BuildNote((cachedResults as ChatHistoryCachedResults)?.MissingTerms, cachedPage);

                return Success(cachedPage, cachedResults.AllResults.Count, ChatHistorySearchOutcome.Success, cachedNote);
            }

            await TaskScheduler.Default;

            try
            {
                var sessions = await GetSessionsAsync(cacheVersion, cancellationToken).ConfigureAwait(false);
                if (sessions.Count == 0)
                    return Success(new List<ChatHistoryMatchResult>(), 0, ChatHistorySearchOutcome.NoFiles);

                var preparedQuery = ChatHistoryQuery.Create(query);
                var foundTerms = new bool[preparedQuery.PartialTerms.Length];

                var matches = new List<ChatHistoryMatchResult>();

                foreach (var session in sessions)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    var score = ChatHistoryScorer.Score(session, preparedQuery, foundTerms);
                    if (!score.IsMatch)
                        continue;

                    matches.Add(BuildResult(session, score, preparedQuery));
                }

                if (matches.Count == 0)
                    return Success(new List<ChatHistoryMatchResult>(), 0, ChatHistorySearchOutcome.NoMatches);

                matches.Sort(CompareMatches);
                matches = CollapseDuplicates(matches);
                matches = KeepBestPartialResults(matches);

                var top = matches.Take(maxResults).ToList();
                string[] missingTerms = MissingTerms(preparedQuery.PartialTerms, foundTerms);

                _searchCache.Set(cacheKey, cacheVersion, new ChatHistoryCachedResults
                {
                    AllResults = matches,
                    MissingTerms = missingTerms
                });

                return Success(top, matches.Count, ChatHistorySearchOutcome.Success, BuildNote(missingTerms, top));
            }
            catch (OperationCanceledException)
            {
                return Failure("Operation was cancelled.");
            }
            catch (Exception ex)
            {
                InternalLogger.Warn("search_chat_history: unexpected error", ex);
                return Failure(ex.Message);
            }
        }

        /// <summary>
        /// Returns the projected sessions, from the session cache when available, otherwise by projecting the chats the log reader streams newest first; the log reader passes over the file of the live session, so it takes no place of the scan limit.
        /// </summary>
        private async Task<List<ChatHistorySession>> GetSessionsAsync(int cacheVersion, CancellationToken cancellationToken)
        {
            if (_searchCache.TryGet(SessionsCacheKey, cacheVersion, out CachedToolResults<ChatHistorySession> cachedSessions)
                && cachedSessions?.AllResults != null)
            {
                return cachedSessions.AllResults;
            }

            string currentSessionId = _persistence.CurrentSessionId?.ToString();
            var bySession = new Dictionary<string, ChatHistorySession>(StringComparer.Ordinal);
            int chatsTaken = 0;

            await _persistence.ReadChatsAsync(SearchSolutionKey(), currentSessionId, chat =>
            {
                if (chat?.Entries == null || chat.Entries.Count == 0)
                    return true;

                var projected = ChatHistoryScorer.ProjectSession(chat.SessionId, chat.Entries);
                if (projected.Turns.Count == 0)
                    return true;

                chatsTaken++;

                // The chats arrive newest first, so an older chat goes in front: the scorer ranks a newer turn above an older one.
                if (bySession.TryGetValue(chat.SessionId, out ChatHistorySession session))
                {
                    session.Turns.InsertRange(0, projected.Turns);

                    if (projected.TimestampUtc > session.TimestampUtc)
                        session.TimestampUtc = projected.TimestampUtc;
                }
                else
                {
                    bySession[chat.SessionId] = projected;
                }

                return chatsTaken < MaxChatsToScan;
            }, cancellationToken).ConfigureAwait(false);

            var sessions = new List<ChatHistorySession>(bySession.Values);

            _searchCache.Set(SessionsCacheKey, cacheVersion, new CachedToolResults<ChatHistorySession>
            {
                AllResults = sessions
            });

            return sessions;
        }

        /// <summary>
        /// Folder of the sessions to search: the folder of the open solution, or null for every folder when no solution is open.
        /// </summary>
        private string SearchSolutionKey()
        {
            string key = _persistence.CurrentSolutionKey;

            return string.IsNullOrEmpty(key) || string.Equals(key, ChatLogConstants.NoSolutionKey, StringComparison.Ordinal)
                ? null
                : key;
        }

        private static ChatHistoryMatchResult BuildResult(ChatHistorySession session, ChatHistoryScoreResult score, ChatHistoryQuery query)
        {
            var turn = session.Turns[score.TurnIndex];
            var files = ChatHistoryFileList.Build(session, turn, query);
            string question = ChatHistoryExcerpt.Question(turn.Question);
            string answer = ChatHistoryExcerpt.Answer(turn.Answer);

            return new ChatHistoryMatchResult
            {
                Kind = score.Kind,
                TimestampUtc = turn.TimestampUtc,
                SessionId = session.SessionId,
                TurnIndex = score.TurnIndex,
                Timestamp = turn.TimestampUtc == DateTime.MinValue ? null : turn.TimestampUtc.ToString("o"),
                MatchedTerms = score.MatchedTerms == null ? null : new List<string>(score.MatchedTerms),
                DocTitle = turn.DocTitle,
                Question = question,
                Answer = answer,
                Snippet = BuildSnippetText(turn, score, question, answer),
                ChangedFiles = files?.Changed,
                ChangedTotal = files?.ChangedTotal,
                ContextFiles = files?.Context,
                LastAnswer = LastAnswer(session, score.TurnIndex)
            };
        }

        /// <summary>
        /// Fragment around the match, or null when the match is already visible in the shown question or answer.
        /// </summary>
        private static string BuildSnippetText(ChatHistoryTurn turn, ChatHistoryScoreResult score, string shownQuestion, string shownAnswer)
        {
            if (string.IsNullOrEmpty(score.Snippet) || score.MatchIndex < 0)
                return null;

            bool inQuestion = string.Equals(score.Role, "user", StringComparison.Ordinal);
            string content = inQuestion ? (turn.Question ?? string.Empty) : (turn.Answer ?? string.Empty);

            int available = content.Length - score.MatchIndex;
            if (available <= 0)
                return score.Snippet;

            string matched = content.Substring(score.MatchIndex, Math.Min(Math.Max(score.MatchLength, 1), available));
            return ShowsMatch(shownQuestion, matched) || ShowsMatch(shownAnswer, matched) ? null : score.Snippet;
        }

        /// <summary>
        /// True when the shown text has the match at the start of a word: "File" inside "ErrorLogFile" is not the match.
        /// </summary>
        private static bool ShowsMatch(string shown, string matched)
        {
            return !string.IsNullOrEmpty(shown)
                && KnowledgePartialMatcher.IndexOfWordStart(shown, matched, 0, shown.Length) >= 0;
        }

        /// <summary>
        /// The session's last answer, when the matched turn is not that answer.
        /// </summary>
        private static string LastAnswer(ChatHistorySession session, int turnIndex)
        {
            for (int i = session.Turns.Count - 1; i >= 0; i--)
            {
                if (string.IsNullOrWhiteSpace(session.Turns[i].Answer))
                    continue;

                return i == turnIndex ? null : ChatHistoryExcerpt.Answer(session.Turns[i].Answer);
            }

            return null;
        }

        /// <summary>
        /// Strong matches first (newest first inside each group), then weak ones: a newer turn supersedes an older
        /// discussion, so recency outranks the number of occurrences. Weak results are ordered by how many query words
        /// they matched, and only then by recency.
        /// </summary>
        private static int CompareMatches(ChatHistoryMatchResult a, ChatHistoryMatchResult b)
        {
            int c = WeakRank(a.Kind).CompareTo(WeakRank(b.Kind));
            if (c != 0) return c;

            c = MatchedWordCount(b).CompareTo(MatchedWordCount(a));
            if (c != 0) return c;

            c = b.TimestampUtc.CompareTo(a.TimestampUtc);
            if (c != 0) return c;

            c = string.CompareOrdinal(a.SessionId, b.SessionId);
            if (c != 0) return c;

            return a.TurnIndex.CompareTo(b.TurnIndex);
        }

        private static int WeakRank(ChatHistoryMatchKind kind)
        {
            return kind == ChatHistoryMatchKind.TurnPartial ? 1 : 0;
        }

        /// <summary>
        /// Query words a result matched; 0 for strong results, which carry no matched_terms.
        /// </summary>
        private static int MatchedWordCount(ChatHistoryMatchResult result)
        {
            return result.MatchedTerms?.Count ?? 0;
        }

        /// <summary>
        /// Collapses results with the same question, answer and attached document into the newest one, counting how many sessions it stands for.
        /// </summary>
        private static List<ChatHistoryMatchResult> CollapseDuplicates(List<ChatHistoryMatchResult> sorted)
        {
            var kept = new List<ChatHistoryMatchResult>(sorted.Count);
            var byContent = new Dictionary<string, ChatHistoryMatchResult>(StringComparer.Ordinal);

            foreach (var match in sorted)
            {
                string key = (match.Question ?? string.Empty) + "\u0000" + (match.Answer ?? string.Empty) + "\u0000" + (match.DocTitle ?? string.Empty);

                if (byContent.TryGetValue(key, out ChatHistoryMatchResult existing))
                {
                    existing.SimilarSessions = (existing.SimilarSessions ?? 1) + 1;
                    continue;
                }

                byContent.Add(key, match);
                kept.Add(match);
            }

            return kept;
        }

        /// <summary>
        /// Keeps the first <see cref="KnowledgePartialMatcher.MaxResults"/> weak results and drops the rest.
        /// </summary>
        private static List<ChatHistoryMatchResult> KeepBestPartialResults(List<ChatHistoryMatchResult> sorted)
        {
            var kept = new List<ChatHistoryMatchResult>(sorted.Count);
            int partialCount = 0;

            foreach (var match in sorted)
            {
                if (match.Kind == ChatHistoryMatchKind.TurnPartial && ++partialCount > KnowledgePartialMatcher.MaxResults)
                    continue;

                kept.Add(match);
            }

            return kept;
        }

        /// <summary>
        /// Significant query words found in no session, kept in the cache so the note can be built for any returned page.
        /// </summary>
        private static string[] MissingTerms(string[] partialTerms, bool[] foundTerms)
        {
            if (partialTerms.Length == 0)
                return Array.Empty<string>();

            var missing = new List<string>();
            for (int i = 0; i < partialTerms.Length; i++)
            {
                if (foundTerms == null || i >= foundTerms.Length || !foundTerms[i])
                    missing.Add(partialTerms[i]);
            }

            return missing.ToArray();
        }

        /// <summary>
        /// Note for the page being returned; a page without matched_terms gets none, so a strong page stays clean.
        /// </summary>
        private static string BuildNote(string[] missingTerms, List<ChatHistoryMatchResult> page)
        {
            if (missingTerms == null)
                return null;

            foreach (var result in page)
            {
                if (result.MatchedTerms != null)
                    return KnowledgePartialMatcher.BuildNoteForMissing(missingTerms, "session");
            }

            return null;
        }

        private static string BuildCacheKey(string query)
        {
            return $"search_chat|{query}";
        }

        private (string query, int maxResults, string error) ExtractAndValidateParameters(Dictionary<string, object> parameters)
        {
            if (parameters == null)
                return (null, DefaultMaxResults, "Parameters cannot be null.");

            if (!parameters.TryGetValue("query", out object queryObj) || !(queryObj is string queryStr))
                return (null, DefaultMaxResults, "Parameter 'query' is required and must be a string.");

            queryStr = queryStr.Trim();
            if (queryStr.Length == 0)
                return (null, DefaultMaxResults, "Parameter 'query' must be a non-empty string.");

            int maxResults = ToolParameter.GetClampedInt(parameters, "max_results", DefaultMaxResults, 1, MaxMaxResults);

            return (queryStr, maxResults, null);
        }

        private static ChatHistorySearchResponse Failure(string message)
        {
            return new ChatHistorySearchResponse
            {
                Success = false,
                ErrorMessage = message,
                Results = new List<ChatHistoryMatchResult>(),
                TotalMatches = 0,
                Outcome = ChatHistorySearchOutcome.None
            };
        }

        private static ChatHistorySearchResponse Success(
            List<ChatHistoryMatchResult> results,
            int totalMatches,
            ChatHistorySearchOutcome outcome = ChatHistorySearchOutcome.Success,
            string note = null)
        {
            return new ChatHistorySearchResponse
            {
                Success = true,
                Results = results,
                TotalMatches = totalMatches,
                Outcome = outcome,
                Note = note
            };
        }

        public string GetProcessingMessage(Dictionary<string, object> parameters)
        {
            var query = parameters != null && parameters.TryGetValue("query", out var q) ? q?.ToString() : "";
            return $"Searching chat history for '{query}'... ";
        }

        public string GetCompletionMessage(object result)
        {
            if (result is ChatHistorySearchResponse resp)
            {
                if (!resp.Success)
                    return $"Searching chat history failed: {resp.ErrorMessage}";

                switch (resp.Outcome)
                {
                    case ChatHistorySearchOutcome.NoFiles:
                        return _settingsManager?.Current?.EnableChatLogging == false
                            ? "Chat logging is disabled in settings, so no past chat history is available to search."
                            : "No chat history was found.";
                    case ChatHistorySearchOutcome.NoMatches:
                        return "No occurrences of the query were found in past chat sessions.";
                    case ChatHistorySearchOutcome.Success:
                        return $"Found {resp.TotalMatches} {Pluralize(resp.TotalMatches, "relevant chat match", "relevant chat matches")}.";
                    default:
                        return "Chat history search finished.";
                }
            }

            return "Chat history search finished.";
        }
    }
}
