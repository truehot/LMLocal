using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Application.Chat.Normalization;
using LMLocal.Core.Common;
using LMLocal.Core.Models;

namespace LMLocal.Application.Chat
{

    internal class ChatHistoryManager : IChatHistoryManager
    {
        private readonly List<ChatMessage> _history = new List<ChatMessage>();
        private readonly object _lock = new object();
        private readonly IChatPersistenceService _persistence;
        private readonly ISettingsManager _settingsManager;
        private readonly IToolResultMarkdownFormatter _formatter;
        private readonly ChatSystemMessage _systemMessage;
        private readonly ChatSessionRestorer _sessionRestorer;
        private readonly IProviderPolicy _providerPolicy;

        private readonly HistoryNormalizer _normalizer = new HistoryNormalizer();

        private string _pendingAssistantContent;
        private IReadOnlyList<ToolCallRecord> _pendingAssistantToolCalls;
        private string _pendingAssistantModelId;
        private string _nextAssistantReasoning;
        private ProviderState _nextAssistantProviderState;

        /// <summary>
        /// True while the history on screen is the conversation the startup auto-load put there and the user has not written in it yet.
        /// </summary>
        private bool _restoredAutomatically;

        /// <summary>
        /// Lets one restore run at a time: a second one started meanwhile gets the conversation the first one put into the history.
        /// </summary>
        private readonly SemaphoreSlim _restoreGate = new SemaphoreSlim(1, 1);

        /// <summary>
        /// Creates a chat history manager backed by the given persistence service.
        /// </summary>
        public ChatHistoryManager(
            ISettingsManager settingsManager,
            IChatPersistenceService persistence,
            IProviderPolicy providerPolicy,
            IToolResultMarkdownFormatter formatter = null,
            ITimeProvider timeProvider = null)
        {
            _settingsManager = settingsManager ?? throw new ArgumentNullException(nameof(settingsManager));
            _persistence = persistence ?? throw new ArgumentNullException(nameof(persistence));
            _providerPolicy = providerPolicy ?? throw new ArgumentNullException(nameof(providerPolicy));
            _formatter = formatter;
            _systemMessage = new ChatSystemMessage(timeProvider);
            _sessionRestorer = new ChatSessionRestorer(_persistence);
        }

        /// <summary>
        /// Id of the session that is being written or was loaded last, or null when persistence has no session yet.
        /// </summary>
        public Guid? CurrentSessionId
        {
            get { return _persistence?.CurrentSessionId; }
        }

        /// <summary>
        /// Sets the line to the current time when the chat has none yet: local servers reuse the cached prompt prefix,
        /// so the line is taken once per chat and must not change while the chat lives.
        /// </summary>
        public void EnsureChatDateLine()
        {
            _systemMessage.EnsureDateLine();
        }

        /// <summary>Loads the project instructions once per chat, so the cached prompt prefix stays unchanged.</summary>
        public void EnsureProjectInstructions(IProjectInstructionsProvider provider)
        {
            _systemMessage.EnsureProjectInstructions(provider);
        }

        /// <summary>Loaded project instructions, or the file the next request would load; null when none.</summary>
        public ProjectInstructions GetProjectInstructionsInfo(IProjectInstructionsProvider provider)
        {
            return _systemMessage.GetProjectInstructionsInfo(provider);
        }

        /// <summary>
        /// Adds a user message to history and persists it.
        /// </summary>
        public void AddUserMessage(string userPrompt, string activeDocumentContent = null, IReadOnlyList<string> imageDataUrls = null, string displayText = null, string skillName = null, string requestId = null)
        {
            bool hasImages = imageDataUrls?.Count > 0;
            if (string.IsNullOrEmpty(userPrompt) && string.IsNullOrEmpty(activeDocumentContent) && !hasImages)
                return;

            object content;

            if (!hasImages)
            {
                string merged = userPrompt ?? "";
                if (!string.IsNullOrEmpty(activeDocumentContent))
                    merged = activeDocumentContent + "\n\n" + userPrompt;
                content = merged;
            }
            else
            {
                var parts = new List<ContentPart>();
                string text = userPrompt ?? "";
                if (!string.IsNullOrEmpty(activeDocumentContent))
                    text = activeDocumentContent + "\n\n" + text;
                if (!string.IsNullOrEmpty(text))
                    parts.Add(new ContentPart { Type = "text", Text = text });

                foreach (var dataUrl in imageDataUrls)
                {
                    parts.Add(new ContentPart
                    {
                        Type = "image_url",
                        ImageUrl = new ImageUrlInfo { Url = dataUrl, Detail = "auto" }
                    });
                }
                content = parts;
            }

            ChatMessage userMessage = new ChatMessage("user", content)
            {
                Timestamp = DateTime.UtcNow,
                DisplayText = displayText,
                SkillName = skillName,
                RequestId = requestId
            };

            lock (_lock)
            {
                _history.Add(userMessage);
                _restoredAutomatically = false;
            }

            _ = _persistence.SaveLastMessageAsync(userMessage, CancellationToken.None);
        }

        /// <summary>
        /// Adds an assistant message with text-only content to history and persists it.
        /// </summary>
        public void AddAssistantMessage(string content)
        {
            if (string.IsNullOrWhiteSpace(content)) return;

            ChatMessage assistantMessage = new ChatMessage("assistant", content) { Timestamp = DateTime.UtcNow };

            lock (_lock)
            {
                _history.Add(assistantMessage);
            }
            _ = _persistence.SaveLastMessageAsync(assistantMessage, CancellationToken.None);
        }

        /// <summary>
        /// Adds a single assistant message that may contain both text content and tool calls.
        /// </summary>
        public void AddAssistantMessage(string content, IReadOnlyList<ToolCallRecord> toolCalls, string modelId = null)
        {
            bool hasContent = !string.IsNullOrWhiteSpace(content);
            bool hasToolCalls = toolCalls?.Count > 0;

            string reasoning = _nextAssistantReasoning;
            ProviderState providerState = _nextAssistantProviderState;
            _nextAssistantReasoning = null;
            _nextAssistantProviderState = null;

            if (!hasContent && !hasToolCalls) return;

            List<ChatToolCall> toolCallObjects = null;
            if (hasToolCalls)
            {
                toolCallObjects = new List<ChatToolCall>(toolCalls.Count);
                foreach (var toolCall in toolCalls)
                {
                    toolCallObjects.Add(new ChatToolCall
                    {
                        Id = toolCall.CallId,
                        Name = toolCall.FunctionName,
                        Arguments = string.IsNullOrEmpty(toolCall.ArgumentsJson) ? "{}" : toolCall.ArgumentsJson,
                        ExtraContentJson = string.IsNullOrEmpty(toolCall.ExtraContentJson) ? null : toolCall.ExtraContentJson
                    });
                }
            }

            var chatMessage = new ChatMessage("assistant", hasContent ? content : null)
            {
                ToolCalls = toolCallObjects,
                ModelId = modelId,
                Timestamp = DateTime.UtcNow,
                ReasoningContent = reasoning,
                ProviderState = providerState
            };

            lock (_lock)
            {
                _history.Add(chatMessage);
            }
            _ = _persistence.SaveLastMessageAsync(chatMessage, CancellationToken.None);
        }

        /// <summary>
        /// Queues an assistant message with tool calls to be committed with the next AddToolExecutionResultMessages call.
        /// </summary>
        public void SetPendingAssistant(string content, IReadOnlyList<ToolCallRecord> toolCalls, string modelId = null)
        {
            _pendingAssistantContent = content;
            _pendingAssistantToolCalls = toolCalls;
            _pendingAssistantModelId = modelId;
        }

        /// <summary>Drops the queued assistant state and the metadata of the next assistant message.</summary>
        public void DiscardPendingAssistant()
        {
            _pendingAssistantContent = null;
            _pendingAssistantToolCalls = null;
            _pendingAssistantModelId = null;
            _nextAssistantReasoning = null;
            _nextAssistantProviderState = null;
        }

        public void SetNextAssistantMetadata(string reasoning, ProviderState providerState)
        {
            _nextAssistantReasoning = string.IsNullOrEmpty(reasoning) ? null : reasoning;
            _nextAssistantProviderState = providerState;
        }

        /// <summary>Replaces the in-memory history; unless <paramref name="keepProviderState"/> is set, messages with a provider state are stored as copies without it.</summary>
        private void ReplaceHistoryLocked(IEnumerable<ChatMessage> messages, bool keepProviderState = false)
        {
            _history.Clear();
            _restoredAutomatically = false;

            foreach (var message in messages)
                _history.Add(keepProviderState || message?.ProviderState == null ? message : message.CopyWith(message.Content, message.ToolCalls));

            InvalidateCacheLocked();
        }

        /// <summary>
        /// Replaces the in-memory history and writes it as a new session.
        /// </summary>
        public Task<bool> ReplaceHistoryWithNewSessionAsync(IEnumerable<ChatMessage> messages)
        {
            return ReplaceHistoryWithNewSessionAsync(messages, keepProviderState: false);
        }

        /// <summary>
        /// Replaces the in-memory history under the lock when its size still matches <paramref name="expectedSize"/>; the persisted session is left untouched.
        /// </summary>
        public bool ReplaceHistoryInMemory(IReadOnlyList<ChatMessage> messages, int expectedSize)
        {
            if (messages == null)
                return false;

            var replacement = new List<ChatMessage>(messages.Count);
            foreach (var message in messages)
            {
                if (message != null)
                    replacement.Add(message);
            }

            lock (_lock)
            {
                if (_history.Count != expectedSize)
                    return false;

                ReplaceHistoryLocked(replacement);
            }

            return true;
        }

        /// <summary>Replaces the in-memory history and writes it as a new session, with or without the provider state of the messages.</summary>
        private async Task<bool> ReplaceHistoryWithNewSessionAsync(IEnumerable<ChatMessage> messages, bool keepProviderState)
        {
            var replacement = messages == null
                ? new List<ChatMessage>()
                : messages.Where(m => m != null).ToList();

            DiscardPendingAssistant();

            lock (_lock)
            {
                ReplaceHistoryLocked(replacement, keepProviderState);
            }

            return await _persistence.StartSessionWithMessagesAsync(replacement, true, CancellationToken.None).ConfigureAwait(false);
        }

        public TruncateLastExchangeResult CheckLastExchange(string expectedPrompt = null)
        {
            lock (_lock)
            {
                return CheckLastExchangeLocked(expectedPrompt, out _);
            }
        }

        private TruncateLastExchangeResult CheckLastExchangeLocked(string expectedPrompt, out int lastUserIndex)
        {
            lastUserIndex = _history.FindLastIndex(m => m?.Role == "user");
            if (lastUserIndex < 0 || IsServiceUserMessage(_history[lastUserIndex]))
                return new TruncateLastExchangeResult(TruncateLastExchangeOutcome.NothingToReplace);

            if (!MatchesExpectedPrompt(_history[lastUserIndex], expectedPrompt))
                return new TruncateLastExchangeResult(TruncateLastExchangeOutcome.OutOfSync);

            return new TruncateLastExchangeResult(TruncateLastExchangeOutcome.Replaced, _history[lastUserIndex].RequestId);
        }

        /// <summary>
        /// Drops the last exchange and replaces the history with the remainder, so the old answer stays in the previous
        /// session in the log. A kept prompt belongs to the new request from then on.
        /// </summary>
        public async Task<TruncateLastExchangeResult> TruncateLastExchangeAsync(bool keepUserMessage, string expectedPrompt = null, string newRequestId = null)
        {
            List<ChatMessage> truncated;
            TruncateLastExchangeResult result;

            lock (_lock)
            {
                result = CheckLastExchangeLocked(expectedPrompt, out int lastUserIndex);
                if (result.Outcome != TruncateLastExchangeOutcome.Replaced)
                    return result;

                truncated = _history.GetRange(0, lastUserIndex + (keepUserMessage ? 1 : 0));

                if (keepUserMessage && !string.IsNullOrEmpty(newRequestId))
                    _history[lastUserIndex].RequestId = newRequestId;
            }

            if (!await ReplaceHistoryWithNewSessionAsync(truncated, keepProviderState: true).ConfigureAwait(false))
                InternalLogger.Warn("ChatHistoryManager: the replaced history was not written to the chat log");

            return result;
        }

        /// <summary>
        /// True when the user message was written by the app (summary request, compaction placeholder or the image
        /// placeholder of a loaded log), so it cannot be answered again on its own.
        /// </summary>
        private static bool IsServiceUserMessage(ChatMessage message)
        {
            var text = ContentTextExtractor.ExtractTextContent(message.Content)?.Trim();
            if (string.IsNullOrEmpty(text))
                return false;

            return ChatMessagePlaceholders.IsServiceText(text) || ChatMessagePlaceholders.IsImagePlaceholder(text);
        }

        /// <summary>
        /// True when the last user message really is the prompt the UI was showing.
        /// </summary>
        private static bool MatchesExpectedPrompt(ChatMessage message, string expectedPrompt)
        {
            if (expectedPrompt == null)
                return true;

            var expected = expectedPrompt.Trim();

            if (!string.IsNullOrEmpty(message.DisplayText))
                return string.Equals(message.DisplayText.Trim(), expected, StringComparison.Ordinal);

            var text = ContentTextExtractor.ExtractTextContent(message.Content)?.Trim() ?? string.Empty;

            if (expected.Length == 0)
                return text.Length == 0;

            return string.Equals(text, expected, StringComparison.Ordinal)
                || text.EndsWith("\n\n" + expected, StringComparison.Ordinal);
        }

        /// <summary>
        /// Removes the assistant message an unsuccessful round committed, and drops the pending assistant state, so the retry neither sees a truncated answer nor commits its tool calls.
        /// </summary>
        public void DiscardLastAssistantFromFailedRound()
        {
            DiscardPendingAssistant();

            lock (_lock)
            {
                if (_history.Count == 0)
                    return;

                var last = _history[_history.Count - 1];
                if (last == null || last.Role != "assistant")
                    return;

                _history.RemoveAt(_history.Count - 1);
                InvalidateCacheLocked();
            }
        }

        /// <summary>
        /// Adds tool execution result messages to history and persists them.
        /// </summary>
        public void AddToolExecutionResultMessages(IEnumerable<ChatMessage> messages)
        {
            if (_pendingAssistantToolCalls?.Count > 0)
            {
                AddAssistantMessage(_pendingAssistantContent, _pendingAssistantToolCalls, _pendingAssistantModelId);
                DiscardPendingAssistant();
            }

            if (messages == null) return;

            List<ChatMessage> validMessages = null;
            foreach (var msg in messages)
            {
                if (msg != null)
                {
                    if (validMessages == null)
                        validMessages = new List<ChatMessage>();
                    validMessages.Add(msg);
                }
            }

            if (validMessages == null || validMessages.Count == 0) return;

            lock (_lock)
            {
                _history.AddRange(validMessages);
            }

            _ = _persistence.SaveMessagesAsync(validMessages, CancellationToken.None);
        }

        /// <summary>
        /// Clears all messages from history and marks a new session boundary. The chat date line goes too: the next
        /// chat starts with a line of its own.
        /// </summary>
        public void Clear()
        {
            DiscardPendingAssistant();

            lock (_lock)
            {
                ReplaceHistoryLocked(new List<ChatMessage>());
            }

            _systemMessage.Reset();
            _ = _persistence.MarkNewSessionAsync();
        }

        /// <summary>
        /// Clears history, starts a new session, and persists the provided messages in that new session.
        /// </summary>
        public async Task ClearAndSaveMessagesAsync(IEnumerable<ChatMessage> messages)
        {
            var list = messages == null
                ? new List<ChatMessage>()
                : messages.Where(m => m != null).ToList();

            DiscardPendingAssistant();

            lock (_lock)
            {
                ReplaceHistoryLocked(list);
            }

            await _persistence.StartSessionWithMessagesAsync(list, list.Count > 0, CancellationToken.None).ConfigureAwait(false);
        }

        /// <summary>
        /// Clears history and starts a new session, carrying over the last completed step 1:1.
        /// </summary>
        public async Task MoveLastExchangeToNewSessionAsync()
        {
            List<ChatMessage> carried;

            lock (_lock)
            {
                if (_history.Count == 0)
                    return;

                carried = LastExchangeCarryOver.TakeAsIs(_history) ?? new List<ChatMessage>();
                DiscardPendingAssistant();
                ReplaceHistoryLocked(carried);
            }

            await _persistence.StartSessionWithMessagesAsync(carried, carried.Count > 0, CancellationToken.None).ConfigureAwait(false);
        }

        /// <summary>
        /// Clears history and starts a new session, consolidating the last completed step into a clean user/assistant pair.
        /// </summary>
        public async Task ConsolidateLastExchangeAsync()
        {
            List<ChatMessage> carried;

            lock (_lock)
            {
                if (_history.Count == 0)
                    return;

                carried = LastExchangeCarryOver.Consolidate(_history, _formatter) ?? new List<ChatMessage>();
                DiscardPendingAssistant();
                ReplaceHistoryLocked(carried);
            }

            await _persistence.StartSessionWithMessagesAsync(carried, carried.Count > 0, CancellationToken.None).ConfigureAwait(false);
        }


        /// <summary>
        /// Returns a snapshot copy of the current in-memory history.
        /// </summary>
        public IReadOnlyList<ChatMessage> GetHistoryCopy()
        {
            lock (_lock)
            {
                return _history.ToList();
            }
        }

        /// <summary>
        /// Atomically replaces history (summary + recent) only if the current size matches expectedSize, then persists it as a new session; the summary answer carries <paramref name="summaryModelId"/> as its model.
        /// </summary>
        public async Task<bool> ReplaceHistoryAndPersistAsync(string summary, IEnumerable<ChatMessage> recent, int expectedSize, string summaryModelId)
        {
            List<ChatMessage> newHistory;
            lock (_lock)
            {
                if (!TryReplaceHistoryLocked(summary, recent, expectedSize, summaryModelId, out newHistory))
                    return false;
            }

            await _persistence.StartSessionWithMessagesAsync(newHistory, true, CancellationToken.None).ConfigureAwait(false);
            return true;
        }

        /// <summary>
        /// Builds the replacement message list and swaps it into the in-memory history under the lock.
        /// </summary>
        private bool TryReplaceHistoryLocked(string summary, IEnumerable<ChatMessage> recent, int expectedSize, string summaryModelId, out List<ChatMessage> newHistory)
        {
            newHistory = null;

            if (_history.Count != expectedSize)
                return false;

            newHistory = new List<ChatMessage>();
            if (!string.IsNullOrEmpty(summary))
            {
                DateTime now = DateTime.UtcNow;
                newHistory.Add(new ChatMessage("user", "Provide a brief summary of our previous session to continue.") { Timestamp = now });
                newHistory.Add(new ChatMessage("assistant", summary) { Timestamp = now, ModelId = summaryModelId });
            }
            if (recent != null)
            {
                newHistory.AddRange(recent);
            }

            ReplaceHistoryLocked(newHistory);
            return true;
        }

        /// <summary>
        /// Restores the conversation of this window for the open solution: its own last session when it has one, otherwise a copy of the newest free session of that solution, otherwise nothing. A window that already holds a conversation, or gets a message while the session is read, keeps it and gets it back.
        /// </summary>
        public async Task<List<ChatMessage>> LoadLastSessionAsync()
        {
            await _restoreGate.WaitAsync().ConfigureAwait(false);

            try
            {
                var existing = GetHistoryCopy();
                if (existing.Count > 0)
                    return existing.ToList();

                var restored = await _sessionRestorer.RestoreAsync().ConfigureAwait(false);
                if (restored == null)
                    return GetHistoryCopy().ToList();

                if (TryApplyRestoredHistory(restored, out var current))
                    return restored;

                // The restored session is already the current one: without a session of its own the new chat is written into the old file.
                await _persistence.StartSessionWithMessagesAsync(current, true, CancellationToken.None).ConfigureAwait(false);
                return current;
            }
            catch (Exception ex)
            {
                InternalLogger.Error("Failed to restore the last chat session", ex);
                return GetHistoryCopy().ToList();
            }
            finally
            {
                _restoreGate.Release();
            }
        }

        /// <summary>Puts the restored conversation into an empty history; false, with the messages written meanwhile, when the history is no longer empty.</summary>
        private bool TryApplyRestoredHistory(List<ChatMessage> restored, out List<ChatMessage> current)
        {
            lock (_lock)
            {
                if (_history.Count > 0)
                {
                    current = _history.ToList();
                    return false;
                }

                ReplaceHistoryLocked(restored);
                _restoredAutomatically = true;
                current = null;
                return true;
            }
        }

        /// <summary>
        /// Normalizes history for providers (e.g. LlamaCpp) that require strict user/assistant alternation.
        /// </summary>
        public void EnsureHistoryNormalized()
        {
            if (!_providerPolicy.RequiresStrictRoleAlternation(_settingsManager.Current?.Provider)) return;

            List<ChatMessage> snapshot;
            lock (_lock)
            {
                if (_history.Count == 0 || _normalizer.IsUpToDate(_history.Count)) return;
                snapshot = _history.ToList();
            }

            _normalizer.EnsureNormalized(snapshot, _settingsManager);
        }

        /// <summary>
        /// Builds the message list (system + history); instructions and the date line close the system message.
        /// </summary>
        public List<ChatMessage> BuildUserMessagesWithHistory(string additionalSystemPrompt = null)
        {
            string systemPrompt = !string.IsNullOrEmpty(additionalSystemPrompt)
                ? additionalSystemPrompt
                : _settingsManager.SystemPrompt;

            string systemText = _systemMessage.Compose(systemPrompt);

            var messages = new List<ChatMessage>(_history.Count + 2);
            if (systemText != null)
                messages.Add(new ChatMessage("system", systemText));

            messages.AddRange(_normalizer.Compose(_history));

            return messages;
        }

        private void InvalidateCacheLocked()
        {
            _normalizer.Invalidate();
        }

        /// <summary>
        /// Builds the cards of the newest sessions of one solution folder (<paramref name="solutionKey"/> null reads every folder) from the session files one at a time, newest activity first; only the cards are kept in memory.
        /// </summary>
        public async Task<List<ChatSessionSummary>> GetChatSessionsAsync(string solutionKey)
        {
            var summaries = new List<ChatSessionSummary>();

            await _persistence.ReadSessionsAsync(solutionKey, log =>
            {
                ChatSessionSummary summary = ChatSessionSummaryBuilder.BuildOne(log);

                if (summary != null)
                    summaries.Add(summary);
            }).ConfigureAwait(false);

            return ChatSessionSummaryBuilder.Order(summaries);
        }

        /// <summary>
        /// Loads all messages for a specific session by ID, forks into a new session (so continuation does not mutate the original), and replaces in-memory history.
        /// </summary>
        public async Task<List<ChatMessage>> LoadSessionByIdAsync(string sessionId)
        {
            if (string.IsNullOrWhiteSpace(sessionId))
                return new List<ChatMessage>();

            var messages = await _persistence.LoadSessionByIdAsync(sessionId).ConfigureAwait(false);

            if (messages.Count > 0)
            {
                DiscardPendingAssistant();
                _systemMessage.Reset();

                lock (_lock)
                {
                    ReplaceHistoryLocked(messages);
                }

                await _persistence.StartSessionWithMessagesAsync(messages, false, CancellationToken.None).ConfigureAwait(false);
            }

            return messages;
        }

        /// <summary>
        /// True when the chat on screen stays when a solution is opened: it belongs to the open solution, was kept from another solution, is not on disk, or the solution was closed again before the page asked.
        /// </summary>
        public bool KeepsChatInOpenSolution()
        {
            if (GetHistoryCopy().Count == 0)
                return false;

            SolutionListing current = _persistence.CurrentSolution;

            if (current == null)
                return true;

            string key = _persistence.CurrentSessionSolutionKey;

            if (string.IsNullOrEmpty(key))
                return true;

            if (string.Equals(key, current.Key, StringComparison.OrdinalIgnoreCase))
                return true;

            if (string.Equals(key, ChatLogConstants.NoSolutionKey, StringComparison.OrdinalIgnoreCase) && _restoredAutomatically)
                return false;

            return _settingsManager?.Current?.EnableChatLogging != true
                || _persistence.IsSessionUnsaved
                || _settingsManager?.Current?.KeepChatOnSolutionChange == true;
        }

        /// <summary>
        /// True when the chat on screen has messages and does not stay when the open solution is shown, so its request is refused.
        /// </summary>
        public bool BelongsToAnotherSolution()
        {
            return GetHistoryCopy().Count > 0 && !KeepsChatInOpenSolution();
        }

        /// <summary>
        /// Writes the chat on screen as a new session when it is not on disk: in the open solution, or in the folder of the chat when no solution is open; the history stays as it is.
        /// </summary>
        public async Task EnsureSessionSavedAsync()
        {
            var history = GetHistoryCopy();

            if (history.Count == 0 || !_persistence.IsSessionUnsaved)
                return;

            await _persistence.StartSessionWithMessagesAsync(history, _persistence.CurrentSolution == null, CancellationToken.None).ConfigureAwait(false);
        }
    }
}
