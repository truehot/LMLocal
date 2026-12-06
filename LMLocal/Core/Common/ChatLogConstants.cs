namespace LMLocal.Core.Common
{
    /// <summary>
    /// Shared constants for the JSON Lines chat log format.
    /// </summary>
    public static class ChatLogConstants
    {
        /// <summary>Default limit for the session list returned by GetChatSessionsAsync.</summary>
        public const int DefaultSessionListLimit = 300;

        /// <summary>Folder of the session files written while no solution is open.</summary>
        public const string NoSolutionKey = "no-solution";

        /// <summary>Upper bound on the newest session files one chat scan reads.</summary>
        public const int MaxSessionsToRead = 100;
    }
}
