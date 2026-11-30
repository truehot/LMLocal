namespace LMLocal.Application.ChatSession.Messages
{
    /// <summary>Streamed thought or content text with the current generation statistics.</summary>
    internal class SessionStreamMessage : SessionMessage
    {
        /// <summary>Total tokens generated so far in this stream.</summary>
        public int Count { get; set; }

        /// <summary>Current generation speed in tokens per second.</summary>
        public double TokensPerSecond { get; set; }
    }
}
