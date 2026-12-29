import { statusComponent } from '@app/components/status.component.js';
import { menuComponent } from '@app/components/menu.component.js';
import { inputComponent } from '@app/components/input.component.js';
import { themeComponent } from '@app/components/theme.component.js';
import { toolbarComponent } from '@app/components/toolbar.component.js';
import { chatComponent } from '@app/components/chat.component.js';
import { changesPanelComponent } from '@app/components/changes.panel.component.js';
import { todoPanelComponent } from '@app/components/todo.panel.component.js';

import chatController from '@app/chat/chat.controller.js';
import appManager from '@app/services/app.manager.js';

import { bridgeMessageHandler } from '@app/api/bridge.message.handler.js';
import { appSelectors } from '@app/store/app.selectors.js';
import appStore from '@app/store/app.store.js';
import modelStore from '@app/store/model.store.js';
import sessionStore from '@app/store/session.store.js';
import instructionsStore from '@app/store/instructions.store.js';
import settingsStore from '@app/store/settings.store.js';
import providersStore from '@app/store/providers.store.js';
import changesStore from '@app/store/changes.store.js';
import todoStore from '@app/store/todo.store.js';
import bridgeMessageDispatcher from '@app/api/bridge.message.dispatcher.js';
import appDataService from '@app/services/app.data.service.js';
import { createModelSelectorDialog } from '@app/lib/model-selector.factory.js';
import { ConfirmDialog } from '@app/dialogs/confirm.dialog.js';
import { SettingsDialog } from '@app/dialogs/settings.dialog.js';
import { InstructionsDialog } from '@app/dialogs/instructions.dialog.js';
import { McpSettingsDialog } from '@app/dialogs/mcp.settings.dialog.js';
import { ScriptsSettingsDialog } from '@app/dialogs/scripts.settings.dialog.js';
import { ProvidersDialog } from '@app/dialogs/providers.dialog.js';
import { ModelsConfigDialog } from '@app/dialogs/models.config.dialog.js';
import { ToolsDialog } from '@app/dialogs/tools.dialog.js';
import { SubAgentsDialog } from '@app/dialogs/subagents.dialog.js';
import { AutocompletionsDialog } from '@app/dialogs/autocompletions.dialog.js';
import { ChatHistoryDialog } from '@app/dialogs/chat.history.dialog.js';
import { UsageStatsDialog } from '@app/dialogs/usage.stats.dialog.js';

import { providerResolver } from '@app/lib/provider.resolver.js';
import toast from '@app/lib/toast.js';
import { ChangesPanelModes, ReplaceLastMode, resolveChangesPanelMode } from '@app/constants/app.globals.js';

/**
 * AppController - central initializer and event router.
 * Waits for required DOM elements, initializes UI components (Status, Input, Chat, Menu),
 * wires AppStore subscriptions and component event handlers, and starts the BridgeMessageDispatcher.
 * AppController only bootstraps and routes events, it does not handle streaming itself.
 */
class AppController {
    constructor() {
        this._initialized = false;
        this._appStoreListener = null;
        this._modelStoreListener = null;
        this._sessionStoreListener = null;
        this._instructionsStoreListener = null;
        this._settingsStoreListener = null;
        this._changesStoreListener = null;
        this._todoStoreListener = null;
        this._providerResolverUnsubscribe = null;
        this._globalClickHandler = null;
    }

    setup() {
        if (this._initialized) return;
        this.reset();

        statusComponent.setup();
        toolbarComponent.setup();
        inputComponent.setup();
        chatController.setup();
        menuComponent.setup();
        chatComponent.setup();
        changesPanelComponent.setup();
        todoPanelComponent.setup();

        this._attachEvents();

        bridgeMessageDispatcher.start(bridgeMessageHandler);
        this._initialized = true;

        this._refreshProjectInstructions();
        this._refreshSkills();
    }

    reset() {
        if (!this._initialized) return;

        this._detachEvents();

        bridgeMessageDispatcher.stop();

        statusComponent.reset();
        toolbarComponent.reset();
        inputComponent.reset();
        chatController.reset();
        menuComponent.reset();
        chatComponent.reset();
        changesPanelComponent.reset();
        todoPanelComponent.reset();

        this._initialized = false;
    }

    /** Redraws the project instructions line of the status bar tip. */
    async _refreshProjectInstructions() {
        try {
            const info = await appDataService.getProjectInstructionsInfoAsync();
            statusComponent.setProjectInstructions(info);
        } catch (e) {
            console.warn('Project instructions are unavailable:', e);
            statusComponent.setProjectInstructions(null);
        }
    }

    /** Gives the skills to the status bar tip and to the "/" list; the backend rescans the folders. */
    async _refreshSkills() {
        let info = null;

        try {
            info = await appDataService.getSkillsInfoAsync();
        } catch (e) {
            console.warn('Skills are unavailable:', e);
        }

        statusComponent.setSkillsInfo(info);
        inputComponent.setSkills(info && Array.isArray(info.skills) ? info.skills : []);
    }

    /**
     * Opens the Usage & Stats dialog. The menu item and the context bar share this entry point.
     */
    async _openUsageStatsDialog() {
        const usageDialog = new UsageStatsDialog();
        usageDialog.onLoadStats.on(async (period) => {
            return await appDataService.getUsageStatsAsync(period);
        });
        menuComponent.hideMenu();
        await usageDialog.show();
    }

    _attachEvents() {
        this._appStoreListener = (state, prev) => {
            statusComponent.updateAppState(state, prev);
            inputComponent.updateAppState(state, prev);
            chatController.updateAppState(state, prev);
            toolbarComponent.updateAppState(state, prev);
            changesPanelComponent.updateAppState(state, prev);
            todoPanelComponent.updateAppState(state, prev);
        };
        appStore.subscribe(this._appStoreListener);

        this._modelStoreListener = (state, prev) => {
            toolbarComponent.updateModelState(state, prev);
        };
        modelStore.subscribe(this._modelStoreListener);

        this._sessionStoreListener = (state, prev) => {
            toolbarComponent.updateSessionState(state, prev);
        };
        sessionStore.subscribe(this._sessionStoreListener);

        this._instructionsStoreListener = (state, prev) => {
            inputComponent.updateInstructionsState(state, prev);
            statusComponent.updateInstructionsState(state, prev);
        };
        instructionsStore.subscribe(this._instructionsStoreListener);

        this._settingsStoreListener = (state, prev) => {
            themeComponent.updateSettingsState(state, prev);
            chatComponent.updateSettingsState(state, prev);
            statusComponent.updateSettingsState(state, prev);
            chatController.updateSettingsState(state, prev);
            inputComponent.updateSettingsState(state, prev);
            changesPanelComponent.updateSettingsState(state, prev);
            this._refreshChangesUi();

            if (prev && state.ProjectInstructions !== prev.ProjectInstructions) {
                this._refreshProjectInstructions();
            }

            if (prev && state.Skills !== prev.Skills) {
                this._refreshSkills();
            }
        };
        settingsStore.subscribe(this._settingsStoreListener);

        this._changesStoreListener = (state, prev) => {
            changesPanelComponent.updateChangesState(state, prev);
            this._refreshChangesUi();
        };
        changesStore.subscribe(this._changesStoreListener);

        this._todoStoreListener = (state, prev) => {
            todoPanelComponent.updateTodoState(state, prev);
        };
        todoStore.subscribe(this._todoStoreListener);

        this._providerResolverUnsubscribe = providerResolver.subscribe((name) => {
            statusComponent.updateProviderName(name);
        });

        themeComponent.setup();

        toolbarComponent.onUsageClick.on(async () => {
            await this._openUsageStatsDialog();
        });

        inputComponent.onClick.on(async (text, hasActiveContent, images) => {
            const isGenerating = appSelectors.isBusy(appStore.getState().status);
            if (isGenerating) {
                await appManager.performStop(text);
                return false;
            }

            return await appManager.performSendMessage(text, hasActiveContent, images, this._editedPromptTarget());
        });

        inputComponent.onEnter.on(async (text, hasActiveContent, images) => {
            return await appManager.performSendMessage(text, hasActiveContent, images, this._editedPromptTarget());
        });

        appManager.onUserMessagePending.on((text, images) => {
            chatController.renderPendingUserMessage(text, images, inputComponent.resolveSkillName(text));
            this._refreshSkills();
        });

        appManager.onRemoveLastExchange.on((keepUserMessage) => {
            chatController.removeLastExchange(keepUserMessage);
        });

        appManager.onHistoryLoaded.on((messages, summaryStats) => {
            inputComponent.exitEditMode();
            chatController.renderHistory(messages, summaryStats);
            this._refreshProjectInstructions();
            this._refreshSkills();
        });

        bridgeMessageHandler.onToolRoundStart.on((roundNumber) => {
            appManager.onToolRoundStart(roundNumber);
        });

        bridgeMessageHandler.onFinalRound.on(() => {
            chatController.markAsFinalRound();
        });

        bridgeMessageHandler.onToolApproval.on((approval) => {
            chatController.showToolApproval(approval);
        });

        bridgeMessageHandler.onToolCode.on((toolCall) => {
            chatController.showToolCode(toolCall);
        });

        bridgeMessageHandler.onHistorySummarized.on((stats) => {
            chatController.showSummaryStats(stats);
        });

        bridgeMessageHandler.onReplaceRefused.on(async (refused, errorMessage) => {
            await this._resyncAfterRefusedReplace(refused, errorMessage);
        });

        bridgeMessageHandler.onChatOfAnotherSolution.on(async (errorMessage) => {
            await this._resyncAfterChatOfAnotherSolution(errorMessage);
        });

        bridgeMessageHandler.onProjectInstructionsChanged.on(() => {
            this._refreshProjectInstructions();
            this._refreshSkills();
        });

        bridgeMessageHandler.onSolutionChanged.on(async (opened) => {
            await appManager.onSolutionChanged(opened);
            this._refreshSkills();
        });

        inputComponent.onTabChanged.on(async (tabId) => {
            return await appDataService.updateInstructionsSelectedTabAsync(tabId);
        });

        inputComponent.onAiToolsChanged.on(async (mode) => {
            return await appDataService.setAiToolsModeAsync(mode);
        });

        inputComponent.onSubAgentsToggled.on(async () => {
            const enabled = !settingsStore.getState().EnableSubAgents;
            return await appDataService.setSubAgentsEnabledAsync(enabled);
        });

        chatController.onCopyCode.on(async (text) => {
            return await appManager.performCopyCode(text);
        });

        chatController.onOpenFile.on(async (path) => {
            try {
                const result = await appDataService.openFileLinkAsync(path);
                if (result?.status === 'opened') return true;
                console.warn(`File link "${path}" was not opened: ${result?.status ?? 'unknown'}`, result?.candidates ?? '');
                return false;
            } catch (err) {
                console.error(`Failed to open file link "${path}":`, err);
                return false;
            }
        });

        chatController.onContinue.on(async () => {
            return await appManager.performContinue();
        });

        chatController.onRegenerate.on(async (expectedPrompt) => {
            inputComponent.exitEditMode();
            return await appManager.performRegenerate(expectedPrompt);
        });

        chatController.onEditLastPrompt.on(async (text) => {
            if (!appSelectors.canSend(appStore.getState().status)) return false;
            return inputComponent.startEditLastPrompt(text);
        });

        chatController.onToggleChanges.on(() => {
            changesPanelComponent.toggle();
            this._refreshChangesUi();
        });

        chatController.onToolApprovalDecision.on(async (callId, decision) => {
            return await appDataService.resolveToolApprovalAsync(callId, decision);
        });

        inputComponent.onEditModeChanged.on((active) => {
            chatController.setLastExchangeDimmed(active);
        });

        inputComponent.onSkillsRequested.on(() => this._refreshSkills());

        menuComponent.onClick.on(async (action) => {
            switch (action) {
                case 'changes':
                    menuComponent.hideMenu();
                    changesPanelComponent.toggle();
                    this._refreshChangesUi();
                    return true;
                case 'open-settings':
                    const settingsDialog = new SettingsDialog();
                    settingsDialog.onLoad.on(async () => {
                        const settings = await appDataService.getSettingsAsync();

                        let providers;
                        const storeState = providersStore.getState();
                        if (storeState.loaded) {
                            providers = {
                                defaultProviders: storeState.defaultProviders,
                                providers: storeState.providers
                            };
                        } else {
                            providers = await appDataService.getProvidersAsync();
                        }

                        return {
                            ...settings,
                            defaultProviders: providers.defaultProviders,
                            providers: providers.providers
                        };
                    });
                    settingsDialog.onTestConnection.on(async (settings) => {
                        return await appDataService.testConnectionAsync(settings);
                    });
                    settingsDialog.onTestCertificate.on(async (payload) => {
                        return await appDataService.testCertificateAsync(payload);
                    });
                    settingsDialog.onSave.on(async (settings) => {
                        return await appDataService.updateSettingsAsync(settings);
                    });
                    settingsDialog.onGetKeyProtection.on(async () => {
                        return await appDataService.getApiKeyProtectionStatusAsync();
                    });
                    settingsDialog.onSetKeyProtection.on(async (payload) => {
                        return await appDataService.setApiKeyProtectionAsync(payload && payload.protect);
                    });
                    settingsDialog.onGetEarlierHistory.on(async () => {
                        return await appDataService.getEarlierHistoryStateAsync();
                    });
                    settingsDialog.onImportEarlierHistory.on(async () => {
                        return await appDataService.importEarlierHistoryAsync();
                    });
                    menuComponent.hideMenu();
                    await settingsDialog.show();
                    return true;
                case 'open-instructions':
                    const instructionsDialog = new InstructionsDialog();
                    instructionsDialog.onLoad.on(async () => {
                        return await appDataService.getInstructionsAsync();
                    });
                    instructionsDialog.onSave.on(async (json) => {
                        return await appDataService.updateInstructionsAsync(json);
                    });
                    menuComponent.hideMenu();
                    await instructionsDialog.show();
                    return true;
                case 'mcp-settings':
                    const mcpDialog = new McpSettingsDialog();
                    mcpDialog.onLoad.on(async () => {
                        return await appDataService.getMcpConfigAsync();
                    });
                    mcpDialog.onTestConnection.on(async (payload) => {
                        return await appDataService.testMcpConnectionAsync(payload);
                    });
                    mcpDialog.onSave.on(async (config) => {
                        return await appDataService.updateMcpConfigAsync(config);
                    });
                    menuComponent.hideMenu();
                    await mcpDialog.show();
                    return true;
                case 'scripts-settings':
                    const scriptsDialog = new ScriptsSettingsDialog();
                    scriptsDialog.onLoad.on(async () => {
                        const providersPromise = appDataService.getProvidersForAutocompletionsAsync().catch(() => []);
                        const config = await appDataService.getScriptsConfigAsync();
                        const providers = await providersPromise;
                        return { ...(config || {}), Providers: providers };
                    });
                    scriptsDialog.onSave.on(async (state) => await appDataService.updateScriptsConfigAsync(state));
                    scriptsDialog.onBrowseFolder.on(async (currentPath) => await appDataService.browseScriptsFolderAsync(currentPath));
                    scriptsDialog.onCheck.on(async () => await appDataService.checkScriptsSandboxAsync());
                    scriptsDialog.onListScripts.on(async (folder) => await appDataService.listScriptsAsync(folder));
                    scriptsDialog.onListModels.on(async (payload) => await appDataService.listScriptsModelsAsync(payload));
                    scriptsDialog.onReset.on(async () => await appDataService.resetScriptsSandboxAsync());
                    menuComponent.hideMenu();
                    await scriptsDialog.show();
                    return true;
                case 'open-providers':
                    const providersDialog = new ProvidersDialog();
                    providersDialog.onLoad.on(async () => {
                        const providers = await appDataService.getProvidersAsync();
                        const settings = settingsStore.getState();
                        return {
                            ...providers,
                            Provider: settings.Provider,
                            ProviderId: settings.ProviderId
                        };
                    });
                    providersDialog.onTestConnection.on(async (provider) => {
                        return await appDataService.testConnectionAsync(provider);
                    });
                    providersDialog.onSave.on(async (config) => {
                        return await appDataService.updateProvidersAsync(config);
                    });
                    menuComponent.hideMenu();
                    await providersDialog.show();
                    return true;
                case 'open-chat-history':
                    const chatHistoryDialog = new ChatHistoryDialog();
                    chatHistoryDialog.onLoadSessions.on(async (solutionKey, withSolutions) => {
                        return await appDataService.getChatSessionsAsync(solutionKey, withSolutions);
                    });
                    chatHistoryDialog.onLoadSession.on(async (sessionId) => {
                        return await appManager.performLoadSession(sessionId);
                    });
                    menuComponent.hideMenu();
                    await chatHistoryDialog.show();
                    return true;
                case 'open-usage-stats':
                    await this._openUsageStatsDialog();
                    return true;
                case 'open-tools':
                    const toolsDialog = new ToolsDialog();
                    toolsDialog.onLoad.on(async () => {
                        return await appDataService.getToolsAsync();
                    });
                    toolsDialog.onSave.on(async (config) => {
                        return await appDataService.updateToolsAsync(config);
                    });
                    menuComponent.hideMenu();
                    await toolsDialog.show();
                    return true;
                case 'open-subagents':
                    const subAgentsDialog = new SubAgentsDialog();
                    subAgentsDialog.onLoad.on(async () => {
                        const providersPromise = appDataService.getProvidersForModelsAsync().catch(() => []);
                        const config = await appDataService.getSubAgentsConfigAsync();
                        await providersPromise;
                        return config;
                    });
                    subAgentsDialog.onSave.on(async (config) => {
                        if (config && config.__replace) {
                            return await appDataService.replaceSubAgentsConfigAsync(config);
                        }
                        return await appDataService.updateSubAgentsConfigAsync(config);
                    });
                    menuComponent.hideMenu();
                    await subAgentsDialog.show();
                    return true;
                case 'open-fim':
                    const autocompletionsDialog = new AutocompletionsDialog();
                    autocompletionsDialog.onLoad.on(async () => {
                        const config = await appDataService.getAutocompletionsConfigAsync();
                        const providers = await appDataService.getProvidersForAutocompletionsAsync();
                        return { success: true, data: config, providers: providers };
                    });
                    autocompletionsDialog.onSave.on(async (config) => {
                        return await appDataService.updateAutocompletionsConfigAsync(config);
                    });
                    autocompletionsDialog.onTest.on(async (payload) => {
                        return await appDataService.testAutocompletionsCompletionAsync(
                            payload.providerType, payload.baseUrl, payload.apiKey, payload.modelId
                        );
                    });
                    autocompletionsDialog.onListModels.on(async (providerType, baseUrl, apiKey) => {
                        return await appDataService.listAutocompletionsModelsAsync(providerType, baseUrl, apiKey);
                    });
                    menuComponent.hideMenu();
                    await autocompletionsDialog.show();
                    return true;
                case 'open-models':
                    const modelsConfigDialog = new ModelsConfigDialog();
                    modelsConfigDialog.onLoad.on(async () => {
                        return await appDataService.getModelsConfigAsync();
                    });
                    modelsConfigDialog.onLoadProviders.on(async () => {
                        return await appDataService.getProvidersForModelsAsync();
                    });
                    modelsConfigDialog.onSave.on(async (config) => {
                        return await appDataService.updateModelsConfigAsync(config);
                    });
                    menuComponent.hideMenu();
                    await modelsConfigDialog.show();
                    return true;
                default:
                    return false;
            }
        });

        toolbarComponent.onModelNameClick.on(async () => {
            const dialog = createModelSelectorDialog([], null, true);
            await dialog.show();
        });

        statusComponent.onClearChat.on(async () => {
            const confirmDialog = new ConfirmDialog();
            const hasModel = !!modelStore.getState().modelId;
            const result = await confirmDialog.confirm(hasModel);
            if (!result.confirmed) return false;
            if (result.action === 'summarize') {
                await appManager.performSummarizeAndClear();
            } else {
                await appManager.performClearChat(result.action);
            }

            await this._refreshProjectInstructions();
            return true;
        });

        statusComponent.onRetry.on(async () => {
            await appManager.reloadActiveModel();
        });

        changesPanelComponent.onDiscardAll.on(async () => {
            return await appDataService.discardAllAsync();
        });

        changesPanelComponent.onAcceptAll.on(async () => {
            return await appDataService.acceptAllAsync();
        });

        changesPanelComponent.onReviewFile.on(async (filePath) => {
            return await appDataService.reviewFileAsync(filePath);
        });

        changesPanelComponent.onReviewAll.on(async (filePaths) => {
            return await appDataService.reviewAllFilesAsync(filePaths);
        });

        changesPanelComponent.onOpenAll.on(async (filePaths) => {
            return await appDataService.openAllFilesAsync(filePaths);
        });

        changesPanelComponent.onOpenFile.on(async (filePath) => {
            return await appDataService.openFileAsync(filePath);
        });

        changesPanelComponent.onDiscardSingleFile.on(async (filePath) => {
            return await appDataService.discardFileAsync(filePath);
        });

        changesPanelComponent.onAcceptSingleFile.on(async (filePath) => {
            return await appDataService.acceptFileAsync(filePath);
        });

        this._globalClickHandler = () => {
            menuComponent.hideMenu();
            inputComponent.hideDropdown();
        };
        window.addEventListener('click', this._globalClickHandler);
    }

    get initialized() {
        return this._initialized;
    }

    /**
     * Prompt of the exchange that Send must replace: the last prompt on screen while it is being edited, null otherwise.
     */
    _editedPromptTarget() {
        return inputComponent.isEditModeActive() ? chatController.getLastPromptText() : null;
    }

    /**
     * A regenerate/edit request was refused before its session started, so the backend kept the exchange the chat
     * already removed. The chat is drawn again from the history; an edited prompt goes back to the input and goes on
     * replacing its exchange when the history still ends with it.
     */
    async _resyncAfterRefusedReplace(refused, errorMessage) {
        const messages = await appManager.loadCurrentHistory();

        if (messages) {
            chatController.resetChatUI();
            chatController.renderHistory(messages);
        }

        if (errorMessage) toast.show(`${errorMessage}`, 'error');

        if (refused?.mode === ReplaceLastMode.Exchange && refused.prompt) {
            const exchangeIsBack = !!messages && !!refused.replacedPrompt && chatController.getLastPromptText() === refused.replacedPrompt;

            if (!exchangeIsBack || !inputComponent.startEditLastPrompt(refused.prompt)) {
                inputComponent.appendText(refused.prompt);
            }
        }
    }

    /**
     * The chat on screen was not started in the open solution: it is replaced with the conversation of that solution,
     * the refusal is shown and the prompt goes back to the input with its images.
     */
    async _resyncAfterChatOfAnotherSolution(errorMessage) {
        const prompt = appManager.getLastPrompt();

        await appManager.replaceChatWithOpenSolutionAsync();

        if (errorMessage) toast.show(`${errorMessage}`, 'error');

        inputComponent.appendImages(prompt.images);
        if (prompt.text) inputComponent.appendText(prompt.text);
    }

    /**
     * Updates the Changes menu item and the button under the last answer: the setting decides from where the panel can be
     * opened, the number of changed files what they show. The panel itself never changes while an answer is produced.
     */
    _refreshChangesUi() {
        const count = (changesStore.getState().changedFiles || []).length;
        const mode = resolveChangesPanelMode(settingsStore.getState().ChangesPanelMode);

        menuComponent.updateChangesItem(mode !== ChangesPanelModes.Panel, count, count > 0);

        if (!appSelectors.isBusy(appStore.getState().status)) {
            chatController.refreshChangesAction();
        }
    }

    _detachEvents() {
        if (this._appStoreListener) {
            appStore.unsubscribe(this._appStoreListener);
            this._appStoreListener = null;
        }

        if (this._modelStoreListener) {
            modelStore.unsubscribe(this._modelStoreListener);
            this._modelStoreListener = null;
        }

        if (this._sessionStoreListener) {
            sessionStore.unsubscribe(this._sessionStoreListener);
            this._sessionStoreListener = null;
        }

        if (this._instructionsStoreListener) {
            instructionsStore.unsubscribe(this._instructionsStoreListener);
            this._instructionsStoreListener = null;
        }

        if (this._settingsStoreListener) {
            settingsStore.unsubscribe(this._settingsStoreListener);
            this._settingsStoreListener = null;
        }

        if (this._changesStoreListener) {
            changesStore.unsubscribe(this._changesStoreListener);
            this._changesStoreListener = null;
        }

        if (this._todoStoreListener) {
            todoStore.unsubscribe(this._todoStoreListener);
            this._todoStoreListener = null;
        }

        if (this._providerResolverUnsubscribe) {
            this._providerResolverUnsubscribe();
            this._providerResolverUnsubscribe = null;
        }

        if (this._globalClickHandler) {
            window.removeEventListener('click', this._globalClickHandler);
            this._globalClickHandler = null;
        }

        inputComponent.onClick.off();
        inputComponent.onEnter.off();
        inputComponent.onTabChanged.off();
        chatController.onCopyCode.off();
        chatController.onOpenFile.off();
        chatController.onContinue.off();
        chatController.onRegenerate.off();
        chatController.onEditLastPrompt.off();
        chatController.onToolApprovalDecision.off();
        bridgeMessageHandler.onToolApproval.off();
        bridgeMessageHandler.onToolCode.off();
        bridgeMessageHandler.onHistorySummarized.off();
        bridgeMessageHandler.onReplaceRefused.off();
        bridgeMessageHandler.onChatOfAnotherSolution.off();
        inputComponent.onEditModeChanged.off();
        inputComponent.onSkillsRequested.off();
        menuComponent.onClick.off();
        toolbarComponent.onModelNameClick.off();
        statusComponent.onRetry.off();
        statusComponent.onClearChat.off();
        changesPanelComponent.onDiscardAll.off();
        changesPanelComponent.onAcceptAll.off();
        changesPanelComponent.onReviewFile.off();
        changesPanelComponent.onReviewAll.off();
        changesPanelComponent.onOpenAll.off();
        changesPanelComponent.onOpenFile.off();
        changesPanelComponent.onDiscardSingleFile.off();
        changesPanelComponent.onAcceptSingleFile.off();
    }
}

const appController = new AppController();
export default appController;