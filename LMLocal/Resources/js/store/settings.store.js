import { BaseStoreClass } from "@app/store/base.store.js";

class SettingsStoreClass extends BaseStoreClass {
    constructor() {
        super({
            Provider: "",
            ProviderId: null,
            LmStudioBaseUrl: "http://localhost:1234",
            TrustedServerCertificatePath: "",
            KnowledgeBasePaths: "./; ./docs",
            ApiKey: "",
            AutoLoadOnStartup: true,
            EnableHistoryCompaction: false,
            Theme: 0,
            StreamInactivityTimeoutSeconds: 20,
            EnableChatLogging: true,
            AutoLoadLastHistory: true,
            KeepChatOnSolutionChange: false,
            EnableAiTools: false,
            EnableAiWriteTools: false,
            EnableRunCommand: false,
            RunCommandApprovalMode: "ask",
            EnableSubAgents: false,
            CollapseToolCalls: false,
            ToolCallsDisplay: "flat",
            ProjectInstructions: "auto",
            Skills: "auto",
            ReviewMode: "separate",
            ChangesPanelMode: "panel",
            KeepChangesMode: "accepted",
            ReplacedAnswerMode: "keep",
            EnableCodeCollapse: false,
            OpenToolFilesInEditor: false,
            PreventCloseWhileGenerating: true,
            FlashTaskbarOnCompletion: true,
            EnableDebuggerContext: false,
            ShowTokenStats: false,
            EnableRateLimitHandling: false
        });
    }
}

const settingsStore = new SettingsStoreClass();
export default settingsStore;
