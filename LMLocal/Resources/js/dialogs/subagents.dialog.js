import { Icons, UIText } from '@app/constants/app.globals.js';
import { createCallback } from '@app/lib/callback.js';
import toast from '@app/lib/toast.js';
import modelStore from '@app/store/model.store.js';
import settingsStore from '@app/store/settings.store.js';
import providersStore from '@app/store/providers.store.js';
import { providerResolver } from '@app/lib/provider.resolver.js';

const DEFAULT_SUBAGENTS_URL = 'https://app.local/json/subagents.json';

export class SubAgentsDialog {
    constructor() {
        this.onLoad = createCallback();
        this.onSave = createCallback();
        this._agents = [];
        this._pipelines = [];
        this.el = null;

        this._filterText = '';
        this._dialogResolve = null;
        this._loadError = null;
        this._useActiveModelApplied = null;
        this._loadedDefaults = false;
        this._defaultRoot = null;
        this._rootDefaults = {};
    }

    _getDialog() {
        return document.getElementById('subagents-dialog');
    }

    _getElements() {
        const dialog = this._getDialog();
        if (!dialog) return {};

        return {
            dialog,
            body: dialog.querySelector('.modal-body'),
            confirmBtn: dialog.querySelector('#subagents-modal-save'),
            cancelBtn: dialog.querySelector('#subagents-modal-close'),
            listContainer: dialog.querySelector('#subagents-list-container'),
            pipelinesContainer: dialog.querySelector('#subagents-pipelines-container'),
            filterInput: dialog.querySelector('#subagents-filter-input'),
            enableAllBtn: dialog.querySelector('#subagents-enable-all-btn'),
            disableAllBtn: dialog.querySelector('#subagents-disable-all-btn'),
            useActiveModelBtn: dialog.querySelector('#subagents-use-active-model-btn')
        };
    }

    _onFilterInput = (e) => {
        this._filterText = e.target.value;
        this._renderList();
    };

    _onEnableAllClick = (e) => {
        e.preventDefault();
        this._agents.forEach(agent => agent.enabled = true);
        this._pipelines.forEach(pipeline => pipeline.enabled = true);
        this._renderList();
    };

    _onDisableAllClick = (e) => {
        e.preventDefault();
        this._agents.forEach(agent => agent.enabled = false);
        this._pipelines.forEach(pipeline => pipeline.enabled = false);
        this._renderList();
    };

    _resolveActiveModelDefaults() {
        const modelState = modelStore.getState();
        const activeModelId = modelState.modelId;
        if (!activeModelId) return null;

        const settingsState = settingsStore.getState();
        const providerState = providersStore.getState();
        const all = [...(providerState.defaultProviders || []), ...(providerState.providers || [])];

        let profile = null;
        if (settingsState.ProviderId != null) {
            profile = providerResolver.find(all, {
                type: settingsState.Provider,
                id: settingsState.ProviderId,
                baseUrl: settingsState.LmStudioBaseUrl,
                apiKey: settingsState.ApiKey
            });
        }

        const defaults = { model: activeModelId };

        const providerType = (profile && profile.providerType) || settingsState.Provider || 'lmstudio';
        const customBaseUrl = (profile && profile.customBaseUrl) || settingsState.LmStudioBaseUrl || null;
        const customApiKey = (profile && profile.customApiKey) || settingsState.ApiKey || null;

        if (providerType) defaults.providerType = providerType;

        defaults.customBaseUrl = customBaseUrl || '';
        defaults.customApiKey = customApiKey || '';

        return defaults;
    }

    // Root defaults for a full replace: empty values are dropped so the new file has no empty fields.
    _nonEmptyRootDefaults() {
        const result = {};
        Object.entries(this._useActiveModelApplied || {}).forEach(([key, value]) => {
            if (value) result[key] = value;
        });
        return result;
    }

    // Loads the whole built-in default config: a full replace must keep the root fields (temperature, sharedTools,
    // pipelines, ...), not just the agents.
    async _loadDefaultSubAgents() {
        const response = await fetch(DEFAULT_SUBAGENTS_URL);
        if (!response.ok) {
            throw new Error(`Failed to load the default SubAgents config (HTTP ${response.status}).`);
        }
        const data = await response.json();
        return (data && typeof data === 'object') ? data : null;
    }

    _applyActiveModel(defaults) {
        this._agents.forEach(agent => {
            delete agent.providerOverride;

            if (agent.ownProvider === true) {
                if (defaults.providerType) agent.providerType = defaults.providerType;
                if (defaults.customBaseUrl !== undefined) {
                    if (defaults.customBaseUrl) agent.customBaseUrl = defaults.customBaseUrl;
                    else delete agent.customBaseUrl;
                }
                if (defaults.customApiKey !== undefined) {
                    if (defaults.customApiKey) agent.customApiKey = defaults.customApiKey;
                    else delete agent.customApiKey;
                }
                if (defaults.model) agent.model = defaults.model;
                delete agent.resetProvider;
                return;
            }

            if (agent.providerType && defaults.providerType) agent.providerType = defaults.providerType;
            if (agent.customBaseUrl && defaults.customBaseUrl !== undefined) agent.customBaseUrl = defaults.customBaseUrl || undefined;
            if (agent.customApiKey && defaults.customApiKey !== undefined) agent.customApiKey = defaults.customApiKey || undefined;
            if (agent.model && defaults.model) agent.model = defaults.model;
        });
    }

    _onUseActiveModelClick = async (e) => {
        e.preventDefault();

        const defaults = this._resolveActiveModelDefaults();
        if (!defaults) {
            toast.show('No active model selected', 'error', 4000, this.el?.useActiveModelBtn);
            return;
        }

        if (String(defaults.customApiKey || '').startsWith('dpapi:v1:')) {
            toast.show(UIText.API_KEY_UNREADABLE, 'error', 6000, this.el?.useActiveModelBtn);
            return;
        }

        try {
            if (this._agents.length === 0) {
                const defaultConfig = await this._loadDefaultSubAgents();
                const defaultAgents = (defaultConfig && Array.isArray(defaultConfig.agents)) ? defaultConfig.agents : [];
                if (defaultAgents.length === 0) {
                    throw new Error('The default SubAgents config is empty.');
                }
                this._agents = defaultAgents;
                this._defaultRoot = defaultConfig;
                this._pipelines = this._pipelinesFromDefinition(defaultConfig.pipelines);
                this._loadedDefaults = true;
            }

            this._applyActiveModel(defaults);
            this._useActiveModelApplied = defaults;
            this._renderList();
            toast.show('Active model applied. Press Save to persist.', 'success', 3000, this.el?.useActiveModelBtn);
        } catch (err) {
            console.error('Failed to apply active model to SubAgents', err);
            toast.show(err?.message || 'Failed to apply the active model', 'error', 4000, this.el?.useActiveModelBtn);
        }
    };

    _sharedProviderDefaults() {
        return this._useActiveModelApplied || this._rootDefaults || {};
    }

    _agentProviderDetails(agent) {
        const root = this._sharedProviderDefaults();
        const own = agent.ownProvider === true;
        return {
            model: agent.model || (own ? '' : (root.model || '')),
            providerType: agent.providerType || (own ? '' : (root.providerType || '')),
            customBaseUrl: agent.customBaseUrl || (own ? '' : (root.customBaseUrl || ''))
        };
    }

    _onAgentUseActiveModel(agent) {
        const defaults = this._resolveActiveModelDefaults();
        if (!defaults) {
            toast.show('No active model selected', 'error', 4000, this.el?.useActiveModelBtn);
            return;
        }

        if (String(defaults.customApiKey || '').startsWith('dpapi:v1:')) {
            toast.show(UIText.API_KEY_UNREADABLE, 'error', 6000, this.el?.useActiveModelBtn);
            return;
        }

        if (!defaults.customBaseUrl) {
            toast.show('Active model has no base URL', 'error', 4000, this.el?.useActiveModelBtn);
            return;
        }

        agent.providerOverride = {
            providerType: defaults.providerType,
            model: defaults.model,
            customBaseUrl: defaults.customBaseUrl,
            customApiKey: defaults.customApiKey || ''
        };
        delete agent.resetProvider;

        agent.providerType = defaults.providerType;
        agent.model = defaults.model;
        agent.customBaseUrl = defaults.customBaseUrl;
        if (defaults.customApiKey) agent.customApiKey = defaults.customApiKey;
        else delete agent.customApiKey;
        agent.ownProvider = true;

        this._renderList();
    }

    _onAgentResetProvider(agent) {
        agent.resetProvider = true;
        delete agent.providerOverride;
        delete agent.providerType;
        delete agent.customBaseUrl;
        delete agent.customApiKey;
        delete agent.model;
        agent.ownProvider = false;

        this._renderList();
    }

    _onAgentToggle = (index, checked) => {
        const agent = this._agents[index];
        if (agent) {
            agent.enabled = checked;
            this._renderList();
        }
    };

    _onPipelineToggle = (index, checked) => {
        const pipeline = this._pipelines[index];
        if (pipeline) {
            pipeline.enabled = checked;
            this._renderList();
        }
    };

    _agentForReplacePayload(agent) {
        const payload = { ...agent, enabled: !!agent.enabled };
        delete payload.ownProvider;
        delete payload.providerOverride;
        delete payload.resetProvider;
        return payload;
    }

    _agentForUpdatePayload(agent) {
        const item = { id: agent.id, enabled: !!agent.enabled };

        if (agent.providerOverride) {
            item.providerType = agent.providerOverride.providerType;
            item.model = agent.providerOverride.model;
            item.customBaseUrl = agent.providerOverride.customBaseUrl || '';
            item.customApiKey = agent.providerOverride.customApiKey || '';
        } else if (agent.resetProvider) {
            item.resetProvider = true;
        }

        return item;
    }

    _onDialogConfirm = async () => {
        try {
            let result;
            if (this._loadedDefaults) {
                const root = { ...(this._defaultRoot || {}) };
                delete root.agents;
                delete root.pipelines;
                Object.assign(root, this._nonEmptyRootDefaults());

                const config = {
                    ...root,
                    __replace: true,
                    agents: this._agents.map(agent => this._agentForReplacePayload(agent))
                };

                const pipelines = this._pipelinesForPayload();
                if (pipelines.length > 0) config.pipelines = pipelines;

                result = await this.onSave.emitResult(config);
            } else {
                const config = {
                    ...(this._useActiveModelApplied || {}),
                    agents: this._agents.map(agent => this._agentForUpdatePayload(agent))
                };

                if (this._pipelines.length > 0) {
                    config.pipelines = this._pipelines.map(pipeline => ({
                        id: pipeline.id,
                        enabled: !!pipeline.enabled
                    }));
                }

                result = await this.onSave.emitResult(config);
            }

            if (!(result && result.success)) {
                console.error('Failed to save subagents state', result?.error);
                this._showSaveError(result?.error?.message || 'Failed to save subagents');
                return;
            }
            this._closeDialog(true);
        } catch (err) {
            console.error('Failed to save subagents state', err);
            this._showSaveError(err?.message || 'Failed to save subagents');
        }
    };

    _showSaveError(message) {
        toast.show(message, 'error', 4000, this.el?.confirmBtn);
    }

    _onDialogClose = () => {
        this._closeDialog(false);
    };

    _attachEvents() {
        const { dialog, confirmBtn, cancelBtn, filterInput, enableAllBtn, disableAllBtn, useActiveModelBtn } = this.el;

        if (filterInput) filterInput.addEventListener('input', this._onFilterInput);
        if (enableAllBtn) enableAllBtn.addEventListener('click', this._onEnableAllClick);
        if (disableAllBtn) disableAllBtn.addEventListener('click', this._onDisableAllClick);
        if (useActiveModelBtn) useActiveModelBtn.addEventListener('click', this._onUseActiveModelClick);

        if (confirmBtn) confirmBtn.onclick = this._onDialogConfirm;
        if (cancelBtn) cancelBtn.onclick = this._onDialogClose;
        if (dialog) dialog.onclose = this._onDialogClose;
    }

    _detachEvents() {
        if (!this.el) return;
        const { dialog, confirmBtn, cancelBtn, filterInput, enableAllBtn, disableAllBtn, useActiveModelBtn } = this.el;

        if (filterInput) filterInput.removeEventListener('input', this._onFilterInput);
        if (enableAllBtn) enableAllBtn.removeEventListener('click', this._onEnableAllClick);
        if (disableAllBtn) disableAllBtn.removeEventListener('click', this._onDisableAllClick);
        if (useActiveModelBtn) useActiveModelBtn.removeEventListener('click', this._onUseActiveModelClick);

        if (confirmBtn) confirmBtn.onclick = null;
        if (cancelBtn) cancelBtn.onclick = null;
        if (dialog) dialog.onclose = null;
    }

    _closeDialog(resultValue) {
        const dialog = this.el?.dialog;
        if (!dialog) return;

        dialog.onclose = null;
        if (dialog.open) {
            dialog.close();
        }

        this._cleanup();

        if (this._dialogResolve) {
            this._dialogResolve(resultValue);
            this._dialogResolve = null;
        }
    }

    _cleanup() {
        this.onLoad.off();
        this.onSave.off();
        this._detachEvents();

        this._agents = [];
        this._pipelines = [];
        this.el = null;
        this._filterText = '';
        this._loadError = null;
        this._useActiveModelApplied = null;
        this._loadedDefaults = false;
        this._defaultRoot = null;
        this._rootDefaults = {};
    }

    _renderList() {
        this._renderAgents();
        this._renderPipelines();
    }

    _renderAgents() {
        const { listContainer } = this.el || {};
        if (!listContainer) return;

        listContainer.innerHTML = '';

        if (this._loadError) {
            const emptyMsg = document.createElement('div');
            emptyMsg.className = 'loading-placeholder';
            emptyMsg.innerHTML = '<span>Failed to load Sub Agents.</span><span>' +
                this._escapeHtml(this._loadError) + '</span>';
            listContainer.appendChild(emptyMsg);
            return;
        }

        let workingAgents = [...this._agents];

        if (this._filterText.trim() !== '') {
            const search = this._filterText.trim().toLowerCase();
            workingAgents = workingAgents.filter(agent => {
                const id = (agent.id || '').toLowerCase();
                const displayName = (agent.displayName || '').toLowerCase();
                const desc = (agent.description || '').toLowerCase();
                const model = (agent.model || '').toLowerCase();
                return id.includes(search) || displayName.includes(search) || desc.includes(search) || model.includes(search);
            });
        }

        if (this._agents.length === 0) {
            const emptyMsg = document.createElement('div');
            emptyMsg.className = 'loading-placeholder';
            const title = document.createElement('span');
            title.textContent = 'No SubAgents configured.';
            const hint = document.createElement('span');
            hint.textContent = 'Click "Use Active Model" to load the default SubAgents and apply the active model.';
            emptyMsg.appendChild(title);
            emptyMsg.appendChild(hint);
            listContainer.appendChild(emptyMsg);
            return;
        }

        if (workingAgents.length === 0) {
            const emptyMsg = document.createElement('div');
            emptyMsg.className = 'loading-placeholder';
            emptyMsg.innerHTML = '<span>No agents match your filter.</span>';
            listContainer.appendChild(emptyMsg);
            return;
        }

        workingAgents.forEach((agent) => {
            listContainer.appendChild(this._createAgentCard(agent));
        });
    }

    _createAgentCard(agent) {
        const card = document.createElement('div');
        card.className = `tool-item-card${agent.enabled ? '' : ' tool-disabled'}`;
        card.setAttribute('data-agent-id', agent.id || '');

        const infoBlock = document.createElement('div');
        infoBlock.className = 'tool-info-block';

        const nameRow = document.createElement('div');
        nameRow.className = 'tool-name-row';

        const title = document.createElement('span');
        title.className = 'tool-title';
        title.textContent = (agent.displayName || agent.id || '').replace(/_/g, ' ') || 'unnamed-agent';
        nameRow.appendChild(title);

        if (agent.exposed === false) {
            const badge = document.createElement('span');
            badge.className = 'subagent-badge';
            badge.textContent = 'pipeline only';
            badge.title = 'Hidden from the main model: this agent can only be called from a pipeline.';
            nameRow.appendChild(badge);
        }

        const actions = document.createElement('div');
        actions.className = 'subagent-agent-actions';

        const applyBtn = document.createElement('button');
        applyBtn.type = 'button';
        applyBtn.className = 'subagent-agent-btn subagent-agent-apply';
        applyBtn.title = 'Use active model for this agent';
        applyBtn.setAttribute('aria-label', 'Use active model for this agent');
        applyBtn.innerHTML = Icons.PLUG;
        applyBtn.onclick = (e) => {
            e.preventDefault();
            this._onAgentUseActiveModel(agent);
        };
        actions.appendChild(applyBtn);

        if (agent.ownProvider === true) {
            const resetBtn = document.createElement('button');
            resetBtn.type = 'button';
            resetBtn.className = 'subagent-agent-btn subagent-agent-reset';
            resetBtn.title = 'Use shared provider';
            resetBtn.setAttribute('aria-label', 'Use shared provider');
            resetBtn.innerHTML = Icons.UNPLUG;
            resetBtn.onclick = (e) => {
                e.preventDefault();
                this._onAgentResetProvider(agent);
            };
            actions.appendChild(resetBtn);
        }

        nameRow.appendChild(actions);

        const description = document.createElement('div');
        description.className = 'tool-description';
        description.textContent = agent.description || 'No description available.';

        infoBlock.appendChild(nameRow);
        infoBlock.appendChild(description);

        // Details: model · provider · base url
        const detailsInfo = this._agentProviderDetails(agent);
        const detailsParts = [detailsInfo.model, detailsInfo.providerType, detailsInfo.customBaseUrl].filter(Boolean);
        if (detailsParts.length > 0) {
            if (agent.ownProvider === true) detailsParts.push('own provider');
            const details = document.createElement('div');
            details.className = 'subagents-details';
            details.textContent = detailsParts.join(' · ');
            infoBlock.appendChild(details);
        }

        // Generation parameters
        const params = [];
        if (typeof agent.temperature === 'number') params.push(`temp ${agent.temperature}`);
        if (typeof agent.timeoutSeconds === 'number') params.push(`timeout ${agent.timeoutSeconds}s`);
        if (typeof agent.maxRounds === 'number') params.push(`rounds ${agent.maxRounds}`);
        if (typeof agent.maxTokens === 'number') params.push(`max tokens ${agent.maxTokens}`);
        if (typeof agent.reasoningEffort === 'string' && agent.reasoningEffort.trim() !== '') params.push(`reasoning ${agent.reasoningEffort.trim()}`);
        if (params.length > 0) {
            const paramsLine = document.createElement('div');
            paramsLine.className = 'subagents-params';
            paramsLine.textContent = params.join(' · ');
            infoBlock.appendChild(paramsLine);
        }

        // Allowed tools chips
        const tools = agent.allowedTools || [];
        const chipsRow = document.createElement('div');
        chipsRow.className = 'subagents-chips';
        if (tools.length === 0) {
            const chip = document.createElement('span');
            chip.className = 'chip chip-muted';
            chip.textContent = 'no tools';
            chipsRow.appendChild(chip);
        } else {
            tools.forEach(tool => {
                const chip = document.createElement('span');
                chip.className = 'chip';
                chip.textContent = tool;
                chipsRow.appendChild(chip);
            });
        }
        infoBlock.appendChild(chipsRow);

        const switchLabel = document.createElement('label');
        switchLabel.className = 'switch-control';

        const input = document.createElement('input');
        input.type = 'checkbox';
        input.checked = !!agent.enabled;
        input.onchange = (e) => this._onAgentToggle(this._agents.indexOf(agent), e.target.checked);

        const slider = document.createElement('span');
        slider.className = 'switch-slider';

        switchLabel.appendChild(input);
        switchLabel.appendChild(slider);

        card.appendChild(infoBlock);
        card.appendChild(switchLabel);
        return card;
    }

    // Pipelines of a config object (the built-in default), in the shape the section renders.
    _pipelinesFromDefinition(definitions) {
        if (!Array.isArray(definitions)) return [];

        return definitions
            .filter(pipeline => pipeline && pipeline.id)
            .map(pipeline => ({
                id: pipeline.id,
                displayName: pipeline.displayName || pipeline.id,
                description: pipeline.description || '',
                steps: this._pipelineStepChain(pipeline),
                enabled: pipeline.enabled !== false,
                unavailableReason: null
            }));
    }

    // Step labels in run order; the branches of a parallel step are listed one after another.
    _pipelineStepChain(pipeline) {
        const steps = (pipeline && Array.isArray(pipeline.steps)) ? pipeline.steps : [];
        const labels = [];

        steps.forEach(step => {
            if (!step) return;

            if (Array.isArray(step.parallel) && step.parallel.length > 0) {
                step.parallel.forEach(branch => {
                    if (branch) labels.push(branch.id || branch.agent || 'branch');
                });
                return;
            }

            labels.push(step.id || step.agent || 'step');
        });

        return labels;
    }

    // Pipelines for the full-replace payload: the default definition as it is, with the dialog toggle on top.
    _pipelinesForPayload() {
        const definitions = (this._defaultRoot && Array.isArray(this._defaultRoot.pipelines))
            ? this._defaultRoot.pipelines
            : [];

        return definitions
            .filter(pipeline => pipeline && pipeline.id)
            .map(pipeline => {
                const state = this._pipelines.find(item => item && String(item.id).toLowerCase() === String(pipeline.id).toLowerCase());
                return { ...pipeline, enabled: state ? !!state.enabled : pipeline.enabled !== false };
            });
    }

    _renderPipelines() {
        const { pipelinesContainer } = this.el || {};
        if (!pipelinesContainer) return;

        pipelinesContainer.innerHTML = '';
        if (this._loadError || this._pipelines.length === 0) return;

        const search = this._filterText.trim().toLowerCase();
        const visible = search === ''
            ? [...this._pipelines]
            : this._pipelines.filter(pipeline => {
                const chain = (pipeline.steps || []).join(' ').toLowerCase();
                return (pipeline.id || '').toLowerCase().includes(search)
                    || (pipeline.displayName || '').toLowerCase().includes(search)
                    || (pipeline.description || '').toLowerCase().includes(search)
                    || chain.includes(search);
            });

        if (visible.length === 0) {
            const emptyMsg = document.createElement('div');
            emptyMsg.className = 'loading-placeholder';
            emptyMsg.innerHTML = '<span>No pipelines match your filter.</span>';
            pipelinesContainer.appendChild(emptyMsg);
            return;
        }

        const title = document.createElement('div');
        title.className = 'subagents-section-title';
        title.textContent = 'Pipelines';
        pipelinesContainer.appendChild(title);

        visible.forEach(pipeline => {
            pipelinesContainer.appendChild(this._createPipelineCard(pipeline));
        });
    }

    _createPipelineCard(pipeline) {
        const card = document.createElement('div');
        card.className = `tool-item-card${pipeline.enabled ? '' : ' tool-disabled'}`;
        card.setAttribute('data-pipeline-id', pipeline.id || '');

        const infoBlock = document.createElement('div');
        infoBlock.className = 'tool-info-block';

        const nameRow = document.createElement('div');
        nameRow.className = 'tool-name-row';

        const title = document.createElement('span');
        title.className = 'tool-title';
        title.textContent = pipeline.displayName || pipeline.id || 'unnamed-pipeline';
        nameRow.appendChild(title);
        infoBlock.appendChild(nameRow);

        const description = document.createElement('div');
        description.className = 'tool-description';
        description.textContent = pipeline.description || 'No description available.';
        infoBlock.appendChild(description);

        const chain = document.createElement('div');
        chain.className = 'subagents-pipeline-steps';
        const steps = Array.isArray(pipeline.steps) ? pipeline.steps : [];
        chain.textContent = steps.length > 0 ? steps.join(' → ') : 'no steps';
        infoBlock.appendChild(chain);

        if (pipeline.unavailableReason) {
            const note = document.createElement('div');
            note.className = 'subagents-note subagents-note-warning';
            note.textContent = `Unavailable: ${pipeline.unavailableReason}`;
            infoBlock.appendChild(note);
        }

        const switchLabel = document.createElement('label');
        switchLabel.className = 'switch-control';

        const input = document.createElement('input');
        input.type = 'checkbox';
        input.checked = !!pipeline.enabled;
        input.onchange = (e) => this._onPipelineToggle(this._pipelines.indexOf(pipeline), e.target.checked);

        const slider = document.createElement('span');
        slider.className = 'switch-slider';

        switchLabel.appendChild(input);
        switchLabel.appendChild(slider);

        card.appendChild(infoBlock);
        card.appendChild(switchLabel);
        return card;
    }

    _escapeHtml(text) {
        const div = document.createElement('div');
        div.textContent = text;
        return div.innerHTML;
    }

    async show() {
        this.el = this._getElements();
        this._detachEvents();

        const { dialog, filterInput } = this.el;
        if (!dialog) throw new Error('Missing required dialog element #subagents-dialog');

        this._loadError = null;
        this._useActiveModelApplied = null;
        this._loadedDefaults = false;
        this._defaultRoot = null;
        this._rootDefaults = {};
        this._pipelines = [];
        try {
            const result = await this.onLoad.emitResult();
            const payload = (result && result.data && typeof result.data === 'object') ? result.data : result;

            if (result && result.success === false && result.error) {
                this._loadError = result.error.message || 'Failed to load subagents';
                this._agents = [];
            } else if (payload && Array.isArray(payload.agents)) {
                this._agents = payload.agents;
                this._pipelines = Array.isArray(payload.pipelines) ? payload.pipelines : [];
                this._rootDefaults = (payload.defaults && typeof payload.defaults === 'object') ? payload.defaults : {};
            } else {
                this._agents = [];
            }
        } catch (e) {
            console.error('Failed to load subagents', e);
            this._loadError = e?.message || 'Failed to load subagents';
            this._agents = [];
        }

        this._filterText = '';
        if (filterInput) filterInput.value = '';

        this._attachEvents();
        this._renderList();

        return new Promise((resolve) => {
            this._dialogResolve = resolve;
            dialog.showModal();
        });
    }
}
