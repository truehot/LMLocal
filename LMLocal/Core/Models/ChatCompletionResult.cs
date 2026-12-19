namespace LMLocal.Core.Models
{
    /// <summary>A finished chat response without the wire format of any protocol.</summary>
    internal class ChatCompletionResult
    {
        /// <summary>Text the model produced.</summary>
        public string Text { get; set; }

        /// <summary>Why the model stopped: "stop", "length", "tool_calls" or "content_filter".</summary>
        public string FinishReason { get; set; }

        /// <summary>Token usage reported by the provider; null when the response carried none.</summary>
        public TokenUsageMetadata Usage { get; set; }
    }
}
