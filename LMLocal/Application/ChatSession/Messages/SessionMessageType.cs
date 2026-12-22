namespace LMLocal.Application.ChatSession.Messages
{
    /// <summary>Protocol-neutral kind of a session message; each UI host maps it to its own wire type.</summary>
    internal enum SessionMessageType
    {
        /// <summary>Extended thinking tokens of the model, streamed incrementally.</summary>
        StreamThought,

        /// <summary>Response text tokens, streamed incrementally.</summary>
        StreamContent,

        /// <summary>Generation completed normally, before <see cref="ChatSessionComplete"/>.</summary>
        StreamEnd,

        /// <summary>History compaction (summarization) started.</summary>
        CompactionStart,

        /// <summary>History compaction finished; closes the pair opened by <see cref="CompactionStart"/>.</summary>
        CompactionEnd,

        /// <summary>Tool invocation detected during generation.</summary>
        StreamToolCall,

        /// <summary>A progress step emitted while a tool runs.</summary>
        StreamToolStep,

        /// <summary>Tool execution completed.</summary>
        StreamToolEnd,

        /// <summary>A tool call waits for the user's approval; the answer comes back through the approval service.</summary>
        StreamToolApproval,

        /// <summary>The code a tool call runs (a script), sent once it is known so the chat can show it under the call.</summary>
        StreamToolCode,

        /// <summary>A parallel SubAgent fan-out group has started.</summary>
        StreamToolGroupStart,

        /// <summary>A member of a parallel SubAgent fan-out group finished.</summary>
        StreamToolGroupProgress,

        /// <summary>All members of a parallel SubAgent fan-out group finished.</summary>
        StreamToolGroupEnd,

        /// <summary>Session begins (first message of a conversation generation cycle).</summary>
        ChatSessionStart,

        /// <summary>Session completed with metadata (finish reason, token counts).</summary>
        ChatSessionComplete,

        /// <summary>Session ended with an error state.</summary>
        ChatSessionError,

        /// <summary>Session cancelled by the user or the system.</summary>
        ChatSessionCancelled,

        /// <summary>Tool iteration loop started (after tool execution, before the next generation).</summary>
        ChatSessionIterating,

        /// <summary>Snapshot files list has changed (files were backed up, rolled back, or committed).</summary>
        SnapshotFilesChanged,

        /// <summary>The backend is waiting out a provider rate limit before retrying (phase "Begin"), or the wait is over ("End").</summary>
        RateLimitWait,

        /// <summary>Live token usage of a running SubAgent, between StreamToolCall and StreamToolEnd of its call.</summary>
        StreamToolTokens,

        /// <summary>The solution changed, so the project instruction file may be another one; sent outside a session.</summary>
        ProjectInstructionsChanged,

        /// <summary>A solution was opened or closed; sent outside a session.</summary>
        SolutionChanged,

        /// <summary>The chat on screen was started in another solution than the one that is open now, so the prompt was not sent.</summary>
        ChatOfAnotherSolution
    }
}
