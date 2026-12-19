namespace LMLocal.Application.ChatSession.Messages
{
    /// <summary>Aggregated statistics sent with <see cref="SessionMessageType.ChatSessionComplete"/>.</summary>
    internal class SessionCompleteMessage : SessionMessage
    {
        /// <summary>Reason why generation stopped: "stop", "length", "tool_calls", "content_filter".</summary>
        public string FinishReason { get; set; }

        /// <summary>Total tokens used in the last round: prompt + completion.</summary>
        public int? TotalTokens { get; set; }

        /// <summary>Number of tokens in the input prompt of the last round.</summary>
        public int? PromptTokens { get; set; }

        /// <summary>Number of tokens generated in completion of the last round.</summary>
        public int? CompletionTokens { get; set; }

        /// <summary>Sum of prompt tokens across ALL rounds of this request.</summary>
        public int? RequestPromptTokens { get; set; }

        /// <summary>Sum of completion tokens across ALL rounds of this request.</summary>
        public int? RequestCompletionTokens { get; set; }

        /// <summary>Sum of cached prompt tokens across ALL rounds of this request.</summary>
        public int? RequestCachedTokens { get; set; }

        /// <summary>Number of tokens spent on reasoning (for reasoning-capable models).</summary>
        public int? ReasoningTokens { get; set; }

        /// <summary>Number of prompt tokens served from the provider's cache (cache hit).</summary>
        public int? CachedTokens { get; set; }

        /// <summary>Average tokens per second during the generation session.</summary>
        public double TokensPerSecond { get; set; }

        /// <summary>True when the history summary starts right after this message, so the UI stays busy instead of accepting a prompt.</summary>
        public bool SummaryFollows { get; set; }
    }
}
