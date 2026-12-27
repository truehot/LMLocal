namespace LMLocal.Application.Tool
{
    /// <summary>
    /// What the approval rules say about one tool call: whether the user has to confirm it, and which rule may already
    /// allow it without a card.
    /// </summary>
    internal class ToolApprovalRequirement
    {
        /// <summary>True when the tool needs a confirmation; a tool of another source is never asked about.</summary>
        public bool Required { get; set; }

        /// <summary>Server the call goes to; null when the requirement does not apply.</summary>
        public string ServerName { get; set; }

        /// <summary>Canonical name of the tool, as its server publishes it; null when the requirement does not apply.</summary>
        public string ToolName { get; set; }

        /// <summary>General approval mode of the configuration at the moment of the call.</summary>
        public string Mode { get; set; }

        /// <summary>True when the configuration allows this tool without a card.</summary>
        public bool AllowedByConfig { get; set; }

        /// <summary>
        /// True when a session permission covers one call with exactly its arguments and the fixed arguments the check
        /// before the card produced: the same tool with other arguments asks again, and an "always" answer counts for one call only.
        /// </summary>
        public bool ExactCallOnly { get; set; }

        /// <summary>Journal the decision is written to: one of the <see cref="ToolApprovalJournals"/> values.</summary>
        public string Journal { get; set; }

        /// <summary>A call no rule asks about: no card, no journal entry.</summary>
        public static ToolApprovalRequirement NotRequired()
        {
            return new ToolApprovalRequirement { Required = false };
        }
    }
}
