namespace LMLocal.Application.ChatSession.Messages
{
    /// <summary>History compaction finished; closes <see cref="SessionMessageType.CompactionStart"/> on both compaction paths.</summary>
    internal class SessionCompactionEndMessage : SessionMessage
    {
        /// <summary><c>true</c> when the session continues with a retry, so the UI stays busy; <c>false</c> when compaction ends the session.</summary>
        public bool Continues { get; set; }
    }
}
