using System.Collections.Generic;

namespace LMLocal.Core.Models
{
    /// <summary>
    /// A single chat of an archived session: the user request and the answer that follows it, with the tool turns in between.
    /// </summary>
    public sealed class ChatLog
    {
        /// <summary>Identifier of the session the chat belongs to (GUID) as stored in the jsonl log.</summary>
        public string SessionId { get; set; }

        /// <summary>Chat entries in chronological order (oldest first).</summary>
        public List<ChatLogEntry> Entries { get; set; }
    }
}
