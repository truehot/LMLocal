const __mockBridge = {
    __webview: {
        addEventListener: () => {},
        removeEventListener: () => {}
    },
    ExecutePromptAsync: async (requestJson) => {},
    StopExecutionAsync: async () => {},
    ResetHistoryWithActionAsync: async () => true,
    SummarizeAndCompactAsync: async () => true,
    CopyToClipboardAsync: async (text) => true,
    GetSnapshotAsync: async () => true,
    DiscardChangesAsync: async () => true,
    AcceptChangesAsync: async () => true,
    ReviewFileAsync: async () => true,
    ReviewAllFilesAsync: async () => true,
    OpenAllFilesAsync: async () => true,
    DiscardFileAsync: async () => true,
    AcceptFileAsync: async () => true,
    GetInstructionsAsync: async () => {
        console.log('[mock] GetInstructionsAsync called');
        return JSON.stringify({ tabs: [] });
    },
    UpdateInstructionsAsync: async (json) => {
        console.log('[mock] UpdateInstructionsAsync called');
        return true;
    },
    GetProvidersAsync: async () => {
        console.log('[mock] GetProvidersAsync called');
        return JSON.stringify({
            success: true,
            data: {
                providers: [],
                providerTypes: [
                    { key: 'openai', displayName: 'OpenAI' },
                    { key: 'ollama', displayName: 'Ollama' }
                ]
            }
        });
    },
    UpdateProvidersAsync: async (json) => {
        console.log('[mock] UpdateProvidersAsync called with:', json);
        return true;
    },
    GetToolsAsync: async () => {
        console.log('[mock] GetToolsAsync called');
        return JSON.stringify({
            success: true,
            data: {
                tools: [
                    { id: 'tool-1', name: 'read_file', description: 'Read file contents', enabled: true },
                    { id: 'tool-2', name: 'write_file', description: 'Write file contents', enabled: false },
                    { id: 'tool-3', name: 'search_files', description: 'Search for files', enabled: true }
                ]
            }
        });
    },
    UpdateToolsAsync: async (json) => {
        console.log('[mock] UpdateToolsAsync called with:', json);
        return true;
    }
};

// Pre-built session data for E2E tests
// "models" mirrors ChatSessionSummary.Models: unique model ids in order of first use.
// The last session keeps no models on purpose — it stands for a log written before model ids were persisted.
// "solution" mirrors ChatSessionSummary.Solution: the solution of the first line of the session, or none.
const __MOCK_SESSIONS = [
    {
        sessionId: "session-aaa-111",
        prompt: "How do I refactor this class to use dependency injection?",
        timestamp: "2025-01-15T10:30:00.000Z",
        messageCount: 12,
        models: ["qwen3-coder"],
        solution: { name: "LMLocal", path: "D:\\Work\\lmlocal\\LMLocal.sln" }
    },
    {
        sessionId: "session-bbb-222",
        prompt: "What does the error CS1061 mean and how to fix it?",
        timestamp: "2025-01-14T08:15:00.000Z",
        messageCount: 5,
        models: ["qwen3-coder", "deepseek-chat"]
    },
    {
        sessionId: "session-ccc-333",
        prompt: "Generate unit tests for the OrderService class",
        timestamp: "2025-01-13T16:45:00.000Z",
        messageCount: 24
    }
];

const __MOCK_CURRENT_SOLUTION = { key: "mock-solution-lmlocal", name: "LMLocal", path: "D:\\Work\\lmlocal\\LMLocal.sln" };

// The solutions the selection above the list offers: the open one is not part of the list, it comes from currentSolution.
const __MOCK_SOLUTIONS = [
    { key: "mock-solution-build", name: "BuildFixture", path: "D:\\Work\\build\\BuildFixture.sln" },
    { key: "mock-solution-lmlocal", name: "LMLocal", path: "D:\\Work\\lmlocal\\LMLocal.sln" }
];

// Folder of the solution each session belongs to.
const __MOCK_SESSION_FOLDERS = {
    "session-aaa-111": "mock-solution-lmlocal",
    "session-bbb-222": "mock-solution-build",
    "session-ccc-333": "mock-solution-build"
};

// Requests the dialog makes, so a test can check that a closed dialog leaves no handler behind.
window.__mockChatHistoryCalls = { sessions: 0, session: 0 };

// Milliseconds the list of the sessions is held back, so a test can close the dialog while it loads.
window.__mockChatHistoryDelayMs = 0;

// Session lists still held back, so a test can wait until a request of a closed dialog has answered.
window.__mockChatHistoryPending = 0;

// When set, the open solution has no sessions, so the empty state of that solution can be checked.
window.__mockChatHistoryEmptySolution = false;

/** Sessions of the requested solution folder; "*" is the open solution and an empty key stands for every folder. */
function __mockSessionsOf(solutionKey) {
    if (solutionKey === '*') {
        return window.__mockChatHistoryEmptySolution
            ? []
            : __MOCK_SESSIONS.filter(session => __MOCK_SESSION_FOLDERS[session.sessionId] === __MOCK_CURRENT_SOLUTION.key);
    }

    if (!solutionKey) return __MOCK_SESSIONS;

    return __MOCK_SESSIONS.filter(session => __MOCK_SESSION_FOLDERS[session.sessionId] === solutionKey);
}

const __MOCK_SESSION_MESSAGES = {
    // Two assistant answers, the second one preceded by a tool round, so the chat/copy tests can
    // check that every answer gets its own copy button and that the "steps taken" note is not copied.
    // modelId mirrors the model_id persisted per message and drives the note of a restored CoT.
    // toolCalls mirror ChatToolCallResponse and the results of the calls are never sent to the page.
    "session-aaa-111": [
        { role: "user", content: "How do I refactor this class to use dependency injection?" },
        { role: "assistant", content: "**First answer** with `inline` code.", modelId: "qwen3-coder" },
        { role: "user", content: "Now add unit tests for it." },
        { role: "assistant", content: null, modelId: "qwen3-coder", toolCalls: [{ id: "call_1", name: "read_file" }] },
        { role: "assistant", content: "**Second answer** with a list:\n\n- one\n- two", modelId: "qwen3-coder" }
    ],
    "session-bbb-222": [
        // The model was switched in the middle of the CoT: the tool round ran on qwen3-coder, the answer on
        // deepseek-chat, so a restored answer must list both.
        { role: "user", content: "What does the error CS1061 mean and how to fix it?" },
        { role: "assistant", content: null, modelId: "qwen3-coder", toolCalls: [{ id: "call_2", name: "search_files" }] },
        { role: "assistant", content: "CS1061 means...", modelId: "deepseek-chat" }
    ],
    "session-ccc-333": [
        { role: "user", content: "Generate unit tests for the OrderService class" },
        { role: "assistant", content: "Here are the tests..." }
    ]
};

function __startMock() {
    if (typeof window.lmInit === 'function') {
        console.log('[mock] calling window.lmInit');
        window.__instructionsOverride = {
            GetInstructionsAsync: async () => '{}',
            UpdateInstructionsAsync: async (json) => JSON.stringify({ success: true }),
            UpdateInstructionsSelectedTabAsync: async (id) => true,
        };
        window.__providersOverride = {
            GetProvidersAsync: async () => JSON.stringify({
                success: true,
                data: {
                    providers: [],
                    providerTypes: [
                        { key: 'openai', displayName: 'OpenAI' },
                        { key: 'ollama', displayName: 'Ollama' }
                    ]
                }
            }),
            UpdateProvidersAsync: async (json) => true,
        };
        window.__toolsOverride = {
            GetToolsAsync: async () => JSON.stringify({
                success: true,
                data: {
                    tools: [
                        { id: 'tool-1', name: 'read_file', description: 'Read file contents', enabled: true },
                        { id: 'tool-2', name: 'write_file', description: 'Write file contents', enabled: false },
                        { id: 'tool-3', name: 'search_files', description: 'Search for files', enabled: true }
                    ]
                }
            }),
            UpdateToolsAsync: async (json) => true,
        };
        window.__subAgentsOverride = {
            GetSubAgentsAsync: async () => JSON.stringify({
                success: true,
                data: {
                    agents: [
                        { id: 'researcher', displayName: 'Researcher', description: 'Research agent', providerType: 'deepseek', customBaseUrl: 'https://api.deepseek.com', model: 'deepseek-chat', temperature: 0.3, timeoutSeconds: 90, maxRounds: 5, maxTokens: 2048, enabled: true, allowedTools: ['get_solution_overview', 'find_files'] },
                        { id: 'coder', displayName: 'Coder', description: 'Coder agent', providerType: 'lmstudio', customBaseUrl: 'http://localhost:1234', model: 'qwen2.5-coder-7b-instruct', enabled: false, allowedTools: [] }
                    ]
                }
            }),
            UpdateSubAgentsAsync: async (json) => {
                console.log('[mock] UpdateSubAgentsAsync called:', json);
                return JSON.stringify({ success: true });
            },
        };
        window.__settingsOverride = {
            GetSettingsAsync: async () => JSON.stringify({ AutoLoadOnStartup: true }),
            UpdateSettingsAsync: async (json) => true,
            TestConnectionAsync: async (json) => JSON.stringify({ success: true }),
            SetAiToolsAsync: async (json) => {
                console.log('[mock] SetAiToolsAsync called:', json);
                return true;
            },
            SetSubAgentsAsync: async (json) => {
                console.log('[mock] SetSubAgentsAsync called:', json);
                return true;
            },
        };
        window.__mcpOverride = {
            GetMcpConfigAsync: async () => JSON.stringify({
                success: true,
                data: { EnableMcp: false, McpServersJson: '{}' }
            }),
            UpdateMcpConfigAsync: async (json) => true,
            TestMcpConnectionAsync: async (json) => JSON.stringify({
                success: true,
                data: { servers: [], hasErrors: false, hasSuccesses: false }
            }),
        };
        window.__modelsOverride = {
            ListModelsAsync: async () => JSON.stringify({
                models: [
                    {
                        id: "test-model-1",
                        name: "Test Model",
                        maxTokens: 16384,
                        supportsMaxTokens: true,
                        isLoaded: false,
                        supportsToolUse: null
                    }
                ],
                hasActiveModel: true,
                activeModel: {
                    id: "test-model-instance",
                    name: "Test Model",
                    maxTokens: 16384,
                    supportsMaxTokens: true,
                    isLoaded: true,
                    supportsToolUse: null
                },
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
            GetChatSessionsAsync: async (solutionKey, withSolutions) => {
                window.__mockChatHistoryCalls.sessions++;

                if (window.__mockChatHistoryDelayMs > 0) {
                    window.__mockChatHistoryPending++;
                    await new Promise(resolve => setTimeout(resolve, window.__mockChatHistoryDelayMs));
                    window.__mockChatHistoryPending--;
                }

                const withSelection = withSolutions !== false;

                return JSON.stringify({
                    sessions: __mockSessionsOf(solutionKey),
                    currentSolution: withSelection ? __MOCK_CURRENT_SOLUTION : null,
                    solutions: withSelection ? __MOCK_SOLUTIONS : []
                });
            },
            GetChatSessionByIdAsync: async (sessionId) => {
                window.__mockChatHistoryCalls.session++;

                const msgs = __MOCK_SESSION_MESSAGES[sessionId] || [];
                return JSON.stringify({ hasSession: msgs.length > 0, messages: msgs });
            },
        };
        window.__bridgeOverride = __mockBridge;
        window.__hostOverride = {
            CopyToClipboardAsync: async (text) => true,
            GetProjectInstructionsInfoAsync: async () => 'null',
            FocusAsync: async () => {},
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
        console.log('[mock] lmInit not ready, retrying...');
        setTimeout(__startMock, 10);
    }
}

if (document.readyState === 'complete') {
    __startMock();
} else {
    window.addEventListener('load', __startMock);
}
