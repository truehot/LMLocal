namespace LMLocal.Application.ChatSession.Messages
{
    /// <summary>One changed file of the snapshot: relative path and status.</summary>
    internal class SessionFileChange
    {
        /// <summary>Relative path from solution root.</summary>
        public string RelativePath { get; set; }

        /// <summary>"created", "deleted", or "modified".</summary>
        public string Status { get; set; }
    }
}
