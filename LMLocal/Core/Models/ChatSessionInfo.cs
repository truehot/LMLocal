using System;

namespace LMLocal.Core.Models
{
    /// <summary>
    /// Header of a persisted chat session: what its session_start line recorded plus where its file lives.
    /// </summary>
    public sealed class ChatSessionInfo
    {
        /// <summary>Session identifier, the name of the session file without extension.</summary>
        public string SessionId { get; set; }

        /// <summary>Solution path recorded when the session started: the .sln file, the folder when there is no .sln, null when no solution was open.</summary>
        public string Solution { get; set; }

        /// <summary>Visual Studio installation and hive that started the session, as VSSPROPID_VirtualRegistryRoot returned it; null for sessions of earlier versions.</summary>
        public string Vs { get; set; }

        /// <summary>Tab that started the session; the window is not split into tabs yet, so it is always main.</summary>
        public string TabId { get; set; }

        /// <summary>UTC time of the session_start line, or <see cref="DateTime.MinValue"/> when the line carries none.</summary>
        public DateTime Created { get; set; }

        /// <summary>UTC time of the last write to the session file.</summary>
        public DateTime Updated { get; set; }

        /// <summary>Name of the solution folder that holds the session file, or no-solution for sessions without an open solution.</summary>
        public string SolutionKey { get; set; }

        /// <summary>Full path of the session file.</summary>
        public string FilePath { get; set; }
    }
}
