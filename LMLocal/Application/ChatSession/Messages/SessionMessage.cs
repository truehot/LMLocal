namespace LMLocal.Application.ChatSession.Messages
{
    /// <summary>Base message of a chat session: what the orchestrator tells its UI host.</summary>
    internal class SessionMessage
    {
        /// <summary>Kind of the message.</summary>
        public SessionMessageType Type { get; set; }

        /// <summary>String payload (usually the streamed text or an error message).</summary>
        public string Payload { get; set; }
    }
}
