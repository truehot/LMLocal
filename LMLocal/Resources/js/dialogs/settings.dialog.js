import { Icons, UIText } from '@app/constants/app.globals.js';
import { createCallback } from '@app/lib/callback.js';
import { populateProviderSelect } from '@app/lib/populate-provider.select.js';
import { resolveToolCallsDisplay } from '@app/lib/tool.calls.display.js';
import toast from '@app/lib/toast.js';
import { buildTestFailureMessage } from '@app/lib/test-connection.message.js';

const DEFAULT_TAB = 'connection';

const formatText = (template, values) => template.replace(/\{(\w+)\}/g, (match, key) => (values[key] !== undefined ? String(values[key]) : match));

export class SettingsDialog {
    constructor() {
        this.onLoad = createCallback();
        this.onSave = createCallback();
        this.onTestConnection = createCallback();
        this.onTestCertificate = createCallback();
        this.onGetKeyProtection = createCallback();
        this.onSetKeyProtection = createCallback();
        this.onGetEarlierHistory = createCallback();
        this.onImportEarlierHistory = createCallback();
        this.el = {};
        this._toggleHandler = null;
        this._providerChangeHandler = null;
        this._testBtnClickHandler = null;
        this._testBtnTimeout = null;
        this._testGeneration = 0;
        this._certTestBtnClickHandler = null;
        this._certTestBtnTimeout = null;
        this._certTestGeneration = 0;
        this._earlierHistoryClickHandler = null;
        this._tabClickHandler = null;
        this._dependencyChangeHandler = null;
        this._keyModeChangeHandler = null;
        this._apiKeyInputHandler = null;
        this._keyModeBusy = false;
        this._keyModeProtected = null;
        this._loadedSettings = {};
    }

    _getElements() {

        const dialog = document.getElementById('settings-dialog');

        return {
            dialog,
            body: dialog.querySelector('.modal-body'),
            sidebar: dialog.querySelector('.settings-sidebar'),
            form: dialog.querySelector('form'),
            confirmBtn: dialog.querySelector('#settings-dialog-confirm'),
            cancelBtn: dialog.querySelector('#settings-dialog-cancel'),
            toggleBtn: dialog.querySelector('.password-toggle'),
            apiKeyInput: dialog.querySelector('[data-setting="ApiKey"]'),
            providerSelect: dialog.querySelector('[data-setting="Provider"]'),
            baseUrlInput: dialog.querySelector('[data-setting="LmStudioBaseUrl"]'),
            certPathInput: dialog.querySelector('[data-setting="TrustedServerCertificatePath"]'),
            testBtn: dialog.querySelector('.test-connection-btn'),
            certTestBtn: dialog.querySelector('.test-certificate-btn'),
            apiKeyHint: dialog.querySelector('#settings-api-key-unreadable'),
            keyModeStatus: dialog.querySelector('#api-key-mode-status'),
            keyModePlainRadio: dialog.querySelector('#api-key-mode-plain'),
            keyModeDpapiRadio: dialog.querySelector('#api-key-mode-dpapi'),
            earlierHistoryBlock: dialog.querySelector('#earlier-history-block'),
            earlierHistoryBtn: dialog.querySelector('#earlier-history-import'),
            earlierHistoryStatus: dialog.querySelector('#earlier-history-status')
        };
    }

    _updateApiKeyHint() {
        const { apiKeyInput, apiKeyHint } = this.el;
        if (!apiKeyInput || !apiKeyHint) return;

        const unreadable = String(apiKeyInput.value || '').startsWith('dpapi:v1:');
        apiKeyHint.textContent = unreadable ? UIText.API_KEY_UNREADABLE : '';
        apiKeyHint.hidden = !unreadable;
    }

    _setKeyModeBusy(busy) {
        this._keyModeBusy = busy;

        const { keyModePlainRadio, keyModeDpapiRadio } = this.el;
        if (keyModePlainRadio) keyModePlainRadio.disabled = busy;
        if (keyModeDpapiRadio) keyModeDpapiRadio.disabled = busy;
    }

    /** Selects the option stored on disk, or none when the mode is unknown. */
    _syncKeyModeRadios() {
        const { keyModePlainRadio, keyModeDpapiRadio } = this.el;
        if (keyModePlainRadio) keyModePlainRadio.checked = this._keyModeProtected === false;
        if (keyModeDpapiRadio) keyModeDpapiRadio.checked = this._keyModeProtected === true;
    }

    async _refreshKeyProtection() {
        if (!this.el || !this.el.keyModeStatus) return;

        try {
            const result = await this.onGetKeyProtection.emitResult();
            if (!this.el || !this.el.keyModeStatus) return;

            if (result && result.success && result.data) {
                this._renderKeyProtection(result.data);
            } else {
                this.el.keyModeStatus.textContent = UIText.API_KEY_MODE_STATUS_FAILED;
            }
        } catch (err) {
            console.error('Failed to read the API key storage mode', err);
            if (this.el && this.el.keyModeStatus) this.el.keyModeStatus.textContent = UIText.API_KEY_MODE_STATUS_FAILED;
        }
    }

    async _applyKeyMode(protect) {
        if (this._keyModeBusy || !this.el || !this.el.keyModeStatus) return;

        const radio = protect ? this.el.keyModeDpapiRadio : this.el.keyModePlainRadio;
        const target = radio.closest('.radio-card');
        this._setKeyModeBusy(true);

        try {
            const result = await this.onSetKeyProtection.emitResult({ protect });
            if (!this.el || !this.el.keyModeStatus) return;

            const response = result && result.success ? result.data : null;
            if (response && response.Status) this._renderKeyProtection(response.Status);

            if (response && response.Success) {
                toast.show(protect ? UIText.API_KEY_MODE_DPAPI_DONE : UIText.API_KEY_MODE_PLAIN_DONE, 'success', 3000, target);
            } else {
                toast.show((response && response.Error) || UIText.API_KEY_MODE_FAILED, 'error', 6000, target);
            }
        } catch (err) {
            console.error('Failed to change the API key storage mode', err);
            toast.show(err?.message || UIText.API_KEY_MODE_FAILED, 'error', 4000);
        } finally {
            if (this.el) {
                this._setKeyModeBusy(false);
                this._syncKeyModeRadios();
            }
        }
    }

    _renderKeyProtection(status) {
        const { keyModeStatus } = this.el;
        if (!keyModeStatus) return;

        this._keyModeProtected = status && !status.Error ? Boolean(status.Protected) : null;
        this._syncKeyModeRadios();

        const lines = [];
        if (status && status.Error) lines.push(status.Error);

        ((status && status.Files) || []).forEach(file => {
            if (!file) return;

            const name = file.FileName || '';

            if (!file.Readable) {
                lines.push(formatText(UIText.API_KEY_FILE_UNREADABLE, { file: name }));
            } else if (file.InvalidJson) {
                lines.push(formatText(UIText.API_KEY_FILE_INVALID_JSON, { file: name }));
            } else if (file.MismatchedKeys) {
                lines.push(formatText(UIText.API_KEY_FILE_MISMATCH, { file: name, count: file.MismatchedKeys }));
            }

            if (file.UnreadableKeys) {
                lines.push(formatText(UIText.API_KEY_KEYS_UNREADABLE, { file: name, count: file.UnreadableKeys }));
            }
        });

        keyModeStatus.textContent = lines.join(' ');
    }

    /** Reads whether the hourly chat logs of an earlier version wait to be imported and shows the block only then. */
    async _refreshEarlierHistory() {
        const { earlierHistoryBlock } = this.el;
        if (!earlierHistoryBlock) return;

        try {
            const result = await this.onGetEarlierHistory.emitResult();
            if (!this.el || !this.el.earlierHistoryBlock) return;

            this._setEarlierHistoryVisible(Boolean(result && result.success && result.data && result.data.pending));
        } catch (err) {
            console.error('Failed to read the chat history of earlier versions', err);
            if (this.el && this.el.earlierHistoryBlock) this._setEarlierHistoryVisible(false);
        }
    }

    _setEarlierHistoryVisible(visible) {
        const { earlierHistoryBlock } = this.el;
        if (!earlierHistoryBlock) return;

        earlierHistoryBlock.hidden = !visible;
    }

    async _importEarlierHistory() {
        const { earlierHistoryBtn, earlierHistoryStatus } = this.el;
        if (!earlierHistoryBtn || earlierHistoryBtn.disabled) return;

        const label = earlierHistoryBtn.textContent;
        earlierHistoryBtn.disabled = true;
        earlierHistoryBtn.textContent = UIText.EARLIER_HISTORY_IMPORTING;
        if (earlierHistoryStatus) earlierHistoryStatus.textContent = '';

        try {
            const result = await this.onImportEarlierHistory.emitResult();

            if (!this.el || !this.el.earlierHistoryBtn) return;

            const response = (result && (result.data || result)) || {};
            const errorText = response.error ? String(response.error.message || response.error) : null;

            if (errorText) {
                earlierHistoryStatus.textContent = formatText(UIText.EARLIER_HISTORY_FAILED, { error: errorText });
                return;
            }

            if (!result || !result.success) {
                console.error('Importing the chat history of earlier versions failed', result && result.error);
                earlierHistoryStatus.textContent = UIText.EARLIER_HISTORY_REQUEST_FAILED;
                return;
            }

            if (response.oldLogsLeft) {
                earlierHistoryStatus.textContent = response.imported > 0
                    ? formatText(UIText.EARLIER_HISTORY_PARTIAL, { count: response.imported })
                    : UIText.EARLIER_HISTORY_NOT_MOVED;
                return;
            }

            earlierHistoryStatus.textContent = response.nothingToImport
                ? UIText.EARLIER_HISTORY_NOTHING
                : formatText(UIText.EARLIER_HISTORY_DONE, { count: response.imported });

            earlierHistoryBtn.hidden = true;
        } catch (err) {
            console.error('Failed to import the chat history of earlier versions', err);
            if (this.el && this.el.earlierHistoryStatus) {
                this.el.earlierHistoryStatus.textContent = err && err.message
                    ? formatText(UIText.EARLIER_HISTORY_FAILED, { error: err.message })
                    : UIText.EARLIER_HISTORY_REQUEST_FAILED;
            }
        } finally {
            if (this.el && this.el.earlierHistoryBtn) {
                this.el.earlierHistoryBtn.disabled = false;
                this.el.earlierHistoryBtn.textContent = label;
            }
        }
    }

    _selectTab(name) {
        const { sidebar, body } = this.el;
        if (!sidebar || !body) return;

        sidebar.querySelectorAll('.tab-btn').forEach(btn => {
            const isActive = btn.getAttribute('data-tab') === name;
            btn.classList.toggle('active', isActive);
            btn.setAttribute('aria-selected', isActive ? 'true' : 'false');
        });

        body.querySelectorAll('.tab-content').forEach(section => {
            section.classList.toggle('active', section.getAttribute('data-tab') === name);
        });

        body.scrollTop = 0;
    }

    _applyDependencies() {
        const { form } = this.el;
        if (!form) return;

        form.querySelectorAll('[data-depends-on]').forEach(group => {
            const parentKey = group.getAttribute('data-depends-on');
            const parent = parentKey ? form.querySelector(`[data-setting="${parentKey}"]`) : null;
            const input = group.querySelector('[data-setting]');
            const parentEnabled = Boolean(parent && parent.checked);

            if (input) {
                input.disabled = !parentEnabled;
                if (!parentEnabled && group.hasAttribute('data-reset-when-disabled')) {
                    input.checked = false;
                }
            }

            group.classList.toggle('is-disabled', !parentEnabled);
        });
    }

    _attachEvents() {
        const { toggleBtn, providerSelect, testBtn, certTestBtn, sidebar, form, apiKeyInput, keyModePlainRadio, keyModeDpapiRadio, earlierHistoryBtn } = this.el;

        if (sidebar && this._tabClickHandler) {
            sidebar.addEventListener('click', this._tabClickHandler);
        }
        if (form && this._dependencyChangeHandler) {
            form.addEventListener('change', this._dependencyChangeHandler);
        }
        if (toggleBtn && this._toggleHandler) {
            toggleBtn.addEventListener('click', this._toggleHandler);
        }
        if (providerSelect && this._providerChangeHandler) {
            providerSelect.addEventListener('change', this._providerChangeHandler);
        }
        if (testBtn && this._testBtnClickHandler) {
            testBtn.addEventListener('click', this._testBtnClickHandler);
        }
        if (certTestBtn && this._certTestBtnClickHandler) {
            certTestBtn.addEventListener('click', this._certTestBtnClickHandler);
        }
        if (keyModePlainRadio && this._keyModeChangeHandler) {
            keyModePlainRadio.addEventListener('change', this._keyModeChangeHandler);
        }
        if (keyModeDpapiRadio && this._keyModeChangeHandler) {
            keyModeDpapiRadio.addEventListener('change', this._keyModeChangeHandler);
        }
        if (apiKeyInput && this._apiKeyInputHandler) {
            apiKeyInput.addEventListener('input', this._apiKeyInputHandler);
        }
        if (earlierHistoryBtn && this._earlierHistoryClickHandler) {
            earlierHistoryBtn.addEventListener('click', this._earlierHistoryClickHandler);
        }
    }

    _detachEvents() {
        const { toggleBtn, providerSelect, testBtn, certTestBtn, sidebar, form, apiKeyInput, keyModePlainRadio, keyModeDpapiRadio, earlierHistoryBtn } = this.el;

        if (sidebar && this._tabClickHandler) {
            sidebar.removeEventListener('click', this._tabClickHandler);
        }
        if (form && this._dependencyChangeHandler) {
            form.removeEventListener('change', this._dependencyChangeHandler);
        }
        if (toggleBtn && this._toggleHandler) {
            toggleBtn.removeEventListener('click', this._toggleHandler);
        }
        if (providerSelect && this._providerChangeHandler) {
            providerSelect.removeEventListener('change', this._providerChangeHandler);
        }
        if (testBtn && this._testBtnClickHandler) {
            testBtn.removeEventListener('click', this._testBtnClickHandler);
        }
        if (certTestBtn && this._certTestBtnClickHandler) {
            certTestBtn.removeEventListener('click', this._certTestBtnClickHandler);
        }
        if (keyModePlainRadio && this._keyModeChangeHandler) {
            keyModePlainRadio.removeEventListener('change', this._keyModeChangeHandler);
        }
        if (keyModeDpapiRadio && this._keyModeChangeHandler) {
            keyModeDpapiRadio.removeEventListener('change', this._keyModeChangeHandler);
        }
        if (apiKeyInput && this._apiKeyInputHandler) {
            apiKeyInput.removeEventListener('input', this._apiKeyInputHandler);
        }
        if (earlierHistoryBtn && this._earlierHistoryClickHandler) {
            earlierHistoryBtn.removeEventListener('click', this._earlierHistoryClickHandler);
        }
    }

    _cleanup() {
        this.onLoad.off();
        this.onSave.off();
        this.onTestConnection.off();
        this.onTestCertificate.off();
        this.onGetKeyProtection.off();
        this.onSetKeyProtection.off();
        this.onGetEarlierHistory.off();
        this.onImportEarlierHistory.off();
        this._detachEvents();
        if (this._testBtnTimeout) {
            clearTimeout(this._testBtnTimeout);
            this._testBtnTimeout = null;
        }
        if (this._certTestBtnTimeout) {
            clearTimeout(this._certTestBtnTimeout);
            this._certTestBtnTimeout = null;
        }
        this._testGeneration += 1;
        this._certTestGeneration += 1;
        this._earlierHistoryClickHandler = null;
        this.el = {};
        this._toggleHandler = null;
        this._providerChangeHandler = null;
        this._testBtnClickHandler = null;
        this._certTestBtnClickHandler = null;
        this._tabClickHandler = null;
        this._dependencyChangeHandler = null;
        this._keyModeChangeHandler = null;
        this._apiKeyInputHandler = null;
        this._keyModeBusy = false;
        this._keyModeProtected = null;
        this._loadedSettings = {};
    }

    _resetTestButton() {
        const testBtn = this.el?.testBtn;
        if (!testBtn) return;

        if (this._testBtnTimeout) {
            clearTimeout(this._testBtnTimeout);
            this._testBtnTimeout = null;
        }

        testBtn.disabled = false;
        testBtn.classList.remove('success', 'error');

        const iconSlot = testBtn.querySelector('.btn-icon-slot');
        if (iconSlot) {
            iconSlot.innerHTML = Icons.LINK;
        }
    }

    _resetCertificateTestButton() {
        const certTestBtn = this.el?.certTestBtn;
        if (!certTestBtn) return;

        if (this._certTestBtnTimeout) {
            clearTimeout(this._certTestBtnTimeout);
            this._certTestBtnTimeout = null;
        }

        certTestBtn.disabled = false;
        certTestBtn.classList.remove('success', 'error');

        const iconSlot = certTestBtn.querySelector('.btn-icon-slot');
        if (iconSlot) {
            iconSlot.innerHTML = Icons.LINK;
        }
    }

    async show() {
        let resolved = false;
        this.el = this._getElements();

        const { dialog, body, form, confirmBtn, cancelBtn, toggleBtn, apiKeyInput, providerSelect, baseUrlInput, certPathInput, testBtn, certTestBtn } = this.el;

        if (!dialog || !body || !confirmBtn || !cancelBtn || !toggleBtn || !apiKeyInput || !providerSelect || !baseUrlInput || !certPathInput) {
            throw new Error('Missing required dialog elements');
        }

        this._resetTestButton();
        this._resetCertificateTestButton();

        try {
            const result = await this.onLoad.emitResult();

            const settings = result.success ? result.data : {};

            if (settings) {
                const elems = body.querySelectorAll('[data-setting]');
                elems.forEach(el => {
                    const key = el.getAttribute('data-setting');
                    if (!key) return;
                    let val = settings[key];

                    if (el.type === 'checkbox') {
                        el.checked = Boolean(val);
                    } else if (el.type === 'radio') {
                        if (val === undefined || val === null) return;
                        el.checked = String(val) === String(el.value);
                    } else if (el.id === 'provider-select') {
                        return;
                    } else if (el.tagName === 'SELECT') {
                        const mode = key === 'ToolCallsDisplay' ? resolveToolCallsDisplay(settings) : val;
                        if (mode === undefined || mode === null || mode === '') return;
                        el.value = String(mode);
                        if (el.selectedIndex < 0) el.selectedIndex = 0;
                    } else {
                        el.value = val !== undefined && val !== null ? String(val) : '';
                    }
                });

                this._loadedSettings = result.data || {};

                populateProviderSelect(providerSelect, result.data || {}, settings, { showRemovedProvider: true });
                this._updateApiKeyHint();

                providerSelect.dispatchEvent(new Event('change', { bubbles: true }));
            }
        }
        catch (e) {
            console.error('Failed to populate settings dialog', e);
        }

        this._applyDependencies();

        this._tabClickHandler = (e) => {
            const btn = e.target.closest('.tab-btn');
            const name = btn ? btn.getAttribute('data-tab') : null;
            if (!name) return;
            this._selectTab(name);
            if (name === 'api-keys') this._refreshKeyProtection();
        };

        this._dependencyChangeHandler = (e) => {
            const target = e.target;
            const key = target && target.getAttribute ? target.getAttribute('data-setting') : null;
            if (!key || !this.el.form) return;
            if (!this.el.form.querySelector(`[data-depends-on="${key}"]`)) return;
            this._applyDependencies();
        };

        this._toggleHandler = () => {
            const isPassword = apiKeyInput.type === 'password';
            apiKeyInput.type = isPassword ? 'text' : 'password';
            toggleBtn.style.color = isPassword ? 'var(--accent-color)' : 'var(--muted-color)';
        };

        this._apiKeyInputHandler = () => this._updateApiKeyHint();

        this._earlierHistoryClickHandler = (e) => {
            e.preventDefault();
            this._importEarlierHistory();
        };

        this._refreshEarlierHistory();

        this._providerChangeHandler = (e) => {
            const selectedOption = e.target.options[e.target.selectedIndex];

            if (selectedOption._providerData) {
                const provider = selectedOption._providerData;
                baseUrlInput.value = provider.customBaseUrl || '';
                apiKeyInput.value = provider.customApiKey || '';
            }

            this._updateApiKeyHint();
        };

        this._testBtnClickHandler = async (e) => {
            e.preventDefault();

            if (this._testBtnTimeout) {
                clearTimeout(this._testBtnTimeout);
                this._testBtnTimeout = null;
            }

            const generation = ++this._testGeneration;

            const provider = providerSelect.value;
            const url = baseUrlInput.value;

            if (!provider) { providerSelect.focus(); return; }
            if (!url) { baseUrlInput.focus(); return; }

            const iconSlot = testBtn.querySelector('.btn-icon-slot');
            if (!iconSlot) return;

            testBtn.disabled = true;
            testBtn.classList.remove('success', 'error');
            iconSlot.innerHTML = '<span class="btn-spinner"></span>';

            try {
                const selectedOption = providerSelect.options[providerSelect.selectedIndex];
                let providerType = 'openai';
                if (selectedOption._providerData) {
                    const type = selectedOption._providerData.providerType;
                    if (type) providerType = type;
                } else if (this._loadedSettings && this._loadedSettings.Provider) {
                    providerType = this._loadedSettings.Provider;
                }

                const result = await this.onTestConnection.emitResult({
                    provider: providerType,
                    url: url,
                    apiKey: apiKeyInput.value,
                    certificatePath: certPathInput.value
                });

                if (!this.el || generation !== this._testGeneration) return;

                if (result && result.success) {
                    iconSlot.innerHTML = Icons.SUCCESS;
                    testBtn.classList.add('success');
                } else {
                    iconSlot.innerHTML = Icons.ERROR;
                    testBtn.classList.add('error');
                    toast.show(buildTestFailureMessage(result, url), 'error', 6000, testBtn);
                }
            } catch (err) {
                console.error('Test connection error', err);
                if (!this.el || generation !== this._testGeneration) return;
                iconSlot.innerHTML = Icons.ERROR;
                testBtn.classList.add('error');
                toast.show(err?.message || UIText.CONNECTION_TEST_FAILED, 'error', 4000, testBtn);
            } finally {
                if (!this.el || generation !== this._testGeneration) return;
                this._testBtnTimeout = setTimeout(() => {
                    this._resetTestButton();
                    this._testBtnTimeout = null;
                }, 3000);
            }
        };

        this._certTestBtnClickHandler = async (e) => {
            e.preventDefault();

            if (this._certTestBtnTimeout) {
                clearTimeout(this._certTestBtnTimeout);
                this._certTestBtnTimeout = null;
            }

            const generation = ++this._certTestGeneration;
            const path = certPathInput.value;

            if (!path) { certPathInput.focus(); return; }

            const iconSlot = certTestBtn.querySelector('.btn-icon-slot');
            if (!iconSlot) return;

            certTestBtn.disabled = true;
            certTestBtn.classList.remove('success', 'error');
            iconSlot.innerHTML = '<span class="btn-spinner"></span>';

            try {
                const result = await this.onTestCertificate.emitResult({ path });

                if (!this.el || generation !== this._certTestGeneration) return;

                if (result && result.success) {
                    iconSlot.innerHTML = Icons.SUCCESS;
                    certTestBtn.classList.add('success');
                    const thumbprint = result.thumbprint ? ' · ' + result.thumbprint : '';
                    toast.show(UIText.CERTIFICATE_VALID + thumbprint, 'success', 4000, certTestBtn);
                } else {
                    iconSlot.innerHTML = Icons.ERROR;
                    certTestBtn.classList.add('error');
                    toast.show(result?.error?.message || UIText.CERTIFICATE_TEST_FAILED, 'error', 4000, certTestBtn);
                }
            } catch (err) {
                console.error('Test certificate error', err);
                if (!this.el || generation !== this._certTestGeneration) return;
                iconSlot.innerHTML = Icons.ERROR;
                certTestBtn.classList.add('error');
                toast.show(err?.message || UIText.CERTIFICATE_TEST_FAILED, 'error', 4000, certTestBtn);
            } finally {
                if (!this.el || generation !== this._certTestGeneration) return;
                this._certTestBtnTimeout = setTimeout(() => {
                    this._resetCertificateTestButton();
                    this._certTestBtnTimeout = null;
                }, 3000);
            }
        };

        this._keyModeChangeHandler = (e) => {
            this._applyKeyMode(Boolean(e.currentTarget) && e.currentTarget.id === 'api-key-mode-dpapi');
        };

        this._syncKeyModeRadios();
        this._selectTab(DEFAULT_TAB);

        this._attachEvents();

        return new Promise((resolve) => {
            dialog.showModal();

            const onConfirm = async () => {
                if (resolved) return;
                try {
                    if (form && !form.checkValidity()) {
                        const firstInvalid = form.querySelector(':invalid');
                        const invalidTab = firstInvalid ? firstInvalid.closest('.tab-content') : null;
                        if (invalidTab) this._selectTab(invalidTab.getAttribute('data-tab'));
                        if (typeof form.reportValidity === 'function') form.reportValidity();
                        if (firstInvalid) firstInvalid.focus();
                        return;
                    }

                    const elems = body.querySelectorAll('[data-setting]');

                    const newSettings = {};
                    elems.forEach(el => {
                        const key = el.getAttribute('data-setting');
                        if (!key) return;
                        if (el.type === 'checkbox') {
                            newSettings[key] = !!el.checked;
                        } else if (el.type === 'radio') {
                            if (!el.checked) return;
                            const asNum = parseInt(el.value, 10);
                            newSettings[key] = Number.isNaN(asNum) ? el.value : asNum;
                        } else {
                            // For select and text inputs, keep string value
                            newSettings[key] = el.value;
                        }
                    });

                    if (newSettings.Provider) {
                        const selectedOption = providerSelect.options[providerSelect.selectedIndex];
                        if (selectedOption._providerData) {
                            newSettings.Provider = selectedOption._providerData.providerType || 'openai';
                            newSettings.ProviderId = selectedOption._providerData.id ?? null;
                        } else if (this._loadedSettings && this._loadedSettings.Provider) {
                            newSettings.Provider = this._loadedSettings.Provider;
                            newSettings.ProviderId = this._loadedSettings.ProviderId ?? null;
                        }
                    }

                    const result = await this.onSave.emitResult(newSettings);
                    if (!result || !result.success) {
                        toast.show(UIText.SETTINGS_SAVE_FAILED, 'error', 5000, confirmBtn);
                        return;
                    }

                    resolved = true;
                    dialog.close();
                    resolve(true);
                }
                catch (err) {
                    console.error('Failed to save settings', err);
                    toast.show(err?.message || UIText.SETTINGS_SAVE_FAILED, 'error', 5000, confirmBtn);
                }
            };

            const onCancel = () => {
                if (resolved) return;
                resolved = true;
                dialog.close();
                resolve(false);
            };

            const onClose = () => {
                if (!resolved) {
                    resolve(false);
                }
                this._cleanup();
            };

            confirmBtn.onclick = onConfirm;
            cancelBtn.onclick = onCancel;
            dialog.onclose = onClose;
        });
    }
}
