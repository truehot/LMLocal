using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Application.Chat.Normalization;
using LMLocal.Core.Common;
using LMLocal.Core.Models;

namespace LMLocal.Application.Chat
{
    /// <summary>
    /// Keeps track of the chat history, including user and assistant messages, and provides methods to manipulate and retrieve the history.
    /// </summary>
    internal interface IChatHistoryManager
    {
        /// <summary>Adds a user message to history and persists it; <paramref name="displayText"/> and <paramref name="skillName"/> are UI-only and never sent to the model.</summary>
        void AddUserMessage(string content, string activeDocumentContent = null, IReadOnlyList<string> imageDataUrls = null, string displayText = null, string skillName = null);

        /// <summary>
        /// Adds an assistant message (optionally with tool calls) to history and persists it.
        /// </summary>
        void AddAssistantMessage(string content, IReadOnlyList<ToolCallRecord> toolCalls, string modelId = null);

        /// <summary>
        /// Clears all messages from history and marks a new session boundary.
        /// </summary>
        void Clear();

        /// <summary>
        /// Returns a snapshot copy of the current in-memory history.
        /// </summary>
        IReadOnlyList<ChatMessage> GetHistoryCopy();

        /// <summary>
        /// Atomically replaces history (summary + recent) only if size matches expectedSize, then persists the new session to disk; the summary answer carries <paramref name="summaryModelId"/> as its model.
        /// </summary>
        Task<bool> ReplaceHistoryAndPersistAsync(string summary, IEnumerable<ChatMessage> recent, int expectedSize, string summaryModelId);

        /// <summary>
        /// Replaces the in-memory history when its size still matches <paramref name="expectedSize"/>; nothing is written to disk.
        /// </summary>
        bool ReplaceHistoryInMemory(IReadOnlyList<ChatMessage> messages, int expectedSize);

        /// <summary>
        /// Builds a message list for the current provider.
        /// </summary>
        List<ChatMessage> BuildUserMessagesWithHistory(string additionalSystemPrompt = null);

        /// <summary>
        /// Sets the line with the date and time the chat started, which <see cref="BuildUserMessagesWithHistory"/>
        /// appends to the system message. Taken once per chat: a changed line would change the prompt prefix.
        /// </summary>
        void EnsureChatDateLine();

        /// <summary>Loads the project instructions once per chat; re-reads when the solution or mode changed.</summary>
        void EnsureProjectInstructions(IProjectInstructionsProvider provider);

        /// <summary>Loaded project instructions, or the file the next request would load; null when none.</summary>
        ProjectInstructions GetProjectInstructionsInfo(IProjectInstructionsProvider provider);

        /// <summary>
        /// Removes the assistant message an unsuccessful round committed, and drops the pending assistant state, so the retry neither sees a truncated answer nor commits its tool calls.
        /// </summary>
        void DiscardLastAssistantFromFailedRound();

        /// <summary>
        /// Replaces the in-memory history and writes it as a new session: the marker and every message go out as one append, so a restart loads the compacted history instead of the version that already overflowed.
        /// </summary>
        Task<bool> ReplaceHistoryWithNewSessionAsync(IEnumerable<ChatMessage> messages);

        /// <summary>
        /// Drops the last exchange - everything after the last user message - and replaces the history with the rest.
        /// </summary>
        Task<TruncateLastExchangeOutcome> TruncateLastExchangeAsync(bool keepUserMessage, string expectedPrompt = null);

        /// <summary>
        /// Adds tool execution result messages to history and persists them.
        /// </summary>
        void AddToolExecutionResultMessages(IEnumerable<ChatMessage> messages);

        /// <summary>
        /// Loads the last persisted session into in-memory history (if empty) and returns its messages.
        /// </summary>
        Task<List<ChatMessage>> LoadLastSessionAsync();

        /// <summary>
        /// Normalizes history for providers (e.g. LlamaCpp) that require strict user/assistant alternation and lack native tool role support.
        /// </summary>
        void EnsureHistoryNormalized();

        /// <summary>
        /// Queues an assistant with tool calls to be committed together with the next AddToolExecutionResultMessages, ensuring tool call is saved before results.
        /// </summary>
        void SetPendingAssistant(string content, IReadOnlyList<ToolCallRecord> toolCalls, string modelId = null);

        /// <summary>
        /// Drops the queued assistant tool call without committing it, so the next AddToolExecutionResultMessages call cannot resurrect a tool call that was rejected (e.g. an identical repeated call detected as a loop).
        /// </summary>
        void DiscardPendingAssistant();

        /// <summary>Reasoning text and provider state for the next assistant message committed to history (AddAssistantMessage, directly or through SetPendingAssistant); null clears them. Kept in memory only.</summary>
        void SetNextAssistantMetadata(string reasoning, ProviderState providerState);

        /// <summary>
        /// Clears history and starts a new session, carrying over the last completed step 1:1 (user message + assistant reply with text + tool calls/results in between).
        /// </summary>
        Task MoveLastExchangeToNewSessionAsync();

        /// <summary>
        /// Clears history and starts a new session, consolidating the last completed step into a clean user/assistant pair.
        /// </summary>
        Task ConsolidateLastExchangeAsync();

        /// <summary>
        /// Builds the cards of the newest sessions of one solution folder (<paramref name="solutionKey"/> null reads every folder), newest activity first.
        /// </summary>
        Task<List<ChatSessionSummary>> GetChatSessionsAsync(string solutionKey);

        /// <summary>
        /// Loads all messages for a specific session by ID and makes it the working session (replaces in-memory history without spawning a new session boundary).
        /// </summary>
        Task<List<ChatMessage>> LoadSessionByIdAsync(string sessionId);

        /// <summary>
        /// Clears history, starts a new session, and persists the provided messages in that new session.
        /// </summary>
        Task ClearAndSaveMessagesAsync(IEnumerable<ChatMessage> messages);

        /// <summary>
        /// True when the chat on screen stays when a solution is opened: it belongs to the open solution, was kept from another solution, or is not on disk.
        /// </summary>
        bool KeepsChatInOpenSolution();

        /// <summary>
        /// True when the chat on screen has messages and does not stay when the open solution is shown, so its request is refused.
        /// </summary>
        bool BelongsToAnotherSolution();

        /// <summary>
        /// Writes the chat on screen as a new session when it is not on disk: in the open solution, or in the folder of the chat when no solution is open; the history stays as it is.
        /// </summary>
        Task EnsureSessionSavedAsync();

        /// <summary>
        /// Id of the session that is being written or was loaded last (the live session), or null when nothing is
        /// persisted. Read-only: querying it never mutates state.
        /// </summary>
        Guid? CurrentSessionId { get; }
    }

    /// <summary>
    /// Outcome of dropping the last exchange from the history.
    /// </summary>
    internal enum TruncateLastExchangeOutcome
    {
        /// <summary>The history was replaced; the prompt can be answered again.</summary>
        Replaced,

        /// <summary>There is no user message, or it is a service message the model cannot be asked again.</summary>
        NothingToReplace,

        /// <summary>The last user message is not the prompt the UI was showing; nothing was changed.</summary>
        OutOfSync
    }

    internal class ChatHistoryManager : IChatHistoryManager
    {
        private readonly List<ChatMessage> _history = new List<ChatMessage>();
        private readonly object _lock = new object();
        private readonly IChatPersistenceService _persistence;
        private readonly ISettingsManager _settingsManager;
        private readonly IToolResultMarkdownFormatter _formatter;
        private readonly ITimeProvider _timeProvider;
        private readonly IProviderPolicy _providerPolicy;
        private const int LookbackLimit = 800;

        private readonly HistoryNormalizer _normalizer = new HistoryNormalizer();

        private string _pendingAssistantContent;
        private IReadOnlyList<ToolCallRecord> _pendingAssistantToolCalls;
        private string _pendingAssistantModelId;
        private string _nextAssistantReasoning;
        private ProviderState _nextAssistantProviderState;

        private string _chatDateLine;

        /// <summary>
        /// True while the history on screen is the conversation the startup auto-load put there and the user has not written in it yet.
        /// </summary>
        private bool _restoredAutomatically;

        private ProjectInstructions _projectInstructions;
        private string _projectInstructionsKey;
        private bool _projectInstructionsLoaded;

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
            _timeProvider = timeProvider;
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
            if (_timeProvider == null || _chatDateLine != null)
                return;

            _chatDateLine = CurrentDateLine.Format(_timeProvider.UtcNow, _timeProvider.LocalTimeZone);
        }

        /// <summary>Loads the project instructions once per chat, so the cached prompt prefix stays unchanged.</summary>
        public void EnsureProjectInstructions(IProjectInstructionsProvider provider)
        {
            if (provider == null)
                return;

            string key;

            try
            {
                key = provider.GetCurrentKey();
            }
            catch (Exception ex)
            {
                InternalLogger.Warn("ChatHistoryManager: cannot identify the project instructions of the solution", ex);
                return;
            }

            if (_projectInstructionsLoaded && string.Equals(key, _projectInstructionsKey, StringComparison.Ordinal))
                return;

            ProjectInstructions instructions = null;

            try
            {
                instructions = provider.Read();
            }
            catch (Exception ex)
            {
                InternalLogger.Warn("ChatHistoryManager: cannot read the project instructions", ex);
            }

            _projectInstructions = instructions;
            _projectInstructionsKey = key;
            _projectInstructionsLoaded = true;
        }

        /// <summary>Loaded project instructions, or the file the next request would load; null when none.</summary>
        public ProjectInstructions GetProjectInstructionsInfo(IProjectInstructionsProvider provider)
        {
            if (provider == null)
                return null;

            try
            {
                if (_projectInstructionsLoaded && string.Equals(provider.GetCurrentKey(), _projectInstructionsKey, StringComparison.Ordinal))
                    return _projectInstructions;

                return provider.Read();
            }
            catch (Exception ex)
            {
                InternalLogger.Warn("ChatHistoryManager: cannot describe the project instructions", ex);
                return null;
            }
        }

        /// <summary>Drops the loaded project instructions, so the next request reads the file again.</summary>
        private void ResetProjectInstructions()
        {
            _projectInstructions = null;
            _projectInstructionsKey = null;
            _projectInstructionsLoaded = false;
        }

        /// <summary>
        /// Adds a user message to history and persists it.
        /// </summary>
        public void AddUserMessage(string userPrompt, string activeDocumentContent = null, IReadOnlyList<string> imageDataUrls = null, string displayText = null, string skillName = null)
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
                SkillName = skillName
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

        /// <summary>
        /// Drops the last exchange and replaces the history with the remainder, so the old answer stays in the previous
        /// session in the log.
        /// </summary>
        public async Task<TruncateLastExchangeOutcome> TruncateLastExchangeAsync(bool keepUserMessage, string expectedPrompt = null)
        {
            List<ChatMessage> truncated;

            lock (_lock)
            {
                int lastUserIndex = _history.FindLastIndex(m => m?.Role == "user");
                if (lastUserIndex < 0)
                    return TruncateLastExchangeOutcome.NothingToReplace;

                var lastUser = _history[lastUserIndex];
                if (IsServiceUserMessage(lastUser))
                    return TruncateLastExchangeOutcome.NothingToReplace;

                if (!MatchesExpectedPrompt(lastUser, expectedPrompt))
                    return TruncateLastExchangeOutcome.OutOfSync;

                truncated = _history.GetRange(0, lastUserIndex + (keepUserMessage ? 1 : 0));
            }

            if (!await ReplaceHistoryWithNewSessionAsync(truncated, keepProviderState: true).ConfigureAwait(false))
                InternalLogger.Warn("ChatHistoryManager: the replaced history was not written to the chat log");

            return TruncateLastExchangeOutcome.Replaced;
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
            ClearInMemory();
            _chatDateLine = null;
            ResetProjectInstructions();
            _ = _persistence.MarkNewSessionAsync();
        }

        /// <summary>
        /// Clears pending assistant state and the in-memory history without touching persistence.
        /// </summary>
        private void ClearInMemory()
        {
            DiscardPendingAssistant();

            lock (_lock)
            {
                ReplaceHistoryLocked(new List<ChatMessage>());
            }
        }

        /// <summary>
        /// Clears history, starts a new session, and persists the provided messages in that new session.
        /// </summary>
        public async Task ClearAndSaveMessagesAsync(IEnumerable<ChatMessage> messages)
        {
            ClearInMemory();

            var list = messages == null
                ? new List<ChatMessage>()
                : messages.Where(m => m != null).ToList();

            if (list.Count > 0)
            {
                lock (_lock)
                {
                    ReplaceHistoryLocked(list);
                }
            }

            await _persistence.StartSessionWithMessagesAsync(list, list.Count > 0, CancellationToken.None).ConfigureAwait(false);
        }

        /// <summary>
        /// Clears history and starts a new session, carrying over the last completed step 1:1.
        /// </summary>
        public async Task MoveLastExchangeToNewSessionAsync()
        {
            List<ChatMessage> historyFragment = null;
            lock (_lock)
            {
                if (_history.Count == 0)
                    return;

                if (TryFindLastTextAnswerStep(LookbackLimit, out var start, out var end))
                    historyFragment = _history.GetRange(start, end - start + 1);
            }

            ClearInMemory();

            if (historyFragment?.Count > 0)
            {
                lock (_lock)
                {
                    ReplaceHistoryLocked(historyFragment);
                }
            }

            await _persistence.StartSessionWithMessagesAsync(
                historyFragment ?? new List<ChatMessage>(),
                historyFragment?.Count > 0,
                CancellationToken.None).ConfigureAwait(false);
        }

        /// <summary>
        /// Clears history and starts a new session, consolidating the last completed step into a clean user/assistant pair.
        /// </summary>
        public async Task ConsolidateLastExchangeAsync()
        {
            List<ChatMessage> consolidatedFragment = null;
            lock (_lock)
            {
                if (_history.Count == 0)
                    return;

                if (TryFindLastTextAnswerStep(LookbackLimit, out var start, out var end))
                {
                    var fragment = _history.GetRange(start, end - start + 1);

                    var userMessage = fragment[0];
                    var finalAssistant = fragment[fragment.Count - 1];

                    var toolCallFuncMap = new Dictionary<string, string>();
                    var toolResults = new List<(string FunctionName, string Json)>();

                    for (int i = 1; i < fragment.Count - 1; i++)
                    {
                        var msg = fragment[i];

                        if (msg.Role == "assistant" && msg.ToolCalls != null)
                        {
                            foreach (var call in msg.ToolCalls)
                            {
                                if (call != null && call.Id != null)
                                    toolCallFuncMap[call.Id] = call.Name;
                            }
                        }
                        else if (msg.Role == "tool"
                                 && msg.Content is string content
                                 && !string.IsNullOrEmpty(content)
                                 && msg.ToolCallId != null
                                 && toolCallFuncMap.TryGetValue(msg.ToolCallId, out var funcName))
                        {
                            toolResults.Add((funcName, content));
                        }
                    }

                    var originalContent = ContentTextExtractor.ExtractTextContent(userMessage.Content);
                    string consolidatedUserContent;

                    string formattedTools = toolResults.Count > 0 && _formatter != null
                        ? _formatter.FormatToolResults(toolResults)
                        : null;

                    consolidatedUserContent = string.IsNullOrEmpty(formattedTools)
                        ? originalContent
                        : originalContent + "\n\n---\n\n" + formattedTools;

                    consolidatedFragment = new List<ChatMessage>
                    {
                        new ChatMessage("user", consolidatedUserContent),
                        finalAssistant
                    };
                }
            }

            ClearInMemory();

            if (consolidatedFragment?.Count > 0)
            {
                lock (_lock)
                {
                    ReplaceHistoryLocked(consolidatedFragment);
                }
            }

            await _persistence.StartSessionWithMessagesAsync(
                consolidatedFragment ?? new List<ChatMessage>(),
                consolidatedFragment?.Count > 0,
                CancellationToken.None).ConfigureAwait(false);
        }

        /// <summary>
        /// Finds the last completed step in the trailing messages.
        /// </summary>
        private bool TryFindLastTextAnswerStep(int lookbackLimit, out int start, out int end)
        {
            start = -1;
            end = -1;

            int from = Math.Max(0, _history.Count - lookbackLimit);
            for (int i = _history.Count - 1; i >= from; i--)
            {
                var msg = _history[i];

                if (end == -1 && msg.Role == "assistant" && HasText(msg))
                {
                    end = i;
                    continue;
                }

                if (msg.Role == "user" && end != -1)
                {
                    start = i;
                    break;
                }
            }

            return start != -1 && end != -1;
        }

        /// <summary>
        /// Returns true when the message carries visible text (plain string or text content parts).
        /// </summary>
        private static bool HasText(ChatMessage m) => !string.IsNullOrWhiteSpace(ContentTextExtractor.ExtractTextContent(m.Content));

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
        /// Restores the conversation of this window for the open solution: its own last session when it has one, otherwise a copy of the newest free session of that solution, otherwise nothing. A window that already holds a conversation keeps it and gets it back.
        /// </summary>
        public async Task<List<ChatMessage>> LoadLastSessionAsync()
        {
            try
            {
                return await RestoreSessionAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                InternalLogger.Error("Failed to restore the last chat session", ex);
                return new List<ChatMessage>();
            }
        }

        /// <summary>
        /// Walks the sessions of the open solution newest first: a session of this Visual Studio installation and tab is continued under its own id, and only when there is none is the newest free session of another window loaded as a copy. The header of a session is read when the walk reaches it, so a window that finds its own conversation opens no other file.
        /// </summary>
        private async Task<List<ChatMessage>> RestoreSessionAsync()
        {
            var current = GetHistoryCopy();

            if (current.Count > 0)
                return current.ToList();

            string solutionKey = _persistence.CurrentSolutionKey;
            var sessions = await _persistence.ListSessionsAsync(solutionKey).ConfigureAwait(false);

            if (sessions == null || sessions.Count == 0)
                return new List<ChatMessage>();

            string vs = _persistence.CurrentVsKey ?? string.Empty;
            string tabId = _persistence.CurrentTabId ?? string.Empty;
            var readable = new List<ChatSessionInfo>(sessions.Count);

            foreach (var session in sessions)
            {
                if (!await _persistence.ReadSessionHeaderAsync(session).ConfigureAwait(false))
                    continue;

                readable.Add(session);

                if (!IsOwnSession(session, vs, tabId) || _persistence.IsSessionTaken(session))
                    continue;

                var own = await _persistence.LoadSessionAsync(session, continueSession: true).ConfigureAwait(false);

                if (!HasConversation(own))
                    continue;

                ApplyLoadedHistory(own);
                _restoredAutomatically = true;
                return own;
            }

            foreach (var session in readable)
            {
                if (_persistence.IsSessionTaken(session))
                    continue;

                var copy = await _persistence.LoadSessionAsync(session).ConfigureAwait(false);

                if (!HasConversation(copy))
                    continue;

                // The solution changed while its session was read: a chat of the previous one must not become a chat of the one open now.
                if (!await _persistence.TryStartCopyAsync(copy, solutionKey, CancellationToken.None).ConfigureAwait(false))
                    return new List<ChatMessage>();

                ApplyLoadedHistory(copy);
                _restoredAutomatically = true;
                return copy;
            }

            return new List<ChatMessage>();
        }

        /// <summary>
        /// A session of this Visual Studio installation and tab; sessions of earlier versions recorded neither, so they are never continued in place.
        /// </summary>
        private static bool IsOwnSession(ChatSessionInfo session, string vs, string tabId)
        {
            return session != null
                && !string.IsNullOrEmpty(vs)
                && string.Equals(session.Vs, vs, StringComparison.Ordinal)
                && string.Equals(session.TabId, tabId, StringComparison.Ordinal);
        }

        /// <summary>
        /// True when the loaded messages hold a request or an answer: a file with only its header, or with the tool steps of a crashed run, is skipped.
        /// </summary>
        private static bool HasConversation(IReadOnlyList<ChatMessage> messages)
        {
            if (messages == null)
                return false;

            foreach (var message in messages)
            {
                string role = message?.Role;

                if (string.Equals(role, "user", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(role, "assistant", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Puts the restored conversation into an empty history; a non-empty history is left alone.
        /// </summary>
        private void ApplyLoadedHistory(List<ChatMessage> messages)
        {
            lock (_lock)
            {
                if (_history.Count > 0)
                    return;

                ReplaceHistoryLocked(messages);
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

            string systemText = ComposeSystemMessage(systemPrompt, BuildProjectInstructionsBlock(_projectInstructions), _chatDateLine);

            var messages = new List<ChatMessage>(_history.Count + 2);
            if (systemText != null)
                messages.Add(new ChatMessage("system", systemText));

            messages.AddRange(_normalizer.Compose(_history));

            return messages;
        }

        /// <summary>
        /// Prompt, then project instructions, then the date line last, so the cached prefix stays unchanged; null when empty.
        /// </summary>
        private static string ComposeSystemMessage(string systemPrompt, string instructionsBlock, string chatDateLine)
        {
            if (string.IsNullOrEmpty(instructionsBlock))
            {
                if (string.IsNullOrEmpty(chatDateLine))
                    return string.IsNullOrEmpty(systemPrompt) ? null : systemPrompt;

                if (string.IsNullOrEmpty(systemPrompt))
                    return chatDateLine;

                return systemPrompt.TrimEnd() + "\n\n" + chatDateLine;
            }

            string text = string.IsNullOrEmpty(systemPrompt)
                ? instructionsBlock
                : systemPrompt.TrimEnd() + "\n\n" + instructionsBlock;

            return string.IsNullOrEmpty(chatDateLine) ? text : text + "\n\n" + chatDateLine;
        }

        /// <summary>Header with the file name, the file text, then the truncation note.</summary>
        private static string BuildProjectInstructionsBlock(ProjectInstructions instructions)
        {
            if (instructions == null || !instructions.HasText)
                return null;

            var block = new StringBuilder(instructions.Text.Length + 128);
            block.Append("Project instructions (").Append(instructions.FileName).Append("):\n");
            block.Append(instructions.Text);

            if (instructions.Truncated)
            {
                block.Append("\n\n[truncated: first ")
                    .Append(instructions.Text.Length)
                    .Append(" of ")
                    .Append(instructions.OriginalLength)
                    .Append(" characters]");
            }

            return block.ToString();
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
                _chatDateLine = null;
                ResetProjectInstructions();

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
