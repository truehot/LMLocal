using Newtonsoft.Json;

namespace LMLocal.Infrastructure.WebView
{
    /// <summary>
    /// Sent when history compaction (summarization) finished. Closes the pair opened by
    /// <see cref="WebView2MessageType.CompactionStart"/> on both compaction paths.
    /// </summary>
    internal class WebView2CompactionEndMessage : WebView2ScriptMessage
    {
        /// <summary>
        /// <c>true</c> when the same session continues with a retry, so the front end must open a new
        /// message and stay in <c>PROCESSING</c> instead of returning to idle; <c>false</c> when the
        /// compaction simply ends the session.
        /// </summary>
        [JsonProperty("Continues")]
        public bool Continues { get; set; }

        /// <summary>Prompt plus completion tokens of the applied summary; null when there is no summary or the provider reported no usage.</summary>
        [JsonProperty("TotalTokens")]
        public int? TotalTokens { get; set; }

        /// <summary>Reasoning tokens of the applied summary; null when there is none.</summary>
        [JsonProperty("ReasoningTokens")]
        public int? ReasoningTokens { get; set; }

        /// <summary>Prompt tokens served from the provider's cache; null when there is none.</summary>
        [JsonProperty("CachedTokens")]
        public int? CachedTokens { get; set; }

        /// <summary>Time from the start of the first attempt to the end of the last one, in milliseconds; 0 when there is no summary.</summary>
        [JsonProperty("DurationMs")]
        public long DurationMs { get; set; }
    }
}
