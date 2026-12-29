using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Core.Models;

namespace LMLocal.Application.Chat
{
    /// <summary>Keeps track of the chat history, including user and assistant messages, and provides methods to manipulate and retrieve the history.</summary>
    internal interface IChatHistoryManager
    {
        /// <summary>Adds a user message to history and persists it; <paramref name="displayText"/>, <paramref name="skillName"/> and <paramref name="requestId"/> are UI and history bookkeeping only and never sent to the model.</summary>
        void AddUserMessage(string content, string activeDocumentContent = null, IReadOnlyList<string> imageDataUrls = null, string displayText = null, string skillName = null, string requestId = null);

        /// <summary>Adds an assistant message (optionally with tool calls) to history and persists it.</summary>
        void AddAssistantMessage(string content, IReadOnlyList<ToolCallRecord> toolCalls, string modelId = null);

        /// <summary>Clears all messages from history and marks a new session boundary.</summary>
        void Clear();

        /// <summary>Returns a snapshot copy of the current in-memory history.</summary>
        IReadOnlyList<ChatMessage> GetHistoryCopy();

        /// <summary>Atomically replaces history (summary + recent) only if size matches expectedSize, then persists the new session to disk; the summary answer carries <paramref name="summaryModelId"/> as its model.</summary>
        Task<bool> ReplaceHistoryAndPersistAsync(string summary, IEnumerable<ChatMessage> recent, int expectedSize, string summaryModelId);

        /// <summary>Replaces the in-memory history when its size still matches <paramref name="expectedSize"/>; nothing is written to disk.</summary>
        bool ReplaceHistoryInMemory(IReadOnlyList<ChatMessage> messages, int expectedSize);

        /// <summary>Builds a message list for the current provider.</summary>
        List<ChatMessage> BuildUserMessagesWithHistory(string additionalSystemPrompt = null);

        /// <summary>Sets the line with the date and time the chat started, which <see cref="BuildUserMessagesWithHistory"/> appends to the system message. Taken once per chat: a changed line would change the prompt prefix.</summary>
        void EnsureChatDateLine();

        /// <summary>Loads the project instructions once per chat; re-reads when the solution or mode changed.</summary>
        void EnsureProjectInstructions(IProjectInstructionsProvider provider);

        /// <summary>Loaded project instructions, or the file the next request would load; null when none.</summary>
        ProjectInstructions GetProjectInstructionsInfo(IProjectInstructionsProvider provider);

        /// <summary>Removes the assistant message an unsuccessful round committed, and drops the pending assistant state, so the retry neither sees a truncated answer nor commits its tool calls.</summary>
        void DiscardLastAssistantFromFailedRound();

        /// <summary>Replaces the in-memory history and writes it as a new session: the marker and every message go out as one append, so a restart loads the compacted history instead of the version that already overflowed.</summary>
        Task<bool> ReplaceHistoryWithNewSessionAsync(IEnumerable<ChatMessage> messages);

        /// <summary>Tells whether <see cref="TruncateLastExchangeAsync"/> would replace the last exchange and which request it belongs to; changes nothing.</summary>
        TruncateLastExchangeResult CheckLastExchange(string expectedPrompt = null);

        /// <summary>Drops the last exchange - everything after the last user message - and replaces the history with the rest. A kept user message gets <paramref name="newRequestId"/> as the id of the request that now answers it.</summary>
        Task<TruncateLastExchangeResult> TruncateLastExchangeAsync(bool keepUserMessage, string expectedPrompt = null, string newRequestId = null);

        /// <summary>Adds tool execution result messages to history and persists them.</summary>
        void AddToolExecutionResultMessages(IEnumerable<ChatMessage> messages);

        /// <summary>Loads the last persisted session into in-memory history (if empty) and returns its messages; when the history holds messages, or gets some while the session is read, it is kept and returned instead.</summary>
        Task<List<ChatMessage>> LoadLastSessionAsync();

        /// <summary>Normalizes history for providers (e.g. LlamaCpp) that require strict user/assistant alternation and lack native tool role support.</summary>
        void EnsureHistoryNormalized();

        /// <summary>Queues an assistant with tool calls to be committed together with the next AddToolExecutionResultMessages, ensuring tool call is saved before results.</summary>
        void SetPendingAssistant(string content, IReadOnlyList<ToolCallRecord> toolCalls, string modelId = null);

        /// <summary>Drops the queued assistant tool call without committing it, so the next AddToolExecutionResultMessages call cannot resurrect a tool call that was rejected (e.g. an identical repeated call detected as a loop).</summary>
        void DiscardPendingAssistant();

        /// <summary>Reasoning text and provider state for the next assistant message committed to history (AddAssistantMessage, directly or through SetPendingAssistant); null clears them. Kept in memory only.</summary>
        void SetNextAssistantMetadata(string reasoning, ProviderState providerState);

        /// <summary>Clears history and starts a new session, carrying over the last completed step 1:1 (user message + assistant reply with text + tool calls/results in between).</summary>
        Task MoveLastExchangeToNewSessionAsync();

        /// <summary>Clears history and starts a new session, consolidating the last completed step into a clean user/assistant pair.</summary>
        Task ConsolidateLastExchangeAsync();

        /// <summary>Builds the cards of the newest sessions of one solution folder (<paramref name="solutionKey"/> null reads every folder), newest activity first.</summary>
        Task<List<ChatSessionSummary>> GetChatSessionsAsync(string solutionKey);

        /// <summary>Loads all messages for a specific session by ID and makes it the working session (replaces in-memory history without spawning a new session boundary).</summary>
        Task<List<ChatMessage>> LoadSessionByIdAsync(string sessionId);

        /// <summary>Clears history, starts a new session, and persists the provided messages in that new session.</summary>
        Task ClearAndSaveMessagesAsync(IEnumerable<ChatMessage> messages);

        /// <summary>True when the chat on screen stays when a solution is opened: it belongs to the open solution, was kept from another solution, or is not on disk.</summary>
        bool KeepsChatInOpenSolution();

        /// <summary>True when the chat on screen has messages and does not stay when the open solution is shown, so its request is refused.</summary>
        bool BelongsToAnotherSolution();

        /// <summary>Writes the chat on screen as a new session when it is not on disk: in the open solution, or in the folder of the chat when no solution is open; the history stays as it is.</summary>
        Task EnsureSessionSavedAsync();

        /// <summary>Id of the session that is being written or was loaded last (the live session), or null when nothing is persisted. Read-only: querying it never mutates state.</summary>
        Guid? CurrentSessionId { get; }
    }
}
