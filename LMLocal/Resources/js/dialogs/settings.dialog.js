import { Icons, UIText } from '@app/constants/app.globals.js';
import { createCallback } from '@app/lib/callback.js';
import { populateProviderSelect } from '@app/lib/populate-provider.select.js';
import { resolveToolCallsDisplay } from '@app/lib/tool.calls.display.js';
import toast from '@app/lib/toast.js';
import { buildTestFailureMessage } from '@app/lib/test-connection.message.js';

const DEFAULT_TAB = 'connection';

export class SettingsDialog {
    constructor() {
        this.onLoad = createCallback();
        this.onSave = createCallback();
        this.onTestConnection = createCallback();
        this.onTestCertificate = createCallback();
        this.el = {};
        this._toggleHandler = null;
        this._providerChangeHandler = null;
        this._testBtnClickHandler = null;
        this._testBtnTimeout = null;
        this._testGeneration = 0;
        this._certTestBtnClickHandler = null;
        this._certTestBtnTimeout = null;
        this._certTestGeneration = 0;
        this._tabClickHandler = null;
        this._dependencyChangeHandler = null;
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
            certTestBtn: dialog.querySelector('.test-certificate-btn')
        };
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
        const { toggleBtn, providerSelect, testBtn, certTestBtn, sidebar, form } = this.el;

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
    }

    _detachEvents() {
        const { toggleBtn, providerSelect, testBtn, certTestBtn, sidebar, form } = this.el;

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
    }

    _cleanup() {
        this.onLoad.off();
        this.onSave.off();
        this.onTestConnection.off();
        this.onTestCertificate.off();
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
        this.el = {};
        this._toggleHandler = null;
        this._providerChangeHandler = null;
        this._testBtnClickHandler = null;
        this._certTestBtnClickHandler = null;
        this._tabClickHandler = null;
        this._dependencyChangeHandler = null;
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

                populateProviderSelect(providerSelect, result.data || {}, settings);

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
            if (name) this._selectTab(name);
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

        this._providerChangeHandler = (e) => {
            const selectedOption = e.target.options[e.target.selectedIndex];

            if (selectedOption._providerData) {
                const provider = selectedOption._providerData;
                baseUrlInput.value = provider.customBaseUrl || '';
                apiKeyInput.value = provider.customApiKey || '';
            }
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
                        }
                    }

                    const result = await this.onSave.emitResult(newSettings);
                    resolved = true;
                    dialog.close();
                    resolve(result.success);
                }
                catch (err) {
                    console.error('Failed to save settings', err);
                    resolved = true;
                    dialog.close();
                    resolve(false);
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
