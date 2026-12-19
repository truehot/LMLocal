namespace LMLocal.Application.ChatSession.Messages
{
    /// <summary>History compaction finished; closes <see cref="SessionMessageType.CompactionStart"/> on both compaction paths.</summary>
    internal class SessionCompactionEndMessage : SessionMessage
    {
        /// <summary><c>true</c> when the session continues with a retry, so the UI stays busy; <c>false</c> when compaction ends the session.</summary>
        public bool Continues { get; set; }

        /// <summary>Prompt plus completion tokens of the applied summary; null when there is no summary or the provider reported no usage.</summary>
        public int? TotalTokens { get; set; }

        /// <summary>Reasoning tokens of the applied summary; null when there is none.</summary>
        public int? ReasoningTokens { get; set; }

        /// <summary>Prompt tokens served from the provider's cache; null when there is none.</summary>
        public int? CachedTokens { get; set; }

        /// <summary>Time from the start of the first attempt to the end of the last one, in milliseconds; 0 when there is no summary.</summary>
        public long DurationMs { get; set; }
    }
}
