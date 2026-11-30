namespace LMLocal.Application.ChatSession.Messages
{
    /// <summary>A new iteration of the tool loop starts (<see cref="SessionMessageType.ChatSessionIterating"/>).</summary>
    internal class SessionIteratingMessage : SessionMessage
    {
        /// <summary>1-based number of the round that just finished.</summary>
        public int RoundNumber { get; set; }

        /// <summary>Number of tool calls the round produced; 0 for the final round.</summary>
        public int ToolCount { get; set; }

        /// <summary>Whether no further round follows this one.</summary>
        public bool IsFinalRound { get; set; }

        /// <summary>Estimate of the tokens taken by the tool results that will be prepended to the next round's prompt.</summary>
        public int? EstimatedToolResultTokens { get; set; }
    }
}
