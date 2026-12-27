/**
 * Thin wrapper around host bridge API.
 * Supports __bridgeOverride for tests.
 */
class BridgeClient {

    _getHost() {
        return window.__bridgeOverride ?? window.chrome?.webview?.hostObjects?.bridge;
    }

    getWebview() {
        return window.__bridgeOverride?.__webview ?? window.chrome?.webview;
    }

    async _callHost(method, ...args) {
        const host = this._getHost();
        if (!host || typeof host[method] !== 'function') {
            throw new Error(`Bridge host method ${method} is unavailable`);
        }
        return host[method](...args);
    }

    _getHostController() {
        return window.__hostOverride ?? window.chrome?.webview?.hostObjects?.host;
    }

    async _callHostController(method, ...args) {
        const host = this._getHostController();
        if (!host || typeof host[method] !== 'function') {
            throw new Error(`Host controller method ${method} is unavailable`);
        }
        return host[method](...args);
    }

    _getModelsHost() {
        return window.__modelsOverride ?? window.chrome?.webview?.hostObjects?.models;
    }

    async _callModels(method, ...args) {
        const host = this._getModelsHost();
        if (!host || typeof host[method] !== 'function') {
            throw new Error(`Models method ${method} is unavailable`);
        }
        return host[method](...args);
    }

    _getFileLinksHost() {
        return window.__fileLinksOverride ?? window.chrome?.webview?.hostObjects?.fileLinks;
    }

    async _callFileLinks(method, ...args) {
        const host = this._getFileLinksHost();
        if (!host || typeof host[method] !== 'function') {
            throw new Error(`FileLinks method ${method} is unavailable`);
        }
        return host[method](...args);
    }

    async setActiveModelAsync(modelId, contextLength) {
        return await this._callModels("SetActiveModelAsync", modelId, contextLength);
    }

    async listModelsAsync() {
        return JSON.parse(await this._callModels("ListModelsAsync"));
    }

    async executePromptAsync(request) {
        const requestJson = JSON.stringify(request);
        return await this._callHost("ExecutePromptAsync", requestJson);
    }

    async stopExecutionAsync() {
        return await this._callHost("StopExecutionAsync");
    }

    /**
     * Answers the approval card of a tool call: "once", "session", "always" or "deny".
     */
    async resolveToolApprovalAsync(callId, decision) {
        return await this._callHost("ResolveToolApprovalAsync", callId, decision);
    }

    async resetHistoryWithActionAsync(action) {
        return await this._callHost("ResetHistoryWithActionAsync", action);
    }

    /** True when the chat on screen stays when a solution is opened: it belongs to the open solution, was kept from another solution, or is not on disk. */
    async keepsChatInOpenSolutionAsync() {
        return await this._callHost("KeepsChatInOpenSolutionAsync");
    }

    async summarizeAndCompactAsync(modelId) {
        const res = await this._callHost("SummarizeAndCompactAsync", modelId);
        return JSON.parse(res);
    }


    _getChatSessionHost() {
        return window.__chatSessionOverride ?? window.chrome?.webview?.hostObjects?.chatSession;
    }

    async _callChatSession(method, ...args) {
        const host = this._getChatSessionHost();
        if (!host || typeof host[method] !== 'function') {
            throw new Error(`ChatSession method ${method} is unavailable`);
        }
        return host[method](...args);
    }

    async getLastChatSessionAsync() {
        const res = await this._callChatSession("GetLastChatSessionAsync");
        return JSON.parse(res);
    }

    async getCurrentChatHistoryAsync() {
        const res = await this._callChatSession("GetCurrentChatHistoryAsync");
        return JSON.parse(res);
    }

    /**
     * Cards of the chat sessions of one solution folder; an empty key reads every folder, and withSolutions asks for the solutions the selection offers as well.
     */
    async getChatSessionsAsync(solutionKey, withSolutions) {
        const res = await this._callChatSession("GetChatSessionsAsync", solutionKey ?? "", withSolutions !== false);
        return JSON.parse(res);
    }

    async getChatSessionByIdAsync(sessionId) {
        const res = await this._callChatSession("GetChatSessionByIdAsync", sessionId);
        return JSON.parse(res);
    }

    async getEarlierHistoryStateAsync() {
        const res = await this._callChatSession("GetEarlierHistoryStateAsync");
        return JSON.parse(res);
    }

    async importEarlierHistoryAsync() {
        const res = await this._callChatSession("ImportEarlierHistoryAsync");
        return JSON.parse(res);
    }

    _getUsageHost() {
        return window.__usageOverride ?? window.chrome?.webview?.hostObjects?.usage;
    }

    async _callUsage(method, ...args) {
        const host = this._getUsageHost();
        if (!host || typeof host[method] !== 'function') {
            throw new Error(`Usage method ${method} is unavailable`);
        }
        return host[method](...args);
    }

    /**
     * Token usage statistics of one selection: "current", "today", "yesterday", "3d", "7d" or "30d".
     */
    async getUsageStatsAsync(period) {
        const res = await this._callUsage("GetUsageStatsAsync", period);
        return JSON.parse(res);
    }

    async copyToClipboardAsync(text) {
        return await this._callHostController("CopyToClipboardAsync", text);
    }

    async focusAsync() {
        return await this._callHostController("FocusAsync");
    }

    /**
     * Asks the host to collect the context of the current debugger stop and send it to the chat.
     */
    async explainDebugStopAsync() {
        return await this._callHostController("ExplainDebugStopAsync");
    }

    /** Project instructions of the current chat, or the file the next request would load; null when none. */
    async getProjectInstructionsInfoAsync() {
        const res = await this._callHostController("GetProjectInstructionsInfoAsync");
        return res ? JSON.parse(res) : null;
    }

    /** Skills found in the solution folders, for the "/" list and the status bar tip; the backend rescans the folders. */
    async getSkillsInfoAsync() {
        const res = await this._callHostController("GetSkillsInfoAsync");
        return res ? JSON.parse(res) : null;
    }

    _getSettingsHost() {
        return window.__settingsOverride ?? window.chrome?.webview?.hostObjects?.settings;
    }

    async _callSettings(method, ...args) {
        const host = this._getSettingsHost();
        if (!host || typeof host[method] !== 'function') {
            throw new Error(`Settings method ${method} is unavailable`);
        }
        return host[method](...args);
    }

    async getSettingsAsync() {
        const res = await this._callSettings("GetSettingsAsync");
        return JSON.parse(res);
    }

    async updateSettingsAsync(settings) {
        const payload = JSON.stringify(settings);
        return await this._callSettings("UpdateSettingsAsync", payload);
    }

    async setAiToolsAsync(mode) {
        const payload = JSON.stringify({ mode });
        return await this._callSettings("SetAiToolsAsync", payload);
    }

    async setSubAgentsAsync(enabled) {
        const payload = JSON.stringify({ enabled });
        return await this._callSettings("SetSubAgentsAsync", payload);
    }

    async setApiKeyProtectionAsync(protect) {
        const payload = JSON.stringify({ protect: !!protect });
        const result = await this._callSettings("SetApiKeyProtectionAsync", payload);
        return JSON.parse(result);
    }

    async getApiKeyProtectionStatusAsync() {
        const result = await this._callSettings("GetApiKeyProtectionStatusAsync");
        return JSON.parse(result);
    }

    async testConnection(details) {
        const payload = JSON.stringify(details);
        const result = await this._callSettings("TestConnectionAsync", payload);
        return JSON.parse(result);
    }

    async testCertificate(payload) {
        const payloadJson = JSON.stringify(payload);
        const result = await this._callSettings("TestCertificateAsync", payloadJson);
        return JSON.parse(result);
    }

    _getMcpHost() {
        return window.__mcpOverride ?? window.chrome?.webview?.hostObjects?.mcp;
    }

    async _callMcp(method, ...args) {
        const host = this._getMcpHost();
        if (!host || typeof host[method] !== 'function') {
            throw new Error(`Mcp method ${method} is unavailable`);
        }
        return host[method](...args);
    }

    async getMcpConfigAsync() {
        const res = await this._callMcp("GetMcpConfigAsync");
        return JSON.parse(res);
    }

    async updateMcpConfigAsync(mcpConfig) {
        const payload = JSON.stringify(mcpConfig);
        const result = await this._callMcp("UpdateMcpConfigAsync", payload);
        return JSON.parse(result);
    }

    async testMcpConnectionAsync(payload) {
        const payloadJson = JSON.stringify(payload);
        const result = await this._callMcp("TestMcpConnectionAsync", payloadJson);
        return JSON.parse(result);
    }

    _getScriptsHost() {
        return window.__scriptsOverride ?? window.chrome?.webview?.hostObjects?.scripts;
    }

    async _callScripts(method, ...args) {
        const host = this._getScriptsHost();
        if (!host || typeof host[method] !== 'function') {
            throw new Error(`Scripts method ${method} is unavailable`);
        }
        const result = await host[method](...args);
        return JSON.parse(result);
    }

    async getScriptsConfigAsync() {
        return await this._callScripts("GetScriptsConfigAsync");
    }

    async updateScriptsConfigAsync(state) {
        return await this._callScripts("UpdateScriptsConfigAsync", JSON.stringify(state));
    }

    async checkScriptsSandboxAsync() {
        return await this._callScripts("CheckSandboxAsync");
    }

    async resetScriptsSandboxAsync() {
        return await this._callScripts("ResetSandboxAsync");
    }

    async browseScriptsFolderAsync(currentPath) {
        return await this._callScripts("BrowseScriptFolderAsync", currentPath || "");
    }

    /** Always passes a string, as the other host calls do; an empty folder is Off. */
    async listScriptsAsync(folder) {
        return await this._callScripts("ListScriptsAsync", String(folder ?? ""));
    }

    /** Models of the connection typed in the C# Scripts dialog: the host uses only these values, not the chat connection. */
    async listScriptsModelsAsync(payload) {
        return await this._callScripts("ListModelsAsync", JSON.stringify(payload ?? {}));
    }

    _getProvidersHost() {
        return window.__providersOverride ?? window.chrome?.webview?.hostObjects?.providers;
    }

    async _callProviders(method, ...args) {
        const host = this._getProvidersHost();
        if (!host || typeof host[method] !== 'function') {
            throw new Error(`Providers method ${method} is unavailable`);
        }
        return host[method](...args);
    }

    async getProvidersAsync() {
        const res = await this._callProviders("GetProvidersAsync");
        return JSON.parse(res);
    }

    async updateProvidersAsync(providersConfig) {
        const payload = JSON.stringify(providersConfig);
        return await this._callProviders("UpdateProvidersAsync", payload);
    }

    _getModelsConfigHost() {
        return window.__modelsConfigOverride ?? window.chrome?.webview?.hostObjects?.modelsConfig;
    }

    async _callModelsConfig(method, ...args) {
        const host = this._getModelsConfigHost();
        if (!host || typeof host[method] !== 'function') {
            throw new Error(`ModelsConfig method ${method} is unavailable`);
        }
        return host[method](...args);
    }

    async getModelsConfigAsync() {
        const res = await this._callModelsConfig("GetModelsConfigAsync");
        return JSON.parse(res);
    }

    async updateModelsConfigAsync(modelsConfig) {
        const payload = JSON.stringify(modelsConfig);
        return await this._callModelsConfig("UpdateModelsConfigAsync", payload);
    }

    _getToolsHost() {
        return window.__toolsOverride ?? window.chrome?.webview?.hostObjects?.tools;
    }

    async _callTools(method, ...args) {
        const host = this._getToolsHost();
        if (!host || typeof host[method] !== 'function') {
            throw new Error(`Tools method ${method} is unavailable`);
        }
        return host[method](...args);
    }

    async getToolsAsync() {
        const res = await this._callTools("GetToolsAsync");
        return JSON.parse(res);
    }

    async updateToolsAsync(toolsConfig) {
        const payload = JSON.stringify(toolsConfig);
        return await this._callTools("UpdateToolsAsync", payload);
    }

    _getSubAgentsHost() {
        return window.__subAgentsOverride ?? window.chrome?.webview?.hostObjects?.subAgents;
    }

    async _callSubAgents(method, ...args) {
        const host = this._getSubAgentsHost();
        if (!host || typeof host[method] !== 'function') {
            throw new Error(`SubAgents method ${method} is unavailable`);
        }
        return host[method](...args);
    }

    async getSubAgentsAsync() {
        const res = await this._callSubAgents("GetSubAgentsAsync");
        return JSON.parse(res);
    }

    async updateSubAgentsAsync(subAgentsConfig) {
        const payload = JSON.stringify(subAgentsConfig);
        const res = await this._callSubAgents("UpdateSubAgentsAsync", payload);
        return JSON.parse(res);
    }

    async replaceSubAgentsConfigAsync(subAgentsConfig) {
        const payload = JSON.stringify(subAgentsConfig);
        const res = await this._callSubAgents("ReplaceSubAgentsConfigAsync", payload);
        return JSON.parse(res);
    }

    async getSnapshotAsync() {
        return await this._callHost("GetSnapshotAsync");
    }

    async discardChangesAsync() {
        return await this._callHost("DiscardChangesAsync");
    }

    async acceptChangesAsync() {
        return await this._callHost("AcceptChangesAsync");
    }

    async reviewFileAsync(filePath) {
        return await this._callHost("ReviewFileAsync", filePath);
    }

    async reviewAllFilesAsync(filePaths) {
        return await this._callHost("ReviewAllFilesAsync", JSON.stringify(filePaths));
    }

    async openAllFilesAsync(filePaths) {
        return await this._callHost("OpenAllFilesAsync", JSON.stringify(filePaths));
    }

    async openFileLinkAsync(link) {
        const response = await this._callFileLinks("OpenAsync", JSON.stringify({ link }));
        return response ? JSON.parse(response) : null;
    }

    async discardFileAsync(filePath) {
        return await this._callHost("DiscardFileAsync", filePath);
    }

    async acceptFileAsync(filePath) {
        return await this._callHost("AcceptFileAsync", filePath);
    }

    _getInstructionsHost() {
        return window.__instructionsOverride ?? window.chrome?.webview?.hostObjects?.instructions;
    }

    async _callInstructions(method, ...args) {
        const host = this._getInstructionsHost();
        if (!host || typeof host[method] !== 'function') {
            throw new Error(`Instructions method ${method} is unavailable`);
        }
        return host[method](...args);
    }

    async getInstructionsAsync() {
        const res = await this._callInstructions("GetInstructionsAsync");
        return JSON.parse(res);
    }

    async updateInstructionsAsync(instructions) {
        const payload = JSON.stringify(instructions);
        const res = await this._callInstructions("UpdateInstructionsAsync", payload);

        if (typeof res === 'string') {
            try {
                return JSON.parse(res);
            } catch (e) {
                return { success: false, error: 'Invalid response from host.' };
            }
        }
        if (res === true) {
            return { success: true };
        }
        if (res === false) {
            return { success: false, error: 'Failed to update instructions.' };
        }
        return res;
    }

    async updateInstructionsSelectedTabAsync(selectedTabId) {
        return await this._callInstructions("UpdateInstructionsSelectedTabAsync", selectedTabId);
    }

    _getAutocompletionsHost() {
        return window.__autocompletionsOverride ?? window.chrome?.webview?.hostObjects?.autocompletions;
    }

    async _callAutocompletions(method, ...args) {
        const host = this._getAutocompletionsHost();
        if (!host || typeof host[method] !== 'function') {
            throw new Error(`Autocompletions method ${method} is unavailable`);
        }
        return host[method](...args);
    }

    async getAutocompletionsConfigAsync() {
        const res = await this._callAutocompletions("GetConfigAsync");
        return JSON.parse(res);
    }

    async updateAutocompletionsConfigAsync(configJson) {
        return await this._callAutocompletions("UpdateConfigAsync", configJson);
    }

    async listAutocompletionsModelsAsync(providerType, baseUrl, apiKey) {
        const json = JSON.stringify({ providerType, baseUrl, apiKey });
        const res = await this._callAutocompletions("ListModelsForProviderAsync", json);
        return JSON.parse(res);
    }

    async testAutocompletionsCompletionAsync(providerType, baseUrl, apiKey, modelId) {
        const json = JSON.stringify({ providerType, baseUrl, apiKey, modelId });
        return await this._callAutocompletions("TestCompletionAsync", json);
    }

    _getRecentModelsHost() {
        return window.__recentModelsOverride ?? window.chrome?.webview?.hostObjects?.recentModels;
    }

    async _callRecentModels(method, ...args) {
        const host = this._getRecentModelsHost();
        if (!host || typeof host[method] !== 'function') {
            throw new Error(`RecentModels method ${method} is unavailable`);
        }
        return host[method](...args);
    }

    async getRecentModelsAsync() {
        const res = await this._callRecentModels("GetRecentModelsAsync");
        return JSON.parse(res);
    }

    async recordModelUsageAsync(payload) {
        return await this._callRecentModels("RecordModelUsageAsync", JSON.stringify(payload));
    }

}

const bridgeClient = new BridgeClient();
export default bridgeClient;
