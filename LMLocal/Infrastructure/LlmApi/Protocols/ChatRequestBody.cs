namespace LMLocal.Infrastructure.LlmApi.Protocols
{
    /// <summary>A request body ready for the wire: the JSON text and the counters of the usage log.</summary>
    internal class ChatRequestBody
    {
        /// <summary>JSON body exactly as it goes to the provider.</summary>
        public string Json { get; set; }

        /// <summary>Characters of reasoning_content the body carries; for the usage log only.</summary>
        public int ReasoningEchoChars { get; set; }

        /// <summary>Full source of the answer's provider state, including any protocol fingerprint; null when the protocol has no fingerprint.</summary>
        public string StateSource { get; set; }
    }
}
