using System.Collections.Generic;

namespace LMLocal.Application.ChatSession.Messages
{
    /// <summary>A parallel SubAgent fan-out group and its progress.</summary>
    internal class SessionToolGroupMessage : SessionMessage
    {
        /// <summary>Identifier of the group, identical across its start/progress/end messages.</summary>
        public string GroupId { get; set; }

        /// <summary>Call id of every agent in the group, in the original call order.</summary>
        public IReadOnlyList<string> CallIds { get; set; }

        /// <summary>Total number of agents in the group.</summary>
        public int Total { get; set; }

        /// <summary>Number of agents that have finished so far.</summary>
        public int Completed { get; set; }
    }
}
