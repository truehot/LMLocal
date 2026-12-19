using Newtonsoft.Json;

namespace LMLocal.Infrastructure.WebView.Models
{
    /// <summary>
    /// Response for SummarizeAndCompactAsync — whether the manual Summarize replaced the history and what the summary cost.
    /// </summary>
    public class SummarizeResponse
    {
        /// <summary>True when the summary replaced the history in memory; false when it was cancelled, empty or failed and the history stayed as it was.</summary>
        [JsonProperty("success")]
        public bool Success { get; set; }

        /// <summary>Prompt plus completion tokens, with the total filled from prompt and completion when the provider reported none; omitted when the summary has no token counts.</summary>
        [JsonProperty("totalTokens", NullValueHandling = NullValueHandling.Ignore)]
        public int? TotalTokens { get; set; }

        /// <summary>Tokens spent on reasoning, when the provider reported them.</summary>
        [JsonProperty("reasoningTokens", NullValueHandling = NullValueHandling.Ignore)]
        public int? ReasoningTokens { get; set; }

        /// <summary>Prompt tokens served from the provider's cache, when the provider reported them.</summary>
        [JsonProperty("cachedTokens", NullValueHandling = NullValueHandling.Ignore)]
        public int? CachedTokens { get; set; }

        /// <summary>Time from the start of the first attempt to the end of the last one, in milliseconds; 0 when there is no summary.</summary>
        [JsonProperty("durationMs")]
        public long DurationMs { get; set; }
    }
}
