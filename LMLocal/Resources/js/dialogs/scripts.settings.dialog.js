import { createCallback } from '@app/lib/callback.js';

const SANDBOX_TEXT = Object.freeze({
    NotChecked: { badge: 'warning', prefix: '● ' },
    Ready: { badge: 'success', prefix: '✓ ' },
    Failed: { badge: 'error', prefix: '❌ ' }
});

/**
 * Dialog of scripts.json: whether the AI may run C# scripts, how runs are confirmed, the saved scripts folder, the read-only
 * folders and limits, and the state of the isolation with its Check and Reset buttons.
 */
export class ScriptsSettingsDialog {
    constructor() {
        this.onLoad = createCallback();
        this.onSave = createCallback();
        this.onBrowseFolder = createCallback();
        this.onCheck = createCallback();
        this.onReset = createCallback();
        this.el = {};
        this._handlers = [];
    }

    _getElements() {
        const dialog = document.getElementById('scripts-settings-dialog');
        return {
            dialog,
            body: dialog?.querySelector('.modal-body'),
            form: dialog?.querySelector('#scripts-settings-form'),
            confirmBtn: dialog?.querySelector('#scripts-dialog-confirm'),
            cancelBtn: dialog?.querySelector('#scripts-dialog-cancel'),
            enableCheckbox: dialog?.querySelector('#scripts-dialog-enable-checkbox'),
            configContainer: dialog?.querySelector('#scripts-dialog-config-container'),
            presetSelect: dialog?.querySelector('#scripts-dialog-folder-preset'),
            customRow: dialog?.querySelector('#scripts-dialog-custom-folder-row'),
            folderInput: dialog?.querySelector('#scripts-dialog-folder'),
            browseBtn: dialog?.querySelector('#scripts-dialog-browse-btn'),
            sandboxStatus: dialog?.querySelector('#scripts-dialog-sandbox-status'),
            checkBtn: dialog?.querySelector('#scripts-dialog-check-btn'),
            resetBtn: dialog?.querySelector('#scripts-dialog-reset-btn'),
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
        this._handlers.forEach(off => off());
        this._handlers = [];
        this.el = {};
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
        return values;
    }

    /** The preset value itself, or the typed folder when the custom row is shown. */
    _readScriptFolder() {
        const { presetSelect, folderInput } = this.el;
        const preset = presetSelect ? presetSelect.value : '';
        if (preset !== 'custom') return preset;
        return folderInput ? folderInput.value.trim() : '';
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
            presetSelect, customRow, folderInput, browseBtn
        } = this.el;

        if (!dialog || !body || !confirmBtn || !cancelBtn || !enableCheckbox || !configContainer || !checkBtn || !resetBtn ||
            !presetSelect || !customRow || !folderInput || !browseBtn) {
            throw new Error('Missing required scripts dialog elements');
        }

        confirmBtn.disabled = false;
        cancelBtn.disabled = false;
        this._showError('');

        try {
            const loaded = await this.onLoad.emitResult();
            const state = loaded.success ? loaded.data : null;
            if (state) {
                this._fillForm(state);
                this._showSandbox(state.Sandbox);
                if (state.Error) this._showError(state.Error);
            }
        } catch (err) {
            console.error('Failed to populate scripts settings dialog', err);
        }

        configContainer.style.display = enableCheckbox.checked ? 'block' : 'none';

        this._on(enableCheckbox, 'change', e => {
            configContainer.style.display = e.target.checked ? 'block' : 'none';
        });
        this._on(checkBtn, 'click', e => {
            e.preventDefault();
            this._runSandboxAction(checkBtn, this.onCheck, 'Checking...');
        });
        this._on(resetBtn, 'click', e => {
            e.preventDefault();
            this._runSandboxAction(resetBtn, this.onReset, 'Resetting...');
        });
        this._on(presetSelect, 'change', () => this._applyFolderPreset());
        this._on(browseBtn, 'click', e => {
            e.preventDefault();
            this._browseFolder();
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
                    const emitted = await this.onSave.emitResult(this._readForm());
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
