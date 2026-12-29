import { AppStatus } from '@app/store/app.status.js';
import { appSelectors } from '@app/store/app.selectors.js';
import appStore from '@app/store/app.store.js';
import modelStore from '@app/store/model.store.js';
import sessionStore from '@app/store/session.store.js';
import instructionsStore from '@app/store/instructions.store.js';
import appDataService from '@app/services/app.data.service.js';
import { startupManager } from '@app/services/startup.manager.js';
import { createCallback } from '@app/lib/callback.js';
import { ReplaceLastMode, UIText } from '@app/constants/app.globals.js';
import toast from '@app/lib/toast.js';
import bridgeClient from '@app/api/bridge.client.js';

/**
 * AppManager — manage user-initiated chat actions (send, stop, clear, load session, summarize) against the bridge and drives store status transitions.
 */
class AppManager {

    constructor() {
        this.onUserMessagePending = createCallback();
        this.onHistoryLoaded = createCallback();
        this.onRemoveLastExchange = createCallback();
        this._lastPrompt = { text: '', images: [] };
    }

    async onAppInit() {
        appStore.setState({ status: AppStatus.CONNECTING, accumulatedText: "", accumulatedThoughtText: "", error: null });

        try {
            const settings = await this.getSettings();

            if (settings.EnableChatLogging === true && settings.AutoLoadLastHistory === true) {
                const session = await appDataService.getLastChatSessionAsync();
                if (session && session.hasSession) {
                    await this.onHistoryLoaded.emit(session.messages);
                }
            }

            if (settings.AutoLoadOnStartup === false) {
                appStore.setState({
                    status: AppStatus.OFFLINE,
                    error: null,
                    tokenSpeed: 0
                });
                return;
            }

            await startupManager.initialize();

        } catch (e) {
            console.error("onAppInit load failed:", e);
        } finally {
            await appDataService.getInstructionsAsync();
            await appDataService.applyActiveModelInstruction();
            await appDataService.getSnapshotAsync();
        }
    }

    onFatalError(message) {
        appStore.setState({
            status: AppStatus.OFFLINE,
            error: message,
            tokenSpeed: 0
        });
    }

    async reloadActiveModel() {
        appStore.setState({ status: AppStatus.CONNECTING, accumulatedText: "", accumulatedThoughtText: "", error: null });
        await startupManager.initialize();
        await appDataService.applyActiveModelInstruction();
    }

    /**
     * Sends a prompt. With replaceLastPrompt (the prompt the chat shows for its last exchange) the prompt replaces
     * that exchange instead of following it: this is Send while the last prompt is being edited.
     */
    async performSendMessage(text, hasContent, images = [], replaceLastPrompt = null) {
        const cleanText = (text || '').trim();
        const hasImages = images && images.length > 0;
        if ((!cleanText && !hasImages) || !appSelectors.canSend(appStore.getState().status)) return false;

        const replacesExchange = typeof replaceLastPrompt === 'string';

        if (replacesExchange) {
            this.onRemoveLastExchange.emit(false);
            this._resetAnswerMetrics();
        }

        await this.onUserMessagePending.emit(cleanText, hasImages ? images.slice() : null);

        const request = this._buildPromptRequest(cleanText, hasContent, hasImages ? images : null);
        if (replacesExchange) {
            request.replaceLast = ReplaceLastMode.Exchange;
            request.replaceLastPrompt = replaceLastPrompt;
        }

        this._startPromptRound(request);
        return true;
    }

    /**
     * Asks the last prompt again with the currently selected model, instructions tab and temperature.
     * expectedPrompt is the prompt the chat shows, so the backend can refuse when its history ends differently.
     */
    performRegenerate(expectedPrompt) {
        if (!appSelectors.canSend(appStore.getState().status)) return false;

        this.onRemoveLastExchange.emit(true);
        this._resetAnswerMetrics();

        const request = this._buildPromptRequest('', false, null);
        request.replaceLast = ReplaceLastMode.Answer;
        request.replaceLastPrompt = typeof expectedPrompt === 'string' ? expectedPrompt : '';

        this._startPromptRound(request);
        return true;
    }

    /**
     * Reads the history the backend holds now. Used after a refused replacement: the chat already removed messages
     * the backend kept, so it is drawn again from the history instead of being patched by hand.
     */
    async loadCurrentHistory() {
        try {
            const session = await appDataService.getCurrentChatHistoryAsync();
            return session && session.hasSession && Array.isArray(session.messages) ? session.messages : [];
        } catch (error) {
            console.error("Failed to reload the chat history:", error);
            return null;
        }
    }

    /**
     * Prompt text and images of the round that is running or ran last, so the input gets them back when the host refuses the request.
     */
    getLastPrompt() {
        return { text: this._lastPrompt.text, images: this._lastPrompt.images.slice() };
    }

    /**
     * Resumes generation after a failed round without adding a new user message.
     */
    async performContinue() {
        if (!appSelectors.canSend(appStore.getState().status)) return false;

        try {
            this._startPromptRound(this._buildPromptRequest('', false, null));
            return true;
        } catch (error) {
            console.error("Continue failed:", error);
            return false;
        }
    }

    /**
     * Builds the bridge request payload shared by a new prompt and a continuation.
     */
    _buildPromptRequest(cleanText, includeContent, images) {
        const request = {
            prompt: cleanText,
            includeContent: includeContent,
            modelId: modelStore.getState().modelId || ""
        };

        if (images && images.length > 0) request.images = images;

        const instructionsState = instructionsStore.getState();
        const selectedTabId = instructionsState.selectedTabId;
        const instructions = instructionsState.instructions || [];

        if (Array.isArray(instructions) && selectedTabId) {
            const selectedTab = instructions.find(tab => tab.id == selectedTabId);
            if (selectedTab && selectedTab.enabled) {
                if (selectedTab.prompt !== undefined && selectedTab.prompt !== null) {
                    request.additionalPrompt = selectedTab.prompt;
                }
                if (selectedTab.temperature !== undefined && selectedTab.temperature !== null) {
                    request.temperature = selectedTab.temperature;
                }
            }
        }

        return request;
    }

    /**
     * Switches the app to a fresh generation round and hands the request to the bridge.
     */
    _startPromptRound(request) {
        this._lastPrompt = {
            text: typeof request.prompt === 'string' ? request.prompt : '',
            images: Array.isArray(request.images) ? request.images.slice() : []
        };

        appStore.setState({
            status: AppStatus.PROCESSING,
            accumulatedText: "",
            accumulatedThoughtText: "",
            error: null,
            replacePending: request.replaceLast ? { mode: request.replaceLast, prompt: request.prompt || '', replacedPrompt: request.replaceLastPrompt || '' } : null,
            stoppedByUser: false,
            roundNumber: 0
        });

        bridgeClient.executePromptAsync(request).catch(e => {
            console.error("Async Bridge Error:", e);
            this.onFatalError("Critical bridge communication failure.");
        });
    }

    /**
     * Marks the start of a tool round.
     */
    onToolRoundStart(roundNumber) {
        appStore.setState({
            status: AppStatus.PROCESSING,
            roundNumber: roundNumber || 0,
            accumulatedText: "",
            accumulatedThoughtText: ""
        });
    }

    async performStop(text) {
        if (!appSelectors.canStop(appStore.getState().status)) return;

        appStore.setState({ status: AppStatus.STOPPING });

        try {
            await bridgeClient.stopExecutionAsync();
        } catch (e) {
            console.error("Stop signal failed", e);
            this.onFatalError("Failed to send stop signal.");
        }
    }

    async performCopyCode(text) {
        try {
            return await bridgeClient.copyToClipboardAsync(text);
        } catch (e) {
            console.error("Copy failed", e);
            return false;
        }
    }

    async performSummarizeAndClear() {
        if (appSelectors.isBusy(appStore.getState().status)) return;

        const modelId = modelStore.getState().modelId;
        if (!modelId) {
            return await this.performClearChat('none');
        }

        appStore.setState({ status: AppStatus.COMPACTING, error: null });

        let result = null;
        try {
            result = await bridgeClient.summarizeAndCompactAsync(modelId);
        } catch (error) {
            console.error("Summarize failed:", error);
        }

        if (!result || !result.success) {
            const stoppedByUser = appStore.getState().status === AppStatus.STOPPING;

            appStore.setState({
                status: AppStatus.IDLE,
                roundTokens: 0, lastAnswerTokens: 0, tokenSpeed: 0,
                accumulatedText: "", accumulatedThoughtText: "",
                error: null
            });

            if (!stoppedByUser) {
                toast.show(UIText.TEXT_SUMMARIZE_FAILED, 'error', 3000);
            }
            return;
        }

        // The host already wrote the summary as a new session, so its current history is drawn as it is, without carrying the last exchange over again.
        try {
            await this._drawCurrentHistory(() => appDataService.getCurrentChatHistoryAsync(), result);
        } catch (error) {
            console.error("Drawing the summarized history failed:", error);
            appStore.setState({
                status: AppStatus.ERROR,
                error: UIText.TEXT_SUMMARY_NOT_SHOWN,
                stoppedByUser: false
            });
            toast.show(UIText.TEXT_SUMMARY_NOT_SHOWN, 'error', 3000);
        }
    }

    /**
     * Drops the numbers of the answer that is being replaced, so they cannot outlive it on the new one.
     */
    _resetAnswerMetrics() {
        appStore.setState({
            roundTokens: 0,
            lastAnswerTokens: 0,
            tokenSpeed: 0,
            cachedTokens: 0
        });
    }

    /**
     * Drops every conversation metric after the conversation was replaced (clear-chat with any carry-over action, or loading another session).
     */
    _resetContextMetrics() {
        sessionStore.setState({
            contextTokens: 0,
            sessionPromptTokens: 0,
            sessionCompletionTokens: 0,
            sessionCachedTokens: 0,
            toolResultTokens: 0
        });
    }

    /**
     * Draws the history that loadHistory returns, or an empty chat without it: CLEARING drops the old chat on screen and lasts until the history is loaded, so a new prompt cannot get above it; summaryStats travel with the history when it starts with a summary.
     */
    async _drawCurrentHistory(loadHistory = null, summaryStats = null) {
        if (appStore.getState().status !== AppStatus.CLEARING) {
            appStore.setState({
                status: AppStatus.CLEARING,
                error: null
            });
        }

        this._resetContextMetrics();

        const session = loadHistory ? await loadHistory() : null;

        appStore.setState({
            status: AppStatus.IDLE,
            roundTokens: 0, lastAnswerTokens: 0, tokenSpeed: 0,
            accumulatedText: "", accumulatedThoughtText: "",
            error: null
        });

        if (session && session.hasSession) {
            await this.onHistoryLoaded.emit(session.messages, summaryStats);
        }
    }

    /** Clears the chat and draws what loadHistory returns, by default the part the action carried over; resolves to false when the host kept the history. */
    async performClearChat(action = 'none', loadHistory = null) {
        if (appSelectors.isBusy(appStore.getState().status)) return false;

        appStore.setState({
            status: AppStatus.CLEARING,
            error: null
        });

        try {
            const cleared = await bridgeClient.resetHistoryWithActionAsync(action);
            if (!cleared) throw new Error('The host did not reset the history');

            const loadCarriedOver = action !== 'none' ? () => appDataService.getCurrentChatHistoryAsync() : null;
            await this._drawCurrentHistory(loadHistory || loadCarriedOver);

            return true;
        } catch (error) {
            console.error("Clear chat failed:", error);
            appStore.setState({
                status: AppStatus.ERROR,
                error: "Failed to clear chat history",
                stoppedByUser: false,
                accumulatedText: "", accumulatedThoughtText: "",
                roundTokens: 0, lastAnswerTokens: 0, tokenSpeed: 0
            });
            return false;
        }
    }

    /** A solution was opened or closed: the running answer stops only when the opened solution replaces the chat or write tools are enabled; otherwise it continues. Closing keeps the chat on screen; opening keeps it when it belongs to the opened solution, and replaces it otherwise. */
    async onSolutionChanged(opened) {
        if (appSelectors.canStop(appStore.getState().status) && !(await this._stopsAnswerAsync(opened))) return;

        if (appSelectors.isBusy(appStore.getState().status)) {
            await this.performStop();
            await this._waitUntilIdle();
        }

        if (appSelectors.isBusy(appStore.getState().status)) {
            console.warn("onSolutionChanged: the chat is still busy; it is kept as it is.");
            return;
        }

        if (!opened) return;

        if (await this._keepsChatInOpenSolutionAsync()) return;

        await this.replaceChatWithOpenSolutionAsync();
    }

    /** Whether the running answer must stop: the opened solution replaces the chat, or write tools are enabled, so an answer started in one solution could change files of another. Settings that cannot be read stop it too, as write tools may be on. */
    async _stopsAnswerAsync(opened) {
        if (opened && !(await this._keepsChatInOpenSolutionAsync())) return true;

        try {
            const settings = await this.getSettings();
            return settings.EnableAiWriteTools === true;
        } catch (e) {
            console.error("onSolutionChanged: the settings could not be read; the answer stops.", e);
            return true;
        }
    }

    /**
     * Replaces the chat with the last conversation of the open solution: the host clears the history without asking,
     * and with "Auto-load last history" the conversation of that solution is restored. The input stays closed until
     * then: the host switches to the restored session, so a prompt sent meanwhile would be split between two sessions.
     */
    async replaceChatWithOpenSolutionAsync() {
        const { status, error } = appStore.getState();
        const replaced = await this.performClearChat('none', () => this._loadLastSessionAsync());

        // Clearing ends in IDLE or ERROR, which would show a server that is not connected as online.
        if (status === AppStatus.OFFLINE) appStore.setState({ status, error });

        return replaced;
    }

    /** Last session of the open solution, or null when auto-load is off or the session cannot be loaded. */
    async _loadLastSessionAsync() {
        try {
            const settings = await this.getSettings();
            if (settings.EnableChatLogging !== true || settings.AutoLoadLastHistory !== true) return null;

            return await appDataService.getLastChatSessionAsync();
        } catch (e) {
            console.error("Restoring the last session of the solution failed:", e);
            return null;
        }
    }

    /** Asks the host whether the chat on screen stays in the opened solution; a host that cannot answer keeps the chat. */
    async _keepsChatInOpenSolutionAsync() {
        try {
            return (await bridgeClient.keepsChatInOpenSolutionAsync()) === true;
        } catch (e) {
            console.error("onSolutionChanged: the host did not say whether the chat stays; the chat is kept.", e);
            return true;
        }
    }

    /**
     * Waits until the page is free: a stopped answer gets 15 seconds, while connecting and loading a history take as
     * long as they need, so a solution opened meanwhile is not missed.
     */
    async _waitUntilIdle() {
        let deadline = Date.now() + 15000;

        while (appSelectors.isBusy(appStore.getState().status)) {
            const loading = [AppStatus.INITIALIZING, AppStatus.CONNECTING, AppStatus.CLEARING].includes(appStore.getState().status);

            if (loading) deadline = Date.now() + 15000;
            else if (Date.now() >= deadline) return;

            await new Promise(resolve => setTimeout(resolve, 50));
        }
    }

    /**
     * Loads an old chat session from the history log and renders it. Mirrors performClearChat; when nothing is loaded
     * the host keeps its history, so the chat that CLEARING took off the screen is drawn again before the input opens.
     */
    async performLoadSession(sessionId) {
        if (appSelectors.isBusy(appStore.getState().status)) {
            return { success: false, error: new Error('Cannot load session while busy') };
        }

        appStore.setState({
            status: AppStatus.CLEARING,
            error: null
        });

        let failure = null;

        try {
            const session = await appDataService.getChatSessionByIdAsync(sessionId);

            if (session && session.hasSession && Array.isArray(session.messages) && session.messages.length > 0) {
                this._resetContextMetrics();

                appStore.setState({
                    status: AppStatus.IDLE,
                    roundTokens: 0, lastAnswerTokens: 0, tokenSpeed: 0,
                    accumulatedText: "", accumulatedThoughtText: "",
                    error: null
                });

                await this.onHistoryLoaded.emit(session.messages);
                return { success: true };
            }
        } catch (error) {
            console.error("Load session failed:", error);
            failure = error;
        }

        if (appStore.getState().status !== AppStatus.CLEARING) {
            appStore.setState({ status: AppStatus.CLEARING, error: null });
        }

        const current = await this.loadCurrentHistory();
        const shown = current !== null;

        appStore.setState({
            status: failure || !shown ? AppStatus.ERROR : AppStatus.IDLE,
            error: failure ? "Failed to load chat session" : shown ? null : "The current chat could not be shown again",
            stoppedByUser: false,
            accumulatedText: "", accumulatedThoughtText: "",
            roundTokens: 0, lastAnswerTokens: 0, tokenSpeed: 0
        });

        if (shown && current.length > 0) {
            try {
                await this.onHistoryLoaded.emit(current);
            } catch (error) {
                console.error("Drawing the current history again failed:", error);
            }
        }

        return { success: false, error: failure || new Error('Session has no messages') };
    }

    async getInstructions() {
        return await appDataService.getInstructionsAsync();
    }

    async getSettings() {
        return await appDataService.getSettingsAsync();
    }
}

const appManager = new AppManager();
export default appManager;
