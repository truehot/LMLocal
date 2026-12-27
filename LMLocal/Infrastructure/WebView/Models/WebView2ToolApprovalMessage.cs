namespace LMLocal.Infrastructure.WebView
{
    /// <summary>
    /// Message asking the page to show the approval card of a tool call.
    /// </summary>
    internal class WebView2ToolApprovalMessage : WebView2ScriptMessage
    {
        /// <summary>UI-scoped identifier of the call the card belongs to, so it lands next to the call itself.</summary>
        public string CallId { get; set; }

        /// <summary>Server the call goes to.</summary>
        public string ServerName { get; set; }

        /// <summary>Canonical name of the tool.</summary>
        public string ToolName { get; set; }

        /// <summary>JSON-formatted arguments of the call, shown as plain text.</summary>
        public string ArgumentsJson { get; set; }

        /// <summary>Code the card shows as a block instead of the arguments, such as a script; null for other tools.</summary>
        public string Code { get; set; }

        /// <summary>One line the card shows under the code, such as the file a script call replaces; null when there is nothing to add.</summary>
        public string CodeNote { get; set; }

        /// <summary>True when a permission covers one call with exactly these arguments: the card offers no permanent permission.</summary>
        public bool ExactCallOnly { get; set; }
    }
}
