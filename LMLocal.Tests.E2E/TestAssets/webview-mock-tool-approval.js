// Mock: an MCP tool call that waits for the user's approval card, like the backend does before running the tool.
// Set by the test before the page loads (AddInitScriptAsync):
//   window.__approvalDisplay       'flat' | 'expanded' | 'collapsed' (default 'flat')
//   window.__approvalHostResult    true | false | 'throw' (default true): the answer of ResolveToolApprovalAsync
//   window.__approvalHostDelayMs   delay of that answer (default 0)
//   window.__approvalArguments     ArgumentsJson of the call (default a small JSON object)
//   window.__approvalCode          Code of a script call (shown as code instead of the arguments, and sent as StreamToolCode
//                                  before the card); unset for other tools
//   window.__approvalCodeNote      Line the card shows under the code, such as the file a script call replaces
//   window.__approvalToolName      ToolName of the call (default 'read_text_file')
//   window.__approvalExactCallOnly Value of ExactCallOnly on the card (default false)
// Every answer the page sends is recorded in window.__approvalCalls.
const _listeners = [];
const _timers = [];
window._listeners = _listeners;
window._mock_timers = _timers;
window.__approvalCalls = [];

window.__emitBridgeMessage = (msg) => {
    _listeners.forEach(fn => { try { fn({ data: msg }); } catch (e) { /* swallow */ } });
};

const APPROVAL_CALL_ID = 'ui_approval_001';
const APPROVAL_SERVER = 'filesystem';

function __approvalTool() {
    return window.__approvalToolName || 'read_text_file';
}

function __approvalSettings() {
    const mode = window.__approvalDisplay || 'flat';
    return JSON.stringify({ AutoLoadOnStartup: true, CollapseToolCalls: mode !== 'flat', ToolCallsDisplay: mode });
}

function __approvalArguments() {
    return window.__approvalArguments ?? '{"path":"src/app.js","limit":20}';
}

function __emitLater(msg, delay) {
    _timers.push(setTimeout(() => window.__emitBridgeMessage(msg), delay));
}

function __clearTimers() {
    while (_timers.length) {
        try { clearTimeout(_timers.shift()); } catch (e) { }
    }
}

// What the backend sends once the answer arrived: the call ends (with an error after Deny) and the answer follows.
function __finishApprovedCall(decision) {
    const denied = decision === 'deny';

    __emitLater({
        Type: 'StreamToolEnd',
        FunctionName: __approvalTool(),
        CallId: APPROVAL_CALL_ID,
        Message: denied ? 'User denied the tool call.' : 'File read (20 lines)',
        IsError: denied
    }, 30);
    __emitLater({ Type: 'StreamContent', Payload: 'Done with the file.', Count: 5, TokensPerSecond: 10.0 }, 80);
    __emitLater({ Type: 'StreamEnd' }, 150);
    __emitLater({ Type: 'ChatSessionComplete', Payload: {} }, 200);
}

const __mockBridge = {
    __webview: {
        addEventListener: (event, handler) => {
            if (event === 'message') _listeners.push(handler);
        },
        removeEventListener: (event, handler) => {
            const i = _listeners.indexOf(handler);
            if (i !== -1) _listeners.splice(i, 1);
        }
    },
    ExecutePromptAsync: async (requestJson) => {
        __emitLater({
            Type: 'StreamToolCall',
            FunctionName: __approvalTool(),
            CallId: APPROVAL_CALL_ID,
            ArgumentsJson: __approvalArguments(),
            Message: 'Running ' + __approvalTool() + '...'
        }, 50);
        // A script call: the code checked before the card goes under the status line of the call.
        if (typeof window.__approvalCode === 'string') {
            __emitLater({
                Type: 'StreamToolCode',
                FunctionName: __approvalTool(),
                CallId: APPROVAL_CALL_ID,
                Code: window.__approvalCode
            }, 90);
        }
        // No StreamToolEnd until the card is answered: the backend holds the call.
        __emitLater({
            Type: 'StreamToolApproval',
            CallId: APPROVAL_CALL_ID,
            ServerName: APPROVAL_SERVER,
            ToolName: __approvalTool(),
            ArgumentsJson: __approvalArguments(),
            Code: window.__approvalCode,
            CodeNote: window.__approvalCodeNote,
            ExactCallOnly: window.__approvalExactCallOnly === true
        }, 120);
    },
    ResolveToolApprovalAsync: async (callId, decision) => {
        window.__approvalCalls.push({ callId, decision });

        const delay = window.__approvalHostDelayMs || 0;
        if (delay > 0) await new Promise(resolve => setTimeout(resolve, delay));

        const result = window.__approvalHostResult === undefined ? true : window.__approvalHostResult;
        if (result === 'throw') throw new Error('Host is unavailable');
        if (result !== true) return result;

        __finishApprovedCall(decision);
        return true;
    },
    StopExecutionAsync: async () => {
        // Like the real backend on Stop: the waiting call gets no StreamToolEnd, the session reports ChatSessionCancelled.
        window.__stopCallCount = (window.__stopCallCount || 0) + 1;
        __clearTimers();
        setTimeout(() => {
            window.__emitBridgeMessage({ Type: 'ChatSessionCancelled', Payload: 'Generation stopped by user' });
        }, 20);
    },
    ResetHistoryWithActionAsync: async () => true,
    SummarizeAndCompactAsync: async () => true,
    CopyToClipboardAsync: async (text) => true,
    GetInstructionsAsync: async () => JSON.stringify({ tabs: [] }),
    UpdateInstructionsAsync: async (json) => true,
    GetSettingsAsync: async () => __approvalSettings(),
    UpdateSettingsAsync: async (json) => true
};

function __startMock() {
    if (typeof window.lmInit === 'function') {
        window.__instructionsOverride = {
            GetInstructionsAsync: async () => '{}',
            UpdateInstructionsAsync: async (json) => JSON.stringify({ success: true }),
            UpdateInstructionsSelectedTabAsync: async (id) => true,
        };
        window.__providersOverride = {
            GetProvidersAsync: async () => '{}',
            UpdateProvidersAsync: async (json) => true,
        };
        window.__toolsOverride = {
            GetToolsAsync: async () => JSON.stringify({ success: true, data: { tools: [] } }),
            UpdateToolsAsync: async (json) => true,
        };
        window.__modelsOverride = {
            ListModelsAsync: async () => JSON.stringify({
                models: [{ id: "test-model-1", name: "Test Model", maxTokens: 16384, supportsMaxTokens: true, isLoaded: false, supportsToolUse: null }],
                hasActiveModel: true,
                activeModel: { id: "test-model-instance", name: "Test Model", maxTokens: 16384, supportsMaxTokens: true, isLoaded: true, supportsToolUse: null },
                supportsIsLoaded: true,
                error: null
            }),
            SetActiveModelAsync: async (modelId, contextLength) => true,
        };
        window.__recentModelsOverride = {
            GetRecentModelsAsync: async () => JSON.stringify({ entries: [] }),
            RecordModelUsageAsync: async () => true,
        };
        window.__chatSessionOverride = {
            GetLastChatSessionAsync: async () => JSON.stringify({ hasSession: false, messages: [] }),
            GetChatSessionsAsync: async () => JSON.stringify({ sessions: [] }),
            GetChatSessionByIdAsync: async (sessionId) => JSON.stringify({ hasSession: false, messages: [] }),
        };
        window.__bridgeOverride = __mockBridge;
        window.__hostOverride = {
            CopyToClipboardAsync: async (text) => true,
            GetProjectInstructionsInfoAsync: async () => 'null',
            FocusAsync: async () => {},
        };
        window.__settingsOverride = {
            GetSettingsAsync: async () => __approvalSettings(),
            UpdateSettingsAsync: async (json) => true,
            TestConnectionAsync: async (json) => JSON.stringify({ success: true }),
        };
        window.__mcpOverride = {
            GetMcpConfigAsync: async () => JSON.stringify({
                success: true,
                data: { EnableMcp: true, McpApprovalMode: 'ask', McpServersJson: '{}' }
            }),
            UpdateMcpConfigAsync: async (json) => true,
            TestMcpConnectionAsync: async (json) => JSON.stringify({
                success: true,
                data: { servers: [], hasErrors: false, hasSuccesses: false }
            }),
        };
        if (typeof __mockBridge.GetSnapshotAsync !== 'function') {
            __mockBridge.GetSnapshotAsync = async () => '{}';
        }
        if (!window.__modelsConfigOverride) {
            window.__modelsConfigOverride = {
                GetModelsConfigAsync: async () => JSON.stringify({ models: [] }),
                UpdateModelsConfigAsync: async () => true
            };
        }
        window.lmInit(__mockBridge);
    } else {
        setTimeout(__startMock, 10);
    }
}

if (document.readyState === 'complete') {
    __startMock();
} else {
    window.addEventListener('load', __startMock);
}
