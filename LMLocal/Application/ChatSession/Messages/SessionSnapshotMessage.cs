using System.Collections.Generic;

namespace LMLocal.Application.ChatSession.Messages
{
    /// <summary>The list of files changed by the tools has changed.</summary>
    internal class SessionSnapshotMessage : SessionMessage
    {
        public SessionSnapshotMessage()
        {
            Type = SessionMessageType.SnapshotFilesChanged;
        }

        /// <summary>List of file changes with their status (created, deleted, or modified).</summary>
        public List<SessionFileChange> ChangedFiles { get; set; }
    }
}
