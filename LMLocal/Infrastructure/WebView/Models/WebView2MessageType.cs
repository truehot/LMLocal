namespace LMLocal.Infrastructure.WebView
{
    /// <summary>
    /// Type of message sent from backend to WebView2 frontend.
    /// Supports streaming, tool execution, session lifecycle, and completion metadata.
    /// </summary>
    internal enum WebView2MessageType
    {
        /// <summary>
        /// Extended thinking tokens (reasoning_content or reasoning field).
        /// Streamed incrementally during model thinking phase.
        /// </summary>
        StreamThought,

        /// <summary>
        /// Response text tokens (content field).
        /// Streamed incrementally during generation phase.
        /// </summary>
        StreamContent,

        /// <summary>
        /// Generation completed normally.
        /// Sent before ChatSessionComplete to signal end of streaming.
        /// </summary>
        StreamEnd,

        /// <summary>
        /// History compaction(summarization)  started.
        /// </summary>
        CompactionStart,

        /// <summary>
        /// History compaction(summarization) completed. Closes the pair opened by CompactionStart on both
        /// paths: the end-of-session compaction and the context-overflow recovery.
        /// </summary>
        CompactionEnd,

        /// <summary>
        /// Tool invocation detected during generation.
        /// Contains tool function name, call ID, and arguments.
        /// </summary>
        StreamToolCall,

        /// <summary>
        /// A progress step emitted while a tool runs (e.g. a SubAgent round).
        /// Arrives between StreamToolCall and StreamToolEnd for the same call id.
        /// </summary>
        StreamToolStep,

        /// <summary>
        /// Tool execution completed.
        /// Signals end of tool execution phase, resuming generation.
        /// </summary>
        StreamToolEnd,

        /// <summary>
        /// A tool call waits for the user's approval: the page shows a card with the server, the tool and its arguments
        /// and answers it through ResolveToolApprovalAsync.
        /// </summary>
        StreamToolApproval,

        /// <summary>
        /// The code a tool call runs (a C# script); the page shows it under the status line of the call.
        /// </summary>
        StreamToolCode,

        /// <summary>
        /// A parallel SubAgent fan-out group has started.
        /// </summary>
        StreamToolGroupStart,

        /// <summary>
        /// A member of a parallel SubAgent fan-out group finished; carries the running completed count.
        /// </summary>
        StreamToolGroupProgress,

        /// <summary>
        /// All members of a parallel SubAgent fan-out group finished.
        /// </summary>
        StreamToolGroupEnd,

        /// <summary>
        /// Session begins (first message of a conversation generation cycle).
        /// Signals UI to initialize session state and clear previous status.
        /// </summary>
        ChatSessionStart,

        /// <summary>
        /// Session completed with metadata (finish reason, token counts).
        /// Last message before session ends.
        /// </summary>
        ChatSessionComplete,

        /// <summary>
        /// Session ended with error state.
        /// Contains error description.
        /// </summary>
        ChatSessionError,

        /// <summary>
        /// Session cancelled by user or system.
        /// Contains cancellation reason.
        /// </summary>
        ChatSessionCancelled,

        /// <summary>
        /// Tool iteration loop started (after tool execution, before next generation).
        /// Signals UI that a new iteration of the tool execution cycle is beginning.
        /// </summary>
        ChatSessionIterating,

        /// <summary>
        /// Snapshot files list has changed (files were backed up, rolled back, or committed).
        /// Sent after tool execution or when snapshot operations complete.
        /// </summary>
        SnapshotFilesChanged,

        /// <summary>
        /// The backend is waiting out a provider rate limit before retrying (Phase "Begin"), or the wait is over
        /// (Phase "End"). Carries a WaitId so an End can only clear the banner it owns.
        /// </summary>
        RateLimitWait,

        /// <summary>Live token usage of a running SubAgent, between StreamToolCall and StreamToolEnd of its call.</summary>
        StreamToolTokens,

        /// <summary>The solution changed: the page asks the host for the project instructions again; no data.</summary>
        ProjectInstructionsChanged,

        /// <summary>A solution was opened or closed; carries whether a solution is now open.</summary>
        SolutionChanged,

        /// <summary>The chat on screen was started in another solution than the one that is open now, so the prompt was not sent.</summary>
        ChatOfAnotherSolution
    }
}
