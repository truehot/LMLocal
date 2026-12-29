// Mock for the SolutionChanged message: auto-load is on, the last session of the solution is
// "restored prompt" / "restored response", and the mock records the clear action, the stop
// signal and how often the last session is requested. Streaming is slow so a test can change
// the solution while an answer is still running.
const _listeners = [];
const _timers = [];
window._listeners = _listeners;
window._mock_timers = _timers;
window.__resetAction = null;
window.__resetResult = true;
window.__stopCalls = 0;
window.__lastSessionCalls = 0;
window.__keepsChat = false;
window.__promptResponds = true;
window.__lastSessionDelay = 0;
window.__hostHasHistory = false;
window.__writeTools = false;
window.__settingsFail = false;

window.__emitBridgeMessage = (msg) => {
    _listeners.forEach(fn => { try { fn({ data: msg }); } catch (e) { /* swallow */ } });
};

const __settings = () => JSON.stringify({ AutoLoadOnStartup: true, EnableChatLogging: true, AutoLoadLastHistory: true, EnableAiWriteTools: window.__writeTools === true });

const __getSettings = async () => {
    if (window.__settingsFail) throw new Error('settings failed');
    return __settings();
};

const __restoredSession = JSON.stringify({
    hasSession: true,
    messages: [
        { role: "user", content: "restored prompt" },
        { role: "assistant", content: "restored response" }
    ]
});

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
        if (window.__promptResponds === false) return;

        _timers.push(setTimeout(() => {
            _listeners.forEach(fn => fn({
                data: { Type: 'StreamContent', Payload: 'still answering', Count: 3, TokensPerSecond: 15.5 }
            }));
        }, 50));
        _timers.push(setTimeout(() => {
            _listeners.forEach(fn => fn({ data: { Type: 'StreamEnd' } }));
        }, 3000));
        _timers.push(setTimeout(() => {
            _listeners.forEach(fn => fn({
                data: { Type: 'ChatSessionComplete', TotalTokens: 3, ReasoningTokens: 0, CachedTokens: 0, TokensPerSecond: 15.5 }
            }));
        }, 3050));
    },
    StopExecutionAsync: async () => {
        window.__stopCalls++;
        while (_timers.length) {
            try { clearTimeout(_timers.shift()); } catch (e) { }
        }
        _timers.push(setTimeout(() => {
            _listeners.forEach(fn => fn({ data: { Type: 'StreamEnd' } }));
        }, 50));
        _timers.push(setTimeout(() => {
            _listeners.forEach(fn => fn({
                data: { Type: 'ChatSessionComplete', TotalTokens: 3, ReasoningTokens: 0, CachedTokens: 0, TokensPerSecond: 15.5 }
            }));
        }, 100));
    },
    ResetHistoryWithActionAsync: async (action) => {
        window.__resetAction = action;
        if (window.__resetResult) window.__hostHasHistory = false;
        return window.__resetResult;
    },
    KeepsChatInOpenSolutionAsync: async () => {
        if (window.__keepsChat === 'throw') throw new Error('keepsChat failed');
        if (window.__keepsChat === 'history') return window.__hostHasHistory;
        return window.__keepsChat === true;
    },
    CopyToClipboardAsync: async (text) => true,
    GetInstructionsAsync: async () => JSON.stringify({ tabs: [] }),
    UpdateInstructionsAsync: async (json) => true,
    GetSettingsAsync: __getSettings,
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
            GetProvidersAsync: async () => JSON.stringify({
                success: true,
                data: { providers: [], providerTypes: [{ key: 'openai', displayName: 'OpenAI' }] }
            }),
            UpdateProvidersAsync: async (json) => true,
        };
        window.__toolsOverride = {
            GetToolsAsync: async () => JSON.stringify({ success: true, data: { tools: [] } }),
            UpdateToolsAsync: async (json) => true,
        };
        window.__modelsOverride = {
            ListModelsAsync: async () => {
                while (window.__holdModels) await new Promise(resolve => setTimeout(resolve, 20));
                if (window.__modelsError) return JSON.stringify({ models: [], error: window.__modelsError });
                return JSON.stringify({
                models: [{ id: "test-model-1", name: "Test Model", maxTokens: 16384, supportsMaxTokens: true, isLoaded: false, supportsToolUse: null }],
                hasActiveModel: true,
                activeModel: { id: "test-model-instance", name: "Test Model", maxTokens: 16384, supportsMaxTokens: true, isLoaded: true, supportsToolUse: null },
                supportsIsLoaded: true,
                error: null
                });
            },
            SetActiveModelAsync: async (modelId, contextLength) => true,
        };
        window.__recentModelsOverride = {
            GetRecentModelsAsync: async () => JSON.stringify({ entries: [] }),
            RecordModelUsageAsync: async () => true,
        };
        window.__chatSessionOverride = {
            GetLastChatSessionAsync: async () => {
                window.__lastSessionCalls++;
                while (window.__holdLastSession) await new Promise(resolve => setTimeout(resolve, 20));
                if (window.__lastSessionDelay) await new Promise(resolve => setTimeout(resolve, window.__lastSessionDelay));
                window.__hostHasHistory = true;
                return __restoredSession;
            },
            GetCurrentChatHistoryAsync: async () => JSON.stringify({ hasSession: false, messages: [] }),
            GetChatSessionsAsync: async () => JSON.stringify({ sessions: [] }),
            GetChatSessionByIdAsync: async (sessionId) => __restoredSession,
        };
        window.__bridgeOverride = __mockBridge;
        window.__hostOverride = {
            CopyToClipboardAsync: async (text) => true,
            GetProjectInstructionsInfoAsync: async () => 'null',
            FocusAsync: async () => {},
        };
        window.__settingsOverride = {
            GetSettingsAsync: __getSettings,
            UpdateSettingsAsync: async (json) => true,
            TestConnectionAsync: async (json) => JSON.stringify({ success: true }),
        };
        window.__mcpOverride = {
            GetMcpConfigAsync: async () => JSON.stringify({ success: true, data: { EnableMcp: false, McpServersJson: '{}' } }),
            UpdateMcpConfigAsync: async (json) => true,
            TestMcpConnectionAsync: async (json) => JSON.stringify({ success: true, data: { servers: [], hasErrors: false, hasSuccesses: false } }),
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
