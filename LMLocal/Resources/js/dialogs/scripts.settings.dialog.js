import { createCallback } from '@app/lib/callback.js';

const SANDBOX_TEXT = Object.freeze({
    NotChecked: { badge: 'warning', prefix: '● ' },
    Ready: { badge: 'success', prefix: '✓ ' },
    Failed: { badge: 'error', prefix: '❌ ' }
});

const INCOMPLETE_TEXT = 'the list is incomplete: the folder is larger than the listing limit.';

/**
 * Dialog of scripts.json: whether the AI may run C# scripts, how runs are confirmed, the saved scripts folder with its
 * Show scripts screen, the read-only folders and limits, and the state of the isolation with its Check and Reset buttons.
 */
export class ScriptsSettingsDialog {
    constructor() {
        this.onLoad = createCallback();
        this.onSave = createCallback();
        this.onBrowseFolder = createCallback();
        this.onCheck = createCallback();
        this.onReset = createCallback();
        this.onListScripts = createCallback();
        this.onListModels = createCallback();
        this.el = {};
        this._handlers = [];
        this._listRequest = 0;
        this._loadingScripts = false;
        this._listResult = null;
        this._filterText = '';
        this._profiles = [];
        this._modelsRequest = 0;
    }

    _getElements() {
        const dialog = document.getElementById('scripts-settings-dialog');
        return {
            dialog,
            body: dialog?.querySelector('.modal-body'),
            form: dialog?.querySelector('#scripts-settings-form'),
            settingsView: dialog?.querySelector('#scripts-settings-view'),
            listView: dialog?.querySelector('#scripts-list-view'),
            settingsActions: dialog?.querySelector('#scripts-settings-actions'),
            listActions: dialog?.querySelector('#scripts-list-actions'),
            confirmBtn: dialog?.querySelector('#scripts-dialog-confirm'),
            cancelBtn: dialog?.querySelector('#scripts-dialog-cancel'),
            backBtn: dialog?.querySelector('#scripts-list-back-btn'),
            enableCheckbox: dialog?.querySelector('#scripts-dialog-enable-checkbox'),
            configContainer: dialog?.querySelector('#scripts-dialog-config-container'),
            presetSelect: dialog?.querySelector('#scripts-dialog-folder-preset'),
            customRow: dialog?.querySelector('#scripts-dialog-custom-folder-row'),
            folderInput: dialog?.querySelector('#scripts-dialog-folder'),
            browseBtn: dialog?.querySelector('#scripts-dialog-browse-btn'),
            showScriptsBtn: dialog?.querySelector('#scripts-dialog-scripts-btn'),
            filterInput: dialog?.querySelector('#scripts-dialog-filter'),
            count: dialog?.querySelector('#scripts-dialog-count'),
            refreshBtn: dialog?.querySelector('#scripts-dialog-refresh-btn'),
            scriptsNote: dialog?.querySelector('#scripts-dialog-scripts-note'),
            scriptsList: dialog?.querySelector('#scripts-dialog-scripts-list'),
            sandboxStatus: dialog?.querySelector('#scripts-dialog-sandbox-status'),
            checkBtn: dialog?.querySelector('#scripts-dialog-check-btn'),
            resetBtn: dialog?.querySelector('#scripts-dialog-reset-btn'),
            modelCallsCheckbox: dialog?.querySelector('#scripts-dialog-model-calls-checkbox'),
            modelContainer: dialog?.querySelector('#scripts-dialog-model-container'),
            modelProfileSelect: dialog?.querySelector('#scripts-dialog-model-profile'),
            modelFillBtn: dialog?.querySelector('#scripts-dialog-model-fill-btn'),
            modelProviderType: dialog?.querySelector('#scripts-dialog-model-provider-type'),
            modelBaseUrl: dialog?.querySelector('#scripts-dialog-model-base-url'),
            modelApiKey: dialog?.querySelector('#scripts-dialog-model-api-key'),
            modelHeaders: dialog?.querySelector('#scripts-dialog-model-headers'),
            modelIdInput: dialog?.querySelector('#scripts-dialog-model-id'),
            modelLoadBtn: dialog?.querySelector('#scripts-dialog-model-load-btn'),
            modelSelect: dialog?.querySelector('#scripts-dialog-model-select'),
            error: dialog?.querySelector('#scripts-dialog-error')
        };
    }

    _on(element, event, handler) {
        element.addEventListener(event, handler);
        this._handlers.push(() => element.removeEventListener(event, handler));
    }

    _cleanup() {
        this.onLoad.off();
        this.onSave.off();
        this.onBrowseFolder.off();
        this.onCheck.off();
        this.onReset.off();
        this.onListScripts.off();
        this.onListModels.off();
        this._handlers.forEach(off => off());
        this._handlers = [];
        this.el = {};
        this._listRequest++;
        this._modelsRequest++;
        this._loadingScripts = false;
        this._listResult = null;
        this._filterText = '';
        this._profiles = [];
    }

    _showError(text) {
        const { error } = this.el;
        if (!error) return;
        error.textContent = text || '';
        error.style.display = text ? 'block' : 'none';
    }

    _showSandbox(sandbox) {
        const { sandboxStatus, resetBtn } = this.el;
        if (!sandboxStatus) return;

        const look = SANDBOX_TEXT[sandbox?.State] || SANDBOX_TEXT.NotChecked;
        sandboxStatus.className = `mcp-badge ${look.badge}`;
        sandboxStatus.textContent = look.prefix + (sandbox?.Text || 'Not checked yet.');
        this._sandboxRunning = Boolean(sandbox?.IsRunning);
        if (resetBtn) resetBtn.disabled = this._sandboxRunning;
    }

    /** Runs a Check or Reset request with the button locked, then shows the new state or the error. */
    async _runSandboxAction(button, callback, busyText) {
        const original = button.textContent;
        button.disabled = true;
        button.textContent = busyText;
        this._showError('');
        try {
            const emitted = await callback.emitResult();
            const result = emitted.success ? emitted.data : null;
            if (result?.Sandbox) this._showSandbox(result.Sandbox);
            if (result?.Error) this._showError(result.Error);
        } catch (err) {
            this._showError(String(err));
        } finally {
            button.textContent = original;
            button.disabled = button === this.el.resetBtn && this._sandboxRunning;
        }
    }

    _readForm() {
        const values = {};
        this.el.body.querySelectorAll('[data-setting]').forEach(el => {
            const key = el.getAttribute('data-setting');
            if (!key) return;
            if (el.type === 'checkbox') values[key] = Boolean(el.checked);
            else if (el.type === 'number') values[key] = Number.parseInt(el.value, 10) || 0;
            else values[key] = el.value;
        });
        values.ScriptFolder = this._readScriptFolder();
        values.Model = this._readModel();
        return values;
    }

    /** The preset value itself, or the typed folder when the custom row is shown. */
    _readScriptFolder() {
        const { presetSelect, folderInput } = this.el;
        const preset = presetSelect ? presetSelect.value : '';
        if (preset !== 'custom') return preset;
        return folderInput ? folderInput.value.trim() : '';
    }

    /** The model fields of the form; headers are read from the text area as 'Name: value' lines. */
    _readModel() {
        const { modelProviderType, modelBaseUrl, modelApiKey, modelHeaders, modelIdInput } = this.el;
        return {
            ProviderType: modelProviderType ? modelProviderType.value : '',
            BaseUrl: modelBaseUrl ? modelBaseUrl.value.trim() : '',
            ApiKey: modelApiKey ? modelApiKey.value : '',
            Headers: this._parseHeaders(modelHeaders ? modelHeaders.value : ''),
            ModelId: modelIdInput ? modelIdInput.value.trim() : ''
        };
    }

    _parseHeaders(text) {
        const headers = {};
        let count = 0;
        (text || '').split(/\r?\n/).forEach(line => {
            const trimmed = line.trim();
            const separator = trimmed.indexOf(':');
            if (separator <= 0) return;
            const name = trimmed.substring(0, separator).trim();
            if (!name) return;
            headers[name] = trimmed.substring(separator + 1).trim();
            count++;
        });
        return count === 0 ? null : headers;
    }

    _formatHeaders(headers) {
        if (!headers) return '';
        return Object.keys(headers).map(name => `${name}: ${headers[name] ?? ''}`).join('\n');
    }

    _fillModel(model) {
        const value = model || {};
        const { modelProviderType, modelBaseUrl, modelApiKey, modelHeaders, modelIdInput, modelSelect } = this.el;
        this._ensureProviderType(value.ProviderType);
        if (modelProviderType) modelProviderType.value = value.ProviderType || '';
        if (modelBaseUrl) modelBaseUrl.value = value.BaseUrl || '';
        if (modelApiKey) modelApiKey.value = value.ApiKey || '';
        if (modelHeaders) modelHeaders.value = this._formatHeaders(value.Headers);
        if (modelIdInput) modelIdInput.value = value.ModelId || '';
        if (modelSelect) {
            modelSelect.textContent = '';
            modelSelect.style.display = 'none';
        }
    }

    /** Adds the stored provider type to the list when it is not one of the presets, so the field shows what was saved. */
    _ensureProviderType(providerType) {
        const { modelProviderType } = this.el;
        if (!modelProviderType || !providerType) return;
        const exists = Array.from(modelProviderType.options).some(option => option.value.toLowerCase() === providerType.toLowerCase());
        if (exists) return;
        const option = document.createElement('option');
        option.value = providerType;
        option.textContent = providerType;
        modelProviderType.appendChild(option);
    }

    /** Shows the model fields only while model calls are on. */
    _updateModelVisibility() {
        const { modelContainer, modelCallsCheckbox } = this.el;
        if (modelContainer) modelContainer.style.display = modelCallsCheckbox && modelCallsCheckbox.checked ? 'block' : 'none';
    }

    /** The option value is the list index: a built-in profile and an own one may have the same id. */
    _populateModelProfiles() {
        const { modelProfileSelect, modelFillBtn } = this.el;
        if (!modelProfileSelect) return;
        modelProfileSelect.textContent = '';
        this._profiles.forEach((profile, index) => {
            const option = document.createElement('option');
            option.value = String(index);
            option.textContent = `${profile.name || profile.providerName || profile.providerType || 'Profile'} — ${profile.customBaseUrl || ''}`;
            modelProfileSelect.appendChild(option);
        });
        const hasProfiles = this._profiles.length > 0;
        modelProfileSelect.disabled = !hasProfiles;
        if (modelFillBtn) {
            modelFillBtn.disabled = !hasProfiles;
            modelFillBtn.title = hasProfiles ? 'Copy the values of the chosen profile' : 'No profile with an address in Providers';
        }
    }

    /** Copies the connection of the chosen profile into the fields; it is a copy the user may edit afterwards. */
    _fillFromProfile() {
        const { modelProfileSelect, modelProviderType, modelBaseUrl, modelApiKey, modelHeaders } = this.el;
        if (!modelProfileSelect) return;
        const profile = this._profiles[Number(modelProfileSelect.value)];
        if (!profile) return;
        this._showError('');
        if (profile.providerType) {
            this._ensureProviderType(profile.providerType);
            if (modelProviderType) modelProviderType.value = profile.providerType;
        }
        if (modelBaseUrl) modelBaseUrl.value = profile.customBaseUrl || '';
        if (modelApiKey) modelApiKey.value = profile.customApiKey || '';
        if (modelHeaders) modelHeaders.value = this._formatHeaders(profile.headers);
    }

    _setModelsLoading(loading) {
        const { modelLoadBtn } = this.el;
        if (!modelLoadBtn) return;
        modelLoadBtn.disabled = loading;
        modelLoadBtn.textContent = loading ? 'Loading...' : 'Load models';
    }

    /** Keeps the list on the model id of the field; an id the list does not have leaves the list without a choice, so picking any row fills the field. */
    _syncModelSelect() {
        const { modelIdInput, modelSelect } = this.el;
        if (modelIdInput && modelSelect) modelSelect.value = modelIdInput.value.trim();
    }

    /** Asks the host for the models of the fields above; the host uses only these values, not the chat connection. An answer that comes after the dialog was closed is dropped. */
    async _loadModels() {
        const { modelLoadBtn, modelSelect, modelIdInput } = this.el;
        if (!modelLoadBtn || !modelSelect) return;
        const model = this._readModel();
        if (!model.ProviderType || !model.BaseUrl) {
            this._showError('Choose the provider type and the address before loading the models.');
            return;
        }
        const request = ++this._modelsRequest;
        this._setModelsLoading(true);
        this._showError('');
        try {
            const emitted = await this.onListModels.emitResult({
                ProviderType: model.ProviderType,
                BaseUrl: model.BaseUrl,
                ApiKey: model.ApiKey,
                Headers: model.Headers
            });
            if (request !== this._modelsRequest) return;
            const result = emitted.success ? emitted.data : null;
            if (result?.error) {
                modelSelect.style.display = 'none';
                this._showError(result.error);
                return;
            }
            const models = result?.models || [];
            modelSelect.textContent = '';
            models.forEach(item => {
                const option = document.createElement('option');
                option.value = item.id;
                option.textContent = item.name && item.name !== item.id ? `${item.name} (${item.id})` : item.id;
                modelSelect.appendChild(option);
            });
            modelSelect.style.display = models.length > 0 ? '' : 'none';
            if (modelIdInput && !modelIdInput.value.trim() && models.length > 0) modelIdInput.value = models[0].id;
            this._syncModelSelect();
            if (models.length === 0) this._showError('The provider returned no models.');
        } catch (err) {
            if (request === this._modelsRequest) this._showError(String(err));
        } finally {
            if (request === this._modelsRequest) this._setModelsLoading(false);
        }
    }

    _fillForm(state) {
        this.el.body.querySelectorAll('[data-setting]').forEach(el => {
            const key = el.getAttribute('data-setting');
            if (!key) return;
            const value = state[key];
            if (el.type === 'checkbox') el.checked = Boolean(value);
            else el.value = value !== undefined && value !== null ? String(value) : '';
        });
        this._fillScriptFolder(state.ScriptFolder);
        this._fillModel(state.Model);
        this._profiles = Array.isArray(state.Providers) ? state.Providers : [];
        this._populateModelProfiles();
        this._updateModelVisibility();
    }

    /** Shows the preset a saved value matches, or the custom row holding the path it does not match. */
    _fillScriptFolder(scriptFolder) {
        const { presetSelect, customRow, folderInput } = this.el;
        if (!presetSelect || !customRow || !folderInput) return;

        const value = (scriptFolder || '').trim();
        const preset = Array.from(presetSelect.options)
            .find(option => option.value !== 'custom' && option.value.toLowerCase() === value.toLowerCase());

        if (preset) {
            presetSelect.value = preset.value;
            folderInput.value = '';
            customRow.style.display = 'none';
            return;
        }

        presetSelect.value = 'custom';
        folderInput.value = value;
        customRow.style.display = 'flex';
    }

    /** Shows the folder path only for the custom preset. */
    _applyFolderPreset() {
        const { presetSelect, customRow } = this.el;
        if (!presetSelect || !customRow) return;
        customRow.style.display = presetSelect.value === 'custom' ? 'flex' : 'none';
    }

    /** Empties the list screen and forgets the answer it showed. */
    _clearScripts() {
        this._listResult = null;
        const { scriptsList, scriptsNote, count } = this.el;
        if (scriptsList) scriptsList.textContent = '';
        if (scriptsNote) scriptsNote.textContent = '';
        if (count) count.textContent = '';
    }

    /** Shows the settings screen with the Cancel and Save buttons. */
    _showSettingsView() {
        const { settingsView, listView, settingsActions, listActions } = this.el;
        if (settingsView) settingsView.classList.remove('hidden');
        if (listView) listView.classList.add('hidden');
        if (settingsActions) settingsActions.classList.remove('hidden');
        if (listActions) listActions.classList.add('hidden');
    }

    /** Shows the script list screen with the Back button. */
    _showListView() {
        const { settingsView, listView, settingsActions, listActions } = this.el;
        if (settingsView) settingsView.classList.add('hidden');
        if (listView) listView.classList.remove('hidden');
        if (settingsActions) settingsActions.classList.add('hidden');
        if (listActions) listActions.classList.remove('hidden');
    }

    /** Puts one centered message into the list, with a spinner while the list is loading. */
    _setPlaceholder(text, loading = false) {
        const { scriptsList } = this.el;
        if (!scriptsList) return;

        scriptsList.textContent = '';

        const placeholder = document.createElement('div');
        placeholder.className = 'loading-placeholder';

        if (loading) {
            const spinner = document.createElement('div');
            spinner.className = 'spinner';
            placeholder.appendChild(spinner);
        }

        const label = document.createElement('span');
        label.textContent = text || '';
        placeholder.appendChild(label);

        scriptsList.appendChild(placeholder);
    }

    /** Locks the Refresh button and spins its icon while the list is loading. */
    _updateRefresh() {
        const { refreshBtn } = this.el;
        if (!refreshBtn) return;
        refreshBtn.disabled = this._loadingScripts;
        refreshBtn.classList.toggle('spinning', this._loadingScripts);
    }

    /** Drops the request in flight, so an answer arriving later is ignored. */
    _cancelListRequest() {
        this._listRequest++;
        this._loadingScripts = false;
        this._updateRefresh();
    }

    /** Shows the button unless the form is Off, and blocks it until the custom folder has a path. */
    _updateScriptsAvailability() {
        const { showScriptsBtn, presetSelect, folderInput } = this.el;
        if (!showScriptsBtn) return;

        const preset = presetSelect ? presetSelect.value : '';
        const hidden = preset === '';
        if (hidden) this._cancelListRequest();

        showScriptsBtn.style.display = hidden ? 'none' : '';
        showScriptsBtn.disabled = preset === 'custom' && !(folderInput && folderInput.value.trim());
    }

    /** Resets the filter input and the text applied to the list. */
    _resetFilter() {
        this._filterText = '';
        const { filterInput } = this.el;
        if (filterInput) filterInput.value = '';
    }

    /** Opens the list screen of the folder chosen in the form, always with a fresh filter and a fresh listing. */
    async _showScripts() {
        this._resetFilter();
        this._showListView();
        this.el.filterInput?.focus();
        await this._loadScripts();
    }

    /** Loads the list of the folder chosen in the form; an answer arriving after Back or the dialog closing is ignored. */
    async _loadScripts() {
        const request = ++this._listRequest;
        this._loadingScripts = true;
        this._listResult = null;
        this._updateRefresh();

        const { scriptsNote, count } = this.el;
        if (scriptsNote) scriptsNote.textContent = '';
        if (count) count.textContent = '';
        this._setPlaceholder('Loading scripts...', true);

        try {
            const emitted = await this.onListScripts.emitResult(this._readScriptFolder());
            if (request !== this._listRequest) return;

            const result = emitted.success ? emitted.data : null;
            if (!result) {
                this._setPlaceholder('The script list could not be loaded.');
                return;
            }

            this._listResult = result;
            this._renderList();
        } catch (err) {
            if (request === this._listRequest) this._setPlaceholder(String(err));
        } finally {
            if (request === this._listRequest) {
                this._loadingScripts = false;
                this._updateRefresh();
            }
        }
    }

    /** Returns from the list screen on Back or Esc without touching the form; an answer still in flight is dropped. */
    _backToSettings() {
        this._cancelListRequest();
        this._resetFilter();
        this._clearScripts();
        this._showSettingsView();
        this.el.showScriptsBtn?.focus();
    }

    _isListViewShown() {
        return Boolean(this.el.listView && !this.el.listView.classList.contains('hidden'));
    }

    _onFilterChanged() {
        this._filterText = this.el.filterInput ? this.el.filterInput.value : '';
        if (this._listResult) this._renderList();
    }

    _matchesFilter(item) {
        const query = this._filterText.trim().toLowerCase();
        if (!query) return true;
        const name = (item?.Name || '').toLowerCase();
        const summary = (item?.Summary || '').toLowerCase();
        return name.includes(query) || summary.includes(query);
    }

    /** Shows the answer of the host: the folder line, the counter, the cards, and the loading, empty, missing and error states. */
    _renderList() {
        const { scriptsList, scriptsNote, count } = this.el;
        const result = this._listResult;
        if (!scriptsList || !scriptsNote || !result) return;

        scriptsList.textContent = '';
        scriptsNote.textContent = '';
        if (count) count.textContent = '';

        const state = result.State || 'error';
        const folder = result.Folder || '';
        const scripts = result.Scripts || [];

        if (state === 'solution-required') {
            this._setPlaceholder('Open the solution or folder to view scripts from this folder.');
            return;
        }

        if (state === 'off') {
            this._setPlaceholder('No saved scripts folder is configured.');
            return;
        }

        if (state === 'error') {
            this._setPlaceholder(result.Error || 'The script list could not be read.');
            return;
        }

        if (state === 'missing') {
            this._setPlaceholder(folder
                ? `Folder does not exist yet: ${folder}. It will be created when you save.`
                : 'No saved scripts folder was found in the workspace.');
            return;
        }

        const incomplete = result.Truncated ? ` - ${INCOMPLETE_TEXT}` : '';
        scriptsNote.textContent = (folder ? `Scripts in ${folder}` : 'Saved scripts') + incomplete;

        if (state === 'empty') {
            this._setPlaceholder(folder ? `No saved scripts in ${folder}.` : 'No saved scripts found.');
            return;
        }

        const filtered = scripts.filter(item => this._matchesFilter(item));
        if (count) {
            count.textContent = filtered.length === scripts.length
                ? `${scripts.length} ${scripts.length === 1 ? 'script' : 'scripts'}`
                : `${filtered.length} of ${scripts.length}`;
        }

        if (filtered.length === 0) {
            this._setPlaceholder('No scripts match the filter.');
            return;
        }

        filtered.forEach(item => scriptsList.appendChild(this._buildCard(item)));
    }

    /** One card of the list: the file name, its folder ('./' at the root) and the header summary or a muted placeholder. */
    _buildCard(item) {
        const card = document.createElement('div');
        card.className = 'script-card';

        const path = item?.Name || '';
        const slash = path.lastIndexOf('/');
        const fileName = slash >= 0 ? path.substring(slash + 1) : path;
        const folder = slash > 0 ? path.substring(0, slash + 1) : './';

        const name = document.createElement('div');
        name.className = 'script-card-name';
        name.textContent = fileName;
        name.title = fileName;
        card.appendChild(name);

        const subfolder = document.createElement('div');
        subfolder.className = 'script-card-folder';
        subfolder.textContent = folder;
        subfolder.title = folder;
        card.appendChild(subfolder);

        const summary = document.createElement('div');
        summary.className = item?.Summary ? 'script-card-summary' : 'script-card-summary is-empty';
        summary.textContent = item?.Summary || 'No description';
        if (item?.Summary) summary.title = item.Summary;
        card.appendChild(summary);

        return card;
    }

    /** Picks a folder with the native dialog and puts it into the custom row; a cancellation keeps the current value. */
    async _browseFolder() {
        const { presetSelect, folderInput, browseBtn } = this.el;
        browseBtn.disabled = true;
        this._showError('');

        try {
            const emitted = await this.onBrowseFolder.emitResult(folderInput.value || '');
            const result = emitted.success ? emitted.data : null;

            if (result?.SelectedPath) {
                presetSelect.value = 'custom';
                this._applyFolderPreset();
                folderInput.value = result.SelectedPath;
                this._updateScriptsAvailability();
            } else if (result?.Error) {
                this._showError(result.Error);
            }
        } catch (err) {
            this._showError(String(err));
        } finally {
            browseBtn.disabled = false;
        }
    }

    async show() {
        this.el = this._getElements();
        const {
            dialog, body, confirmBtn, cancelBtn, enableCheckbox, configContainer, checkBtn, resetBtn,
            presetSelect, customRow, folderInput, browseBtn, showScriptsBtn, settingsView, listView,
            settingsActions, listActions, backBtn, filterInput, count, refreshBtn
        } = this.el;

        if (!dialog || !body || !confirmBtn || !cancelBtn || !enableCheckbox || !configContainer || !checkBtn || !resetBtn ||
            !presetSelect || !customRow || !folderInput || !browseBtn || !showScriptsBtn || !settingsView || !listView ||
            !settingsActions || !listActions || !backBtn || !filterInput || !count || !refreshBtn) {
            throw new Error('Missing required scripts dialog elements');
        }

        confirmBtn.disabled = false;
        cancelBtn.disabled = false;
        this._listRequest++;
        this._loadingScripts = false;
        this._resetFilter();
        this._updateRefresh();
        this._clearScripts();
        this._showSettingsView();
        this._setModelsLoading(false);
        showScriptsBtn.style.display = 'none';
        this._showError('');

        try {
            const loaded = await this.onLoad.emitResult();
            const state = loaded.success ? loaded.data : null;
            if (state) {
                this._fillForm(state);
                this._updateScriptsAvailability();
                this._showSandbox(state.Sandbox);
                if (state.Error) this._showError(state.Error);
            }
        } catch (err) {
            console.error('Failed to populate scripts settings dialog', err);
        }

        configContainer.style.display = enableCheckbox.checked ? 'block' : 'none';
        this._updateModelVisibility();

        this._on(enableCheckbox, 'change', e => {
            configContainer.style.display = e.target.checked ? 'block' : 'none';
        });

        this._on(this.el.modelCallsCheckbox, 'change', () => this._updateModelVisibility());

        this._on(this.el.modelFillBtn, 'click', e => {
            e.preventDefault();
            this._fillFromProfile();
        });

        this._on(this.el.modelLoadBtn, 'click', e => {
            e.preventDefault();
            this._loadModels();
        });

        this._on(this.el.modelSelect, 'change', () => {
            if (this.el.modelSelect.value && this.el.modelIdInput) this.el.modelIdInput.value = this.el.modelSelect.value;
        });
        this._on(this.el.modelIdInput, 'input', () => this._syncModelSelect());
        this._on(checkBtn, 'click', e => {
            e.preventDefault();
            this._runSandboxAction(checkBtn, this.onCheck, 'Checking...');
        });
        this._on(resetBtn, 'click', e => {
            e.preventDefault();
            this._runSandboxAction(resetBtn, this.onReset, 'Resetting...');
        });
        this._on(presetSelect, 'change', () => {
            this._applyFolderPreset();
            this._updateScriptsAvailability();
        });
        this._on(folderInput, 'input', () => this._updateScriptsAvailability());
        this._on(browseBtn, 'click', e => {
            e.preventDefault();
            this._browseFolder();
        });
        this._on(showScriptsBtn, 'click', e => {
            e.preventDefault();
            this._showScripts();
        });
        this._on(backBtn, 'click', e => {
            e.preventDefault();
            this._backToSettings();
        });
        this._on(refreshBtn, 'click', e => {
            e.preventDefault();
            if (!this._loadingScripts) this._loadScripts();
        });
        this._on(filterInput, 'input', () => this._onFilterChanged());
        this._on(dialog, 'cancel', e => {
            if (!this._isListViewShown()) return;
            e.preventDefault();
            this._backToSettings();
        });

        return new Promise(resolve => {
            dialog.showModal();

            const onConfirm = async () => {
                const original = confirmBtn.textContent;
                confirmBtn.disabled = true;
                cancelBtn.disabled = true;
                confirmBtn.textContent = enableCheckbox.checked ? 'Checking...' : 'Saving...';
                this._showError('');

                try {
                    const form = this._readForm();
                    const emitted = await this.onSave.emitResult(form);
                    const result = emitted.success ? emitted.data : null;
                    if (result?.Sandbox) this._showSandbox(result.Sandbox);

                    if (result?.Success && result.Sandbox?.State !== 'Failed') {
                        this._cleanup();
                        dialog.close();
                        resolve(true);
                        return;
                    }

                    this._showError(result?.Error || (result?.Success ? 'Saved, but scripts cannot run on this computer: see Isolation above.' : 'The settings were not saved.'));
                } catch (err) {
                    this._showError(String(err));
                } finally {
                    confirmBtn.textContent = original;
                    confirmBtn.disabled = false;
                    cancelBtn.disabled = false;
                }
            };

            const onCancel = () => {
                this._cleanup();
                dialog.close();
                resolve(false);
            };

            confirmBtn.onclick = onConfirm;
            cancelBtn.onclick = onCancel;
            dialog.onclose = onCancel;
        });
    }
}
