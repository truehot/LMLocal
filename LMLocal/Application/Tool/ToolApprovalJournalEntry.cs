using System;

namespace LMLocal.Application.Tool
{
    /// <summary>
    /// One line of the approval journal: a single tool call and who decided to run it.
    /// </summary>
    internal class ToolApprovalJournalEntry
    {
        /// <summary>UTC moment of the call; it also picks the monthly file.</summary>
        public DateTime Timestamp { get; set; }

        /// <summary>Chat session the call belongs to, or null when the chat has no session yet.</summary>
        public Guid? ChatSessionId { get; set; }

        /// <summary>Server the call goes to.</summary>
        public string ServerName { get; set; }

        /// <summary>Canonical name of the tool.</summary>
        public string ToolName { get; set; }

        /// <summary>General approval mode that was in effect for the call.</summary>
        public string Mode { get; set; }

        /// <summary>Journal the entry goes to: one of the <see cref="ToolApprovalJournals"/> values; null means MCP.</summary>
        public string Journal { get; set; }

        /// <summary>Who decided: one of the <see cref="ToolApprovalDecisions"/> values.</summary>
        public string Decision { get; set; }

        /// <summary>Arguments of the call: a command as it runs, with the full path of its folder; other calls as the model sent them, without the code of a script (its hash is in <see cref="CodeSha256"/>).</summary>
        public string ArgumentsJson { get; set; }

        /// <summary>Lowercase hex SHA-256 of the code the card showed (or would have shown); null for a call without code.</summary>
        public string CodeSha256 { get; set; }
    }

    /// <summary>Journals of approval decisions: each goes to its own monthly file.</summary>
    internal static class ToolApprovalJournals
    {
        /// <summary>Calls of MCP tools.</summary>
        public const string Mcp = "mcp";

        /// <summary>Runs of C# scripts.</summary>
        public const string Script = "script";

        /// <summary>Runs of dotnet, npm and npx commands.</summary>
        public const string Command = "command";
    }

    /// <summary>
    /// Values of <see cref="ToolApprovalJournalEntry.Decision"/>: the user on the card, or the rule that allowed the call
    /// without one.
    /// </summary>
    internal static class ToolApprovalDecisions
    {
        /// <summary>The user allowed this call only.</summary>
        public const string UserOnce = "user_once";

        /// <summary>The user allowed the tool for the chat session.</summary>
        public const string UserSession = "user_session";

        /// <summary>The user allowed the tool from now on.</summary>
        public const string UserAlways = "user_always";

        /// <summary>The configuration already allowed the tool.</summary>
        public const string ConfigAllow = "config_allow";

        /// <summary>The chat session already allowed the tool.</summary>
        public const string SessionAllow = "session_allow";

        /// <summary>The general mode allows every tool.</summary>
        public const string ModeAllow = "mode_allow";

        /// <summary>The user denied the call.</summary>
        public const string Denied = "denied";

        /// <summary>The call was cancelled while the card was open.</summary>
        public const string Canceled = "canceled";
    }
}
