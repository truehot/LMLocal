namespace LMLocal.Application.ChatSession.Messages
{
    /// <summary>A tool call waiting for the user's approval: which server and tool, and with which arguments.</summary>
    internal class SessionToolApprovalMessage : SessionMessage
    {
        /// <summary>UI-scoped identifier of the invocation the card belongs to, the same as its StreamToolCall.</summary>
        public string CallId { get; set; }

        /// <summary>Server the call goes to.</summary>
        public string ServerName { get; set; }

        /// <summary>Canonical name of the tool.</summary>
        public string ToolName { get; set; }

        /// <summary>JSON-formatted arguments of the call, as the model sent them.</summary>
        public string ArgumentsJson { get; set; }

        /// <summary>Text the card shows as a code block instead of the raw arguments, such as a script; null for other tools.</summary>
        public string Code { get; set; }

        /// <summary>One line the card shows under <see cref="Code"/>, such as the file a script call replaces; null when there is nothing to add.</summary>
        public string CodeNote { get; set; }

        /// <summary>True when a permission covers one call with exactly these arguments: the card offers no permanent permission.</summary>
        public bool ExactCallOnly { get; set; }
    }
}
