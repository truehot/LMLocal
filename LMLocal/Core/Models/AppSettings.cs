using System;
using System.ComponentModel.DataAnnotations;

namespace LMLocal.Core.Models
{
    public class AppSettings : IEquatable<AppSettings>
    {
        /// <summary>
        /// Base URL of the LLM backend. Used to build HTTP requests.
        /// </summary>
        [Required(ErrorMessage = "LmStudioBaseUrl is required.")]
        [Url(ErrorMessage = "LmStudioBaseUrl must be a valid absolute URL.")]
        public string LmStudioBaseUrl { get; set; } = "http://localhost:1234";

        /// <summary>
        /// Path to the server's public certificate (.cer/.crt/.pem) used to trust self-signed or private CA HTTPS endpoints. Empty = default Windows trust.
        /// </summary>
        public string TrustedServerCertificatePath { get; set; } = string.Empty;

        /// <summary>
        /// Semicolon-separated paths (relative to solution root) scanned for knowledge-base .md files. Default = "./; ./docs".
        /// </summary>
        public string KnowledgeBasePaths { get; set; } = "./; ./docs";

        /// <summary>
        /// When true, the application will attempt to connect to LM Studio on startup.
        /// </summary>
        public bool AutoLoadOnStartup { get; set; } = true;

        /// <summary>
        /// When true, older conversation history is summarized into a concise summary as context limits are approached,
        /// and a request rejected by the provider for exceeding the context window is compacted and retried automatically.
        /// </summary>
        public bool EnableHistoryCompaction { get; set; } = false;

        /// <summary>
        /// UI theme preference for the application.
        /// </summary>
        [Required(ErrorMessage = "Theme is required.")]
        [EnumDataType(typeof(AppTheme), ErrorMessage = "Theme contains an invalid value.")]
        public AppTheme Theme { get; set; } = AppTheme.Dark;

        /// <summary>
        /// Stream inactivity timeout in seconds. 0 = disabled (infinite timeout). Default = 20 seconds.
        /// </summary>
        [Range(0, 200, ErrorMessage = "StreamInactivityTimeoutSeconds must be between 0 and 200.")]
        public int StreamInactivityTimeoutSeconds { get; set; } = 20;

        /// <summary>
        /// When true, chat history is saved to disk in ChatHistory folder.
        /// </summary>
        public bool EnableChatLogging { get; set; } = true;

        /// <summary>
        /// When true, the last chat history session is automatically restored on startup.
        /// </summary>
        public bool AutoLoadLastHistory { get; set; } = true;

        /// <summary>
        /// When true, the current conversation continues in the solution you open instead of being replaced with the chat of that solution.
        /// </summary>
        public bool KeepChatOnSolutionChange { get; set; } = false;

        /// <summary>
        /// API key for authenticating to remote services. Optional for most local servers.
        /// </summary>
        public string ApiKey { get; set; } = string.Empty;
        /// <summary>
        /// When true, the API keys of settings.json, providers.json and subagents.json are stored encrypted with Windows DPAPI of the current user.
        /// </summary>
        public bool ProtectApiKeysOnDisk { get; set; } = false;

        /// <summary>
        /// When true, AI Tools are enabled (read-only).
        /// </summary>
        public bool EnableAiTools { get; set; } = false;

        /// <summary>
        /// When true, AI Tools can write and modify files (requires EnableAiTools to be true).
        /// </summary>
        public bool EnableAiWriteTools { get; set; } = false;

        /// <summary>When true, the AI may run dotnet, npm and npx commands with the run_command tool.</summary>
        public bool EnableRunCommand { get; set; } = false;

        /// <summary>When a run_command call needs confirmation: "ask" shows a card unless the same command is allowed for the chat session, "allow" runs without a card; any other value works as "ask".</summary>
        public string RunCommandApprovalMode { get; set; } = "ask";

        /// <summary>
        /// When true, the SubAgent feature is enabled.
        /// </summary>
        public bool EnableSubAgents { get; set; } = false;

        /// <summary>
        /// When true, large code blocks are collapsed to limit height and keep chat history clean.
        /// </summary>
        public bool EnableCodeCollapse { get; set; } = false;

        /// <summary>
        /// When true, files created or modified by AI tools are opened directly in the Visual Studio editor.
        /// </summary>
        public bool OpenToolFilesInEditor { get; set; } = false;

        /// <summary>
        /// When true, closing Visual Studio while an AI request is running asks the user first,
        /// so a running query is not cancelled by accident.
        /// </summary>
        public bool PreventCloseWhileGenerating { get; set; } = true;

        /// <summary>
        /// When true, the Visual Studio taskbar button flashes when an AI request finishes while Visual Studio is in the
        /// background, so a result that arrives meanwhile is not missed.
        /// </summary>
        public bool FlashTaskbarOnCompletion { get; set; } = true;

        /// <summary>
        /// When true, a banner above the chat input offers to explain the current debugger stop
        /// (breakpoint or exception) while Visual Studio is in Break Mode.
        /// </summary>
        public bool EnableDebuggerContext { get; set; } = false;

        /// <summary>
        /// When true, sequential model tool executions are grouped into a single compact UI block to reduce chat clutter.
        /// </summary>
        public bool CollapseToolCalls { get; set; } = false;

        /// <summary>
        /// How tool calls are displayed in the chat: "flat" (every step stays visible), "expanded" (the steps of one
        /// answer are grouped in a block that is open while the model works) or "collapsed" (the same block, kept closed
        /// until the answer is ready).
        /// </summary>
        public string ToolCallsDisplay { get; set; }

        /// <summary>Project instruction file added to the system prompt: off, auto, lmlocal, agents, claude or copilot.</summary>
        public string ProjectInstructions { get; set; } = "auto";

        /// <summary>Folders searched for skills called with /name: off, auto, lmlocal, claude, copilot or agents.</summary>
        public string Skills { get; set; } = "auto";

        /// <summary>How Review All and single-file review show the changes: "separate" (a compare tab per file), "combined" (one window with the full files) or "combined-changes" (one window with the changed lines and their context).</summary>
        public string ReviewMode { get; set; } = "separate";

        /// <summary>How the file changes of the AI are shown in the chat: "panel" (the Changes panel), "button" (a button under the last answer) or "hidden".</summary>
        public string ChangesPanelMode { get; set; } = "panel";

        /// <summary>How long changes can be discarded: "accepted" (everything not accepted yet) or "last-request" (only the last request with file changes).</summary>
        public string KeepChangesMode { get; set; } = "accepted";

        /// <summary>What Regenerate and Edit do with the files changed by the answer they replace: "keep" or "discard".</summary>
        public string ReplacedAnswerMode { get; set; } = "keep";

        /// <summary>
        /// When true, the number of tokens (total, prompt, completion) is displayed for each message to monitor usage and costs.
        /// </summary>
        public bool ShowTokenStats { get; set; } = false;

        /// <summary>
        /// When true, a request that fails with a transient rate limit is retried once per round after the delay the server suggests.
        /// </summary>
        public bool EnableRateLimitHandling { get; set; } = false;

        /// <summary>
        /// AI provider backend: "lmstudio" (local), "ollama" (local), "openai" (custom compatible), etc..
        /// </summary>
        [Required(ErrorMessage = "Provider is required.")]
        public string Provider { get; set; } = "lmstudio";

        /// <summary>
        /// Id of the selected provider profile. Null when no specific profile is selected (legacy).
        /// </summary>
        public int? ProviderId { get; set; }

        public bool Equals(AppSettings other)
        {
            if (ReferenceEquals(this, other)) return true;
            if (other == null) return false;
            return string.Equals(LmStudioBaseUrl, other.LmStudioBaseUrl, StringComparison.OrdinalIgnoreCase)
                && AutoLoadOnStartup == other.AutoLoadOnStartup
                && EnableHistoryCompaction == other.EnableHistoryCompaction
                && Theme == other.Theme
                && StreamInactivityTimeoutSeconds == other.StreamInactivityTimeoutSeconds
                && EnableChatLogging == other.EnableChatLogging
                && AutoLoadLastHistory == other.AutoLoadLastHistory
                && KeepChatOnSolutionChange == other.KeepChatOnSolutionChange
                && EnableAiTools == other.EnableAiTools
                && EnableAiWriteTools == other.EnableAiWriteTools
                && EnableRunCommand == other.EnableRunCommand
                && string.Equals(RunCommandApprovalMode, other.RunCommandApprovalMode, StringComparison.OrdinalIgnoreCase)
                && EnableSubAgents == other.EnableSubAgents
                && EnableCodeCollapse == other.EnableCodeCollapse
                && OpenToolFilesInEditor == other.OpenToolFilesInEditor
                && PreventCloseWhileGenerating == other.PreventCloseWhileGenerating
                && FlashTaskbarOnCompletion == other.FlashTaskbarOnCompletion
                && EnableDebuggerContext == other.EnableDebuggerContext
                && CollapseToolCalls == other.CollapseToolCalls
                && string.Equals(ToolCallsDisplay, other.ToolCallsDisplay, StringComparison.OrdinalIgnoreCase)
                && string.Equals(ProjectInstructions, other.ProjectInstructions, StringComparison.OrdinalIgnoreCase)
                && string.Equals(Skills, other.Skills, StringComparison.OrdinalIgnoreCase)
                && string.Equals(ReviewMode, other.ReviewMode, StringComparison.OrdinalIgnoreCase)
                && string.Equals(ChangesPanelMode, other.ChangesPanelMode, StringComparison.OrdinalIgnoreCase)
                && string.Equals(KeepChangesMode, other.KeepChangesMode, StringComparison.OrdinalIgnoreCase)
                && string.Equals(ReplacedAnswerMode, other.ReplacedAnswerMode, StringComparison.OrdinalIgnoreCase)
                && ShowTokenStats == other.ShowTokenStats
                && EnableRateLimitHandling == other.EnableRateLimitHandling
                && string.Equals(ApiKey, other.ApiKey, StringComparison.Ordinal)
                && string.Equals(Provider, other.Provider, StringComparison.OrdinalIgnoreCase)
                && ProviderId == other.ProviderId
                && string.Equals(TrustedServerCertificatePath, other.TrustedServerCertificatePath, StringComparison.OrdinalIgnoreCase)
                && string.Equals(KnowledgeBasePaths, other.KnowledgeBasePaths, StringComparison.OrdinalIgnoreCase);
        }

        public override bool Equals(object obj) => Equals(obj as AppSettings);

        public override int GetHashCode()
        {
            unchecked
            {
                int hash = 17;
                hash = hash * 23 + (LmStudioBaseUrl != null ? StringComparer.OrdinalIgnoreCase.GetHashCode(LmStudioBaseUrl) : 0);
                hash = hash * 23 + AutoLoadOnStartup.GetHashCode();
                hash = hash * 23 + EnableHistoryCompaction.GetHashCode();
                hash = hash * 23 + Theme.GetHashCode();
                hash = hash * 23 + StreamInactivityTimeoutSeconds.GetHashCode();
                hash = hash * 23 + EnableChatLogging.GetHashCode();
                hash = hash * 23 + AutoLoadLastHistory.GetHashCode();
                hash = hash * 23 + KeepChatOnSolutionChange.GetHashCode();
                hash = hash * 23 + EnableAiTools.GetHashCode();
                hash = hash * 23 + EnableAiWriteTools.GetHashCode();
                hash = hash * 23 + EnableRunCommand.GetHashCode();
                hash = hash * 23 + (RunCommandApprovalMode != null ? StringComparer.OrdinalIgnoreCase.GetHashCode(RunCommandApprovalMode) : 0);
                hash = hash * 23 + EnableSubAgents.GetHashCode();
                hash = hash * 23 + EnableCodeCollapse.GetHashCode();
                hash = hash * 23 + OpenToolFilesInEditor.GetHashCode();
                hash = hash * 23 + PreventCloseWhileGenerating.GetHashCode();
                hash = hash * 23 + FlashTaskbarOnCompletion.GetHashCode();
                hash = hash * 23 + EnableDebuggerContext.GetHashCode();
                hash = hash * 23 + CollapseToolCalls.GetHashCode();
                hash = hash * 23 + (ToolCallsDisplay != null ? StringComparer.OrdinalIgnoreCase.GetHashCode(ToolCallsDisplay) : 0);
                hash = hash * 23 + (ProjectInstructions != null ? StringComparer.OrdinalIgnoreCase.GetHashCode(ProjectInstructions) : 0);
                hash = hash * 23 + (Skills != null ? StringComparer.OrdinalIgnoreCase.GetHashCode(Skills) : 0);
                hash = hash * 23 + (ReviewMode != null ? StringComparer.OrdinalIgnoreCase.GetHashCode(ReviewMode) : 0);
                hash = hash * 23 + (ChangesPanelMode != null ? StringComparer.OrdinalIgnoreCase.GetHashCode(ChangesPanelMode) : 0);
                hash = hash * 23 + (KeepChangesMode != null ? StringComparer.OrdinalIgnoreCase.GetHashCode(KeepChangesMode) : 0);
                hash = hash * 23 + (ReplacedAnswerMode != null ? StringComparer.OrdinalIgnoreCase.GetHashCode(ReplacedAnswerMode) : 0);
                hash = hash * 23 + ShowTokenStats.GetHashCode();
                hash = hash * 23 + EnableRateLimitHandling.GetHashCode();
                hash = hash * 23 + (ApiKey != null ? StringComparer.Ordinal.GetHashCode(ApiKey) : 0);
                hash = hash * 23 + (Provider != null ? StringComparer.OrdinalIgnoreCase.GetHashCode(Provider) : 0);
                hash = hash * 23 + ProviderId.GetHashCode();
                hash = hash * 23 + (TrustedServerCertificatePath != null ? StringComparer.OrdinalIgnoreCase.GetHashCode(TrustedServerCertificatePath) : 0);
                hash = hash * 23 + (KnowledgeBasePaths != null ? StringComparer.OrdinalIgnoreCase.GetHashCode(KnowledgeBasePaths) : 0);
                return hash;
            }
        }
    }
}
