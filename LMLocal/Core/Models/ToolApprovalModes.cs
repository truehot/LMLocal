namespace LMLocal.Core.Models
{
    /// <summary>
    /// When a tool call needs the user's confirmation: the values of <see cref="McpConfigFile.McpApprovalMode"/> and of the scripts approval mode.
    /// </summary>
    public static class ToolApprovalModes
    {
        /// <summary>A card for every call.</summary>
        public const string Ask = "ask";

        /// <summary>A card for the first call of each tool in a chat session, then none.</summary>
        public const string Session = "session";

        /// <summary>No cards at all.</summary>
        public const string Allow = "allow";

        /// <summary>
        /// A known mode as it is; anything else, including a missing value, as <see cref="Ask"/>, the mode that asks the most.
        /// </summary>
        public static string Normalize(string mode)
        {
            switch ((mode ?? string.Empty).Trim().ToLowerInvariant())
            {
                case Session:
                    return Session;
                case Allow:
                    return Allow;
                default:
                    return Ask;
            }
        }
    }
}
