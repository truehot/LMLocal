using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Application.Chat;
using LMLocal.Core.Common;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common;
using LMLocal.Infrastructure.WebView.Models;

namespace LMLocal.Infrastructure.WebView.Controllers
{
    /// <summary>
    /// Bridge class for communication between WebView2 and backend chat session logic.
    /// </summary>
    public interface IChatSessionController
    {
        Task<string> GetLastChatSessionAsync();
        Task<string> GetCurrentChatHistoryAsync();
        Task<string> GetChatSessionsAsync(string solutionKey, bool withSolutions);
        Task<string> GetChatSessionByIdAsync(string sessionId);
        Task<string> GetEarlierHistoryStateAsync();
        Task<string> ImportEarlierHistoryAsync();
    }

    [System.Runtime.InteropServices.ComVisible(true)]
    public class ChatSessionController : IChatSessionController
    {
        /// <summary>Value the dialog sends instead of a folder key while it does not know the solution open in Visual Studio; every other value is a folder key, and an empty one reads every folder.</summary>
        internal const string CurrentSolutionKey = "*";

        /// <summary>Role of the message that carries the result of a tool call.</summary>
        private const string ToolRole = "tool";

        private readonly IChatHistoryManager _chatHistoryManager;
        private readonly IChatPersistenceService _chatPersistenceService;
        private readonly ISearchResultCache _searchResultCache;

        internal ChatSessionController(IChatHistoryManager chatHistoryManager, IChatPersistenceService chatPersistenceService, ISearchResultCache searchResultCache)
        {
            _chatHistoryManager = chatHistoryManager ?? throw new ArgumentNullException(nameof(chatHistoryManager));
            _chatPersistenceService = chatPersistenceService ?? throw new ArgumentNullException(nameof(chatPersistenceService));
            _searchResultCache = searchResultCache ?? throw new ArgumentNullException(nameof(searchResultCache));
        }

        /// <summary>
        /// Returns the last session persisted on disk. Used for startup auto-load.
        /// </summary>
        public async Task<string> GetLastChatSessionAsync()
        {
            try
            {
                var messages = await _chatHistoryManager.LoadLastSessionAsync().ConfigureAwait(false);
                return BuildSessionResponse(messages);
            }
            catch (Exception ex)
            {
                InternalLogger.Error("GetLastChatSessionAsync failed", ex);
                return new GetLastChatSessionResponse().ToJson();
            }
        }

        /// <summary>
        /// Returns the current in-memory chat history — the source of truth for the active session; a failure reaches the page, which must not take it for an empty chat.
        /// </summary>
        public Task<string> GetCurrentChatHistoryAsync()
        {
            try
            {
                var messages = _chatHistoryManager.GetHistoryCopy();
                return Task.FromResult(BuildSessionResponse(messages));
            }
            catch (Exception ex)
            {
                InternalLogger.Error("GetCurrentChatHistoryAsync failed", ex);
                throw;
            }
        }

        /// <summary>
        /// Returns lightweight summaries of the newest chat sessions of one solution folder; the solution the selection offers and the one open in Visual Studio are returned only when withSolutions is set, because a change of the folder keeps the selection the dialog already shows.
        /// </summary>
        public async Task<string> GetChatSessionsAsync(string solutionKey, bool withSolutions)
        {
            try
            {
                SolutionListing current = _chatPersistenceService.CurrentSolution;
                List<SolutionListing> solutions = withSolutions
                    ? await _chatPersistenceService.ListSolutionsAsync().ConfigureAwait(false)
                    : null;
                var sessions = await _chatHistoryManager.GetChatSessionsAsync(ToFolderKey(solutionKey, current)).ConfigureAwait(false);

                var response = new ChatSessionsResponse
                {
                    Sessions = sessions.Select(s => new ChatSessionSummaryResponse
                    {
                        SessionId = s.SessionId,
                        Prompt = s.Prompt,
                        Timestamp = s.Timestamp,
                        MessageCount = s.MessageCount,
                        Models = s.Models,
                        Solution = ToSolution(s.Solution)
                    }).ToList(),
                    CurrentSolution = withSolutions ? ToOption(current) : null,
                    Solutions = (solutions ?? new List<SolutionListing>()).Select(ToOption).ToList()
                };
                return response.ToJson();
            }
            catch (Exception ex)
            {
                InternalLogger.Error("GetChatSessionsAsync failed", ex);
                return new ChatSessionsResponse().ToJson();
            }
        }

        /// <summary>
        /// Folder the dialog asked for: a key as it is, every folder for an empty one, and the folder of the open solution for the key it sends before it knows that folder.
        /// </summary>
        private static string ToFolderKey(string solutionKey, SolutionListing current)
        {
            if (string.Equals(solutionKey, CurrentSolutionKey, StringComparison.Ordinal))
                return current?.Key;

            return string.IsNullOrWhiteSpace(solutionKey) ? null : solutionKey;
        }

        /// <summary>
        /// Item of the solution selection for a listed solution; null stays null, so a request without an open solution carries no selection.
        /// </summary>
        private static SolutionOptionResponse ToOption(SolutionListing solution)
        {
            return solution == null
                ? null
                : new SolutionOptionResponse { Key = solution.Key, Name = solution.Name, Path = solution.Path };
        }

        /// <summary>
        /// Returns all messages for a specific session by ID.
        /// </summary>
        public async Task<string> GetChatSessionByIdAsync(string sessionId)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(sessionId))
                    return new GetLastChatSessionResponse().ToJson();

                var messages = await _chatHistoryManager.LoadSessionByIdAsync(sessionId).ConfigureAwait(false);
                return BuildSessionResponse(messages);
            }
            catch (Exception ex)
            {
                InternalLogger.Error("GetChatSessionByIdAsync failed", ex);
                return new GetLastChatSessionResponse().ToJson();
            }
        }

        /// <summary>
        /// Tells whether the history folder holds hourly log files of an earlier version, so the settings show the import block.
        /// </summary>
        public Task<string> GetEarlierHistoryStateAsync()
        {
            try
            {
                var response = new EarlierHistoryStateResponse { Pending = _chatPersistenceService.HasEarlierVersionLogs() };
                return Task.FromResult(response.ToJson());
            }
            catch (Exception ex)
            {
                InternalLogger.Error("GetEarlierHistoryStateAsync failed", ex);
                return Task.FromResult(new EarlierHistoryStateResponse().ToJson());
            }
        }

        /// <summary>
        /// Imports the hourly log files of an earlier version into session files; the cache of the search results is dropped when sessions were written.
        /// </summary>
        public async Task<string> ImportEarlierHistoryAsync()
        {
            try
            {
                ChatHistoryImportResult result = await _chatPersistenceService.ImportEarlierVersionLogsAsync().ConfigureAwait(false);

                if (result != null && result.Imported > 0)
                    _searchResultCache.Clear();

                return new EarlierHistoryImportResponse
                {
                    Imported = result?.Imported ?? 0,
                    NothingToImport = result?.NothingToImport == true,
                    OldLogsLeft = result?.OldLogsLeft == true,
                    Error = result?.Error
                }.ToJson();
            }
            catch (Exception ex)
            {
                InternalLogger.Error("ImportEarlierHistoryAsync failed", ex);
                return new EarlierHistoryImportResponse { Error = ex.Message }.ToJson();
            }
        }

        /// <summary>
        /// Solution of a session card: the name the badge shows and the path its tooltip carries; null when the session records none.
        /// </summary>
        private static SolutionSummaryResponse ToSolution(SolutionIdentity solution)
        {
            return solution == null
                ? null
                : new SolutionSummaryResponse { Name = solution.Name, Path = solution.Path };
        }

        /// <summary>
        /// Maps chat messages into the shared session JSON view-model used by the frontend: the results of tool calls and their arguments stay out, because the page draws the prompts, the answers and the number of steps only.
        /// </summary>
        private static string BuildSessionResponse(IReadOnlyList<ChatMessage> messages)
        {
            var list = messages ?? (IReadOnlyList<ChatMessage>)Array.Empty<ChatMessage>();
            var response = new GetLastChatSessionResponse
            {
                Messages = list.Where(message => !IsToolResult(message)).Select(ToWireMessage).ToList()
            };

            response.HasSession = response.Messages.Count > 0;

            return response.ToJson();
        }

        /// <summary>
        /// True for the message that carries the result of a tool call, which the dialog never draws.
        /// </summary>
        private static bool IsToolResult(ChatMessage message)
        {
            return message?.Role != null && string.Equals(message.Role, ToolRole, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// One message of the page: a step carries no text and only the id and the name of its tool calls.
        /// </summary>
        private static ChatMessageResponse ToWireMessage(ChatMessage message)
        {
            bool isStep = message.ToolCalls != null && message.ToolCalls.Count > 0;

            return new ChatMessageResponse
            {
                Role = message.Role,
                Content = isStep ? null : message.Content,
                ToolCallId = message.ToolCallId,
                ToolCalls = isStep ? ToWireSteps(message.ToolCalls) : null,
                ModelId = message.ModelId,
                DisplayContent = isStep ? null : message.DisplayText,
                SkillName = message.SkillName,
                Timestamp = message.Timestamp
            };
        }

        /// <summary>
        /// The tool calls of a step reduced to their ids and names, in the order the model asked for them.
        /// </summary>
        private static List<ChatToolCallResponse> ToWireSteps(IReadOnlyList<ChatToolCall> calls)
        {
            var result = new List<ChatToolCallResponse>(calls.Count);

            foreach (ChatToolCall call in calls)
                result.Add(call == null ? null : new ChatToolCallResponse { Id = call.Id, Name = call.Name });

            return result;
        }
    }
}
