import bridgeClient from '@app/api/bridge.client.js';

import { SkillPopup } from '@app/components/skill.popup.component.js';

import { UIText, Config, Icons } from '@app/constants/app.globals.js';
import { AppStatus } from '@app/store/app.status.js';
import { appSelectors } from '@app/store/app.selectors.js';
import { createCallback } from '@app/lib/callback.js';
import { validateImageFile, validateTextFile, readImageFile, readTextFile } from '@app/lib/attachment.processor.js';
import { openImageInNewTab } from '@app/lib/image.utils.js';
import toast from '@app/lib/toast.js';

/**
 * InputComponent - manages the user input area and submit controls.
 * Handles input resizing, Enter/Send events, and exposes `onClick` and `onEnter`
 * callbacks for the controller to handle send/stop behavior.
 * Provides `setup` and `reset` methods to (re)initialize or clean up DOM connections.
 */
class InputComponent {
    static RESIZE_MIN = 80;
    static RESIZE_MAX = 600;
    static AI_TOOLS_OPTIONS = [
        { value: 'none', label: 'No tools' },
        { value: 'readonly', label: 'Read Only' },
        { value: 'readwrite', label: 'Read & Write' }
    ];

    constructor() {
        this.elements = {};

        this.onClick = createCallback();
        this.onEnter = createCallback();
        this.onTabChanged = createCallback();
        this.onAiToolsChanged = createCallback();
        this.onSubAgentsToggled = createCallback();
        this.onEditModeChanged = createCallback();
        this.onSkillsRequested = createCallback();

        this._resizeState = { active: false, startY: 0, startHeight: 0 };
        this._resizerBound = { down: null, move: null, up: null };
        this._images = [];      // { id, name, mimeType, dataUrl } for attached images
        this._editMode = false; // true while the input holds the last prompt and Send replaces it
        this._draftBeforeEdit = null; // what was in the field before; given back when the edit ends
        this._inputSession = this._createInputSession();
        this._skillPopup = null;        // SkillPopup: the "/" list of skills
    }

    /**
     * Creates a fresh input session.
     */
    _createInputSession() {
        return {
            pendingImages: new Set(),
            pendingFiles: new Set(),
        };
    }

    _getElements() {
        return {
            inputWrapper: document.querySelector('.input-wrapper'),
            userInput: document.getElementById('userInput'),
            mainBtn: document.getElementById('mainBtn'),
            contextToggleBtn: document.getElementById('contextToggleBtn'),
            openFileBtn: document.getElementById('openFileBtn'),
            attachFileInput: document.getElementById('attachFileInput'),
            attachmentsPreview: document.getElementById('attachments-preview'),
            dropdown: document.getElementById('actionDropdown'),
            dropdownTrigger: document.querySelector('.dropdown-trigger'),
            selectedOption: document.getElementById('selectedOption'),
            dropdownMenu: document.querySelector('.dropdown-menu'),
            aiToolsDropdown: document.getElementById('aiToolsDropdown'),
            aiToolsSelectedOption: document.getElementById('aiToolsSelectedOption'),
            aiToolsDropdownMenu: document.getElementById('aiToolsDropdownMenu'),
            subAgentsToggleBtn: document.getElementById('subAgentsToggleBtn'),
        };
    }

    _handleInput = () => {
        const el = this.elements.userInput;
        if (!el) return;

        el.style.height = 'auto';
        if (el.value.length > 0) {
            el.style.height = `${el.scrollHeight}px`;
        }
        this._syncExpandedState();
        this._skillPopup?.update(el.value, this._editMode);
    };

    // ─── Pasted image attachments ─────────────────────────────────────────

    _syncExpandedState = () => {
        const hasText = this.elements.userInput?.value?.length > 0;
        const hasImages = this._images.length > 0;
        const isResized = this._isResized();

        if (hasText || hasImages || isResized || this._editMode) {
            this.elements.inputWrapper?.classList.add('expanded');
        } else {
            this.elements.inputWrapper?.classList.remove('expanded');
        }
    };

    _isResized() {
        const el = this.elements.userInput;
        if (!el) return false;
        return el.style.getPropertyValue('min-height') !== '';
    }

    // ─── Skills: "/" list and the label of a called skill ────────────────

    /** Name of the skill the text calls with /name, or null when the first word is not a known skill. */
    resolveSkillName(text) {
        return this._skillPopup ? this._skillPopup.resolveSkillName(text) : null;
    }

    /** Catalog for the "/" list and the label of a called skill. */
    setSkills(skills) {
        this._skillPopup?.setSkills(skills);
    }

    /** Puts "/name " into the field; the message itself is sent by Enter or Send as usual. */
    _applySkill(name) {
        const el = this.elements.userInput;
        if (!el || !name) return;

        el.value = '/' + name + ' ';
        this._handleInput();
        el.focus();
        el.setSelectionRange(el.value.length, el.value.length);
    }

    _warnImage = (message) => {
        console.warn('[ImagePaste]', message);
        toast.show(message, 'error');
    };

    _handlePaste = (e) => {
        const items = e.clipboardData?.items;
        if (!items) return;

        const imageFiles = [];
        for (const item of items) {
            if (item.kind === 'file' && Config.IMAGE_ALLOWED_TYPES.includes(item.type)) {
                const file = item.getAsFile();
                if (file) imageFiles.push(file);
            }
        }
        if (imageFiles.length === 0) return;

        const accepted = this._acceptImageFiles(imageFiles);
        if (accepted > 0) e.preventDefault();
    };

    /**
     * Validates and starts async reads for image files, reserving slots synchronously so IMAGE_MAX_COUNT is not bypassed by a multi-file batch.
     */
    _acceptImageFiles(files) {
        let accepted = 0;
        for (const file of files) {

            const pending = this._inputSession.pendingImages.size;
            if (this._images.length + pending >= Config.IMAGE_MAX_COUNT) {
                this._warnImage(UIText.IMAGE_TOO_MANY);
                break;
            }
            try {
                validateImageFile(file, {
                    maxSize: Config.IMAGE_MAX_FILE_SIZE_BYTES,
                    allowedTypes: Config.IMAGE_ALLOWED_TYPES,
                });
            } catch (error) {
                this._warnImage(error.code === 'too-large'
                    ? `${UIText.IMAGE_TOO_LARGE} (${file.name})`
                    : `${UIText.IMAGE_UNSUPPORTED} (${file.name})`);
                continue;
            }
            accepted++;
            this._startImageOperation(file);
        }
        return accepted;
    }

    /**
     * Starts an async image read and registers it in the current session's pending set. 
     */
    _startImageOperation(file) {
        const session = this._inputSession;
        const id = Symbol();

        session.pendingImages.add(id);

        readImageFile(file, {
            compress: Config.IMAGE_COMPRESSION_ENABLED,
            compressOptions: {
                quality: Config.IMAGE_COMPRESSION_QUALITY,
                maxDimension: Config.IMAGE_COMPRESSION_MAX_DIMENSION,
            },
        })
            .then(result => {
                if (session !== this._inputSession) return;
                this._addImage(result);
            })
            .catch(error => {
                if (session !== this._inputSession) return;
                console.warn('[ImagePaste] Failed to read:', file.name, error);
            })
            .finally(() => {
                session.pendingImages.delete(id);
            });
    }

    _addImage({ name, mimeType, dataUrl }) {
        this._images.push({
            id: Date.now() + '_' + Math.random().toString(36).slice(2, 8),
            name,
            mimeType,
            dataUrl,
        });
        this._renderAttachments();
        this._syncExpandedState();
    }

    _hasPendingImages() {
        return this._inputSession.pendingImages.size > 0;
    }

    _hasPendingFiles() {
        return this._inputSession.pendingFiles.size > 0;
    }

    _renderAttachments() {
        const container = this.elements.attachmentsPreview;
        if (!container) return;
        container.innerHTML = '';
        if (this._images.length === 0) {
            container.classList.add('hidden');
            return;
        }
        container.classList.remove('hidden');
        for (const img of this._images) {
            const item = document.createElement('div');
            item.className = 'attachment-item';
            item.setAttribute('data-image-id', img.id);
            const thumb = document.createElement('img');
            thumb.className = 'attachment-thumb';
            thumb.src = img.dataUrl;
            thumb.alt = img.name;
            const name = document.createElement('span');
            name.className = 'attachment-name';
            name.textContent = img.name;
            const btn = document.createElement('button');
            btn.type = 'button';
            btn.className = 'btn-remove-attachment';
            btn.title = 'Remove';
            btn.innerHTML = '&times;';
            item.appendChild(thumb);
            item.appendChild(name);
            item.appendChild(btn);
            container.appendChild(item);
        }
    }

    _handleAttachmentClick = (e) => {
        const btn = e.target.closest('.btn-remove-attachment');
        if (btn) {
            const item = btn.closest('.attachment-item');
            if (!item) return;
            const id = item.getAttribute('data-image-id');
            this._images = this._images.filter(img => img.id !== id);
            this._renderAttachments();
            this._syncExpandedState();
            return;
        }

        const thumb = e.target.closest('.attachment-thumb');
        if (thumb && thumb.src) {
            openImageInNewTab(thumb.src);
        }
    };

    _handleKeydown = async (e) => {
        if (this._skillPopup?.handleKey(e)) return;

        if (e.key === 'Escape' && this._editMode) {
            e.preventDefault();
            this.exitEditMode();
            return;
        }

        if (e.key === 'Enter' && !e.shiftKey) {
            e.preventDefault();
            if (this._hasPendingImages()) {
                this._warnImage(UIText.IMAGE_PROCESSING);
                return;
            }
            if (this._hasPendingFiles()) {
                console.warn('[FileAttach]', UIText.FILES_PROCESSING);
                toast.show(UIText.FILES_PROCESSING, 'error');
                return;
            }
            const value = this.elements.userInput?.value;
            const hasActiveContent = this.elements.contextToggleBtn.classList.contains('active');
            const images = this._images.map(img => img.dataUrl);
            if (await this.onEnter.emit(value, hasActiveContent, images)) {
                this.clearInput();
            }
        }
    };

    _handleClick = async () => {
        if (this._hasPendingImages()) {
            this._warnImage(UIText.IMAGE_PROCESSING);
            return;
        }
        if (this._hasPendingFiles()) {
            console.warn('[FileAttach]', UIText.FILES_PROCESSING);
            toast.show(UIText.FILES_PROCESSING, 'error');
            return;
        }
        const value = this.elements.userInput?.value;
        const hasActiveContent = this.elements.contextToggleBtn.classList.contains('active');
        const images = this._images.map(img => img.dataUrl);
        if (await this.onClick.emit(value, hasActiveContent, images)) {
            this.clearInput();
        }
    };

    _handleContextToggle = async (e) => {
        if (e && typeof e.preventDefault === 'function') e.preventDefault();
        this.elements.contextToggleBtn.classList.toggle('active');
    };

    _handleSubAgentsToggle = async (e) => {
        if (e && typeof e.preventDefault === 'function') e.preventDefault();
        this.onSubAgentsToggled.emit();
    };

    _handleDropdownToggle = (e) => {
        if (e && typeof e.stopPropagation === 'function') e.stopPropagation();
        if (this.elements.aiToolsDropdown) this.elements.aiToolsDropdown.classList.remove('active');
        this.elements.dropdown.classList.toggle('active');
    };

    _handleDropdownItemClick = (e) => {
        const item = e.target.closest && e.target.closest('.dropdown-item');
        if (!item) return;

        const tabId = item.getAttribute('data-value');
        const displayName = item.textContent || '';
        const selected = this.elements.selectedOption;
        const dropdown = this.elements.dropdown;

        if (selected) {
            selected.textContent = displayName;
        }
        if (dropdown) {
            dropdown.classList.remove('active');
        }

        this.onTabChanged.emit(tabId);
    };

    _handleAiToolsDropdownToggle = (e) => {
        if (e && typeof e.stopPropagation === 'function') e.stopPropagation();
        if (this.elements.dropdown) this.elements.dropdown.classList.remove('active');
        this.elements.aiToolsDropdown.classList.toggle('active');
    };

    _handleAiToolsDropdownItemClick = (e) => {
        const item = e.target.closest && e.target.closest('.dropdown-item');
        if (!item) return;

        const mode = item.getAttribute('data-value');
        const displayName = item.textContent || '';
        const selected = this.elements.aiToolsSelectedOption;
        const dropdown = this.elements.aiToolsDropdown;

        if (selected) {
            selected.textContent = displayName;
        }
        if (dropdown) {
            dropdown.classList.remove('active');
        }

        this.onAiToolsChanged.emit(mode);
    };

    // ─── Drag-and-drop file handling ────────────────────────────────────────

    _preventDefaults(e) {
        e.preventDefault();
        e.stopPropagation();
    }

    _handleDragEnter = () => {
        if (this.elements.inputWrapper) {
            this.elements.inputWrapper.classList.add('drag-over');
        }
    };

    _handleDragOver = () => {
        if (this.elements.inputWrapper) {
            this.elements.inputWrapper.classList.add('drag-over');
        }
    };

    _handleDragLeave = () => {
        if (this.elements.inputWrapper) {
            this.elements.inputWrapper.classList.remove('drag-over');
        }
    };

    _handleDrop = async (e) => {
        if (this.elements.inputWrapper) {
            this.elements.inputWrapper.classList.remove('drag-over');
        }

        const dt = e.dataTransfer;

        if (dt.files && dt.files.length > 0) {
            const files = Array.from(dt.files);
            const imageFiles = files.filter(f => Config.IMAGE_ALLOWED_TYPES.includes(f.type));
            const textFiles = files.filter(f => !Config.IMAGE_ALLOWED_TYPES.includes(f.type));

            if (imageFiles.length > 0) this._acceptImageFiles(imageFiles);
            if (textFiles.length > 0) await this._appendFilesAsMarkdown(textFiles);

            if (imageFiles.length > 0 || textFiles.length > 0) {
                this._focusUserInput();
            }
            return;
        }

        const text = dt.getData('text/plain');
        if (text) {
            const el = this.elements.userInput;
            if (!el) return;
            const separator = el.value.length > 0 && !el.value.endsWith('\n') ? '\n' : '';
            el.value += separator + text;
            this._handleInput();
        }
    };

    _handleOpenFileClick = (e) => {
        if (e && typeof e.preventDefault === 'function') e.preventDefault();
        if (this.elements.attachFileInput) {
            this.elements.attachFileInput.click();
        }
    };

    _handleAttachFileChange = async (e) => {
        const input = e.target;
        const files = input && input.files ? Array.from(input.files) : [];
        if (files.length > 0) {
            const imageFiles = files.filter(f => Config.IMAGE_ALLOWED_TYPES.includes(f.type));
            const textFiles = files.filter(f => !Config.IMAGE_ALLOWED_TYPES.includes(f.type));

            if (imageFiles.length > 0) this._acceptImageFiles(imageFiles);
            if (textFiles.length > 0) await this._appendFilesAsMarkdown(textFiles);
        }
        if (input) {
            input.value = '';
        }
        this._focusUserInput();
    };

    _appendFilesAsMarkdown = async (files) => {
        const session = this._inputSession;
        const id = Symbol();
        session.pendingFiles.add(id);

        try {
            const results = [];

            for (const file of files.slice(0, Config.DRAG_DROP_MAX_FILES)) {
                try {
                    validateTextFile(file, {
                        maxSize: Config.DRAG_DROP_MAX_FILE_SIZE_BYTES,
                        allowedExtensions: Config.DRAG_DROP_ALLOWED_EXTENSIONS,
                    });
                } catch (error) {
                    if (error.code === 'too-large') {
                        console.warn(`[FileAttach] Skipped oversized file: ${file.name} (${(file.size / 1024).toFixed(0)} KB)`);
                        toast.show(`${UIText.FILES_TOO_LARGE} (${file.name})`, 'error');
                    } else {
                        console.warn(`[FileAttach] Skipped unsupported file: ${file.name}`);
                        toast.show(`${UIText.FILES_UNSUPPORTED} (${file.name})`, 'error');
                    }
                    continue;
                }

                try {
                    const result = await readTextFile(file);
                    results.push(result.markdown);
                } catch (err) {
                    console.warn(`[FileAttach] Failed to read file: ${file.name}`, err);
                }
            }

            if (session !== this._inputSession) return;
            if (results.length === 0) return;

            const el = this.elements.userInput;
            if (!el) return;

            const separator = el.value.length > 0 && !el.value.endsWith('\n') ? '\n' : '';
            el.value += separator + results.join('\n');
            this._handleInput();
        } finally {
            session.pendingFiles.delete(id);
        }
    };

    _focusUserInput() {
        const el = this.elements.userInput;
        if (!el || el.disabled) return;

        bridgeClient.focusAsync().catch((e) => { console.error(e); });
        el.focus();
        el.setSelectionRange(el.value.length, el.value.length);
        el.scrollTop = el.scrollHeight;
    }

    _attachDragDrop() {
        const wrapper = this.elements.inputWrapper;
        if (!wrapper) return;

        const events = ['dragenter', 'dragover', 'dragleave', 'drop'];
        for (const name of events) {
            wrapper.addEventListener(name, this._preventDefaults, false);
        }
        wrapper.addEventListener('dragenter', this._handleDragEnter, false);
        wrapper.addEventListener('dragover', this._handleDragOver, false);
        wrapper.addEventListener('dragleave', this._handleDragLeave, false);
        wrapper.addEventListener('drop', this._handleDrop, false);
    }

    _detachDragDrop() {
        const wrapper = this.elements.inputWrapper;
        if (!wrapper) return;

        const events = ['dragenter', 'dragover', 'dragleave', 'drop'];
        for (const name of events) {
            wrapper.removeEventListener(name, this._preventDefaults, false);
        }
        wrapper.removeEventListener('dragenter', this._handleDragEnter, false);
        wrapper.removeEventListener('dragover', this._handleDragOver, false);
        wrapper.removeEventListener('dragleave', this._handleDragLeave, false);
        wrapper.removeEventListener('drop', this._handleDrop, false);
    }


    _attachEvents() {

        const { userInput, mainBtn, contextToggleBtn, dropdownTrigger, dropdown, aiToolsDropdown } = this.elements;
        if (!userInput || !mainBtn || !contextToggleBtn || !dropdownTrigger || !dropdown) return;

        userInput.addEventListener('input', this._handleInput);
        userInput.addEventListener('keydown', this._handleKeydown);
        userInput.addEventListener('paste', this._handlePaste);
        mainBtn.addEventListener('click', this._handleClick);
        contextToggleBtn.addEventListener('click', this._handleContextToggle);
        if (this.elements.subAgentsToggleBtn) {
            this.elements.subAgentsToggleBtn.addEventListener('click', this._handleSubAgentsToggle);
        }
        if (this.elements.openFileBtn) {
            this.elements.openFileBtn.addEventListener('click', this._handleOpenFileClick);
        }
        if (this.elements.attachFileInput) {
            this.elements.attachFileInput.addEventListener('change', this._handleAttachFileChange);
        }
        if (this.elements.attachmentsPreview) {
            this.elements.attachmentsPreview.addEventListener('click', this._handleAttachmentClick);
        }

        dropdownTrigger.addEventListener('click', this._handleDropdownToggle);
        dropdown.addEventListener('click', this._handleDropdownItemClick);

        if (aiToolsDropdown) {
            const aiToolsTrigger = aiToolsDropdown.querySelector('.dropdown-trigger');
            if (aiToolsTrigger) {
                aiToolsTrigger.addEventListener('click', this._handleAiToolsDropdownToggle);
            }
            aiToolsDropdown.addEventListener('click', this._handleAiToolsDropdownItemClick);
        }
    }

    _detachEvents() {
        const { userInput, mainBtn, contextToggleBtn, dropdownTrigger, dropdown, aiToolsDropdown } = this.elements;
        if (userInput) {
            userInput.removeEventListener('input', this._handleInput);
            userInput.removeEventListener('keydown', this._handleKeydown);
            userInput.removeEventListener('paste', this._handlePaste);
        }
        if (this.elements.attachmentsPreview) {
            this.elements.attachmentsPreview.removeEventListener('click', this._handleAttachmentClick);
        }
        if (mainBtn) {
            mainBtn.removeEventListener('click', this._handleClick);
        }
        if (contextToggleBtn) {
            contextToggleBtn.removeEventListener('click', this._handleContextToggle);
        }
        if (this.elements.subAgentsToggleBtn) {
            this.elements.subAgentsToggleBtn.removeEventListener('click', this._handleSubAgentsToggle);
        }
        if (this.elements.openFileBtn) {
            this.elements.openFileBtn.removeEventListener('click', this._handleOpenFileClick);
        }
        if (this.elements.attachFileInput) {
            this.elements.attachFileInput.removeEventListener('change', this._handleAttachFileChange);
        }
        if (dropdownTrigger) {
            dropdownTrigger.removeEventListener('click', this._handleDropdownToggle);
        }
        if (dropdown) {
            dropdown.removeEventListener('click', this._handleDropdownItemClick);
        }
        if (aiToolsDropdown) {
            const aiToolsTrigger = aiToolsDropdown.querySelector('.dropdown-trigger');
            if (aiToolsTrigger) {
                aiToolsTrigger.removeEventListener('click', this._handleAiToolsDropdownToggle);
            }
            aiToolsDropdown.removeEventListener('click', this._handleAiToolsDropdownItemClick);
        }
    }

    _updateControls(state, prev) {
        if (
            prev &&
            state.status === prev.status &&
            appSelectors.isBusy(state.status) === appSelectors.isBusy(prev.status)
        ) {
            return;
        }

        const isBusy = appSelectors.isBusy(state.status);
        const canSend = appSelectors.canSend(state.status);
        const isStopping = state.status === AppStatus.STOPPING;

        this.elements.userInput.disabled = !canSend;
        this.elements.contextToggleBtn.disabled = !canSend;
        if (this.elements.subAgentsToggleBtn) this.elements.subAgentsToggleBtn.disabled = !canSend;
        this.elements.mainBtn.disabled = isStopping;
        if (this.elements.openFileBtn) this.elements.openFileBtn.disabled = !canSend;
        if (this.elements.attachFileInput) this.elements.attachFileInput.disabled = !canSend;

        const buttonText = isBusy
            ? UIText.BUTTON_STOP
            : isStopping
                ? UIText.BUTTON_WAIT
                : UIText.BUTTON_SEND


        this.elements.mainBtn.textContent = buttonText;
        this.elements.mainBtn.className = `main-btn ${isBusy || isStopping ? 'btn-stop' : ''}`;
    }

    clearInput() {
        const el = this.elements.userInput;
        if (!el) return;
        el.value = '';
        el.style.removeProperty('min-height');
        el.style.removeProperty('height');
        el.style.height = 'auto';
        if (this.elements.inputWrapper) this.elements.inputWrapper.classList.remove('expanded');
        if (this.elements.contextToggleBtn) this.elements.contextToggleBtn.classList.remove('active');

        this._inputSession = this._createInputSession();
        this._images = [];
        this._renderAttachments();
        this._leaveEditMode();
        this._restoreDraft();
        this._skillPopup?.hide();
    }

    /**
     * Puts the last prompt back into the input and marks it as being edited: Send replaces the exchange.
     */
    startEditLastPrompt(text) {
        const el = this.elements.userInput;
        const value = typeof text === 'string' ? text : '';

        if (!el || !value) return false;

        if (this._editMode) return false;

        this._saveDraft();

        el.value = value;
        this._handleInput();

        this._editMode = true;
        this._renderEditBanner(true);
        this.onEditModeChanged.emit(true);
        this._focusUserInput();
        return true;
    }

    isEditModeActive() {
        return this._editMode;
    }

    /**
     * Cancels the edit: the prompt leaves the field, the draft comes back. The chat is left untouched.
     * Send leaves the edit through clearInput as well, after the prompt was accepted.
     */
    exitEditMode() {
        if (!this._editMode) return;
        this.clearInput();
    }

    /**
     * Gives text back to the field without losing what is there: an empty field takes it as is, otherwise it goes
     * below the current text. Used for an edited prompt whose replacement the backend refused.
     */
    appendText(text) {
        const el = this.elements.userInput;
        const value = typeof text === 'string' ? text : '';
        if (!el || !value) return;

        el.value = el.value ? `${el.value}\n\n${value}` : value;
        this._handleInput();
        this._focusUserInput();
    }

    /**
     * Gives images back to the field as data URLs, up to the image limit. Used for a prompt the host did not send.
     */
    appendImages(dataUrls) {
        const urls = Array.isArray(dataUrls)
            ? dataUrls.filter(url => typeof url === 'string' && url.startsWith('data:image/'))
            : [];
        if (urls.length === 0) return;

        const free = Math.max(0, Config.IMAGE_MAX_COUNT - this._images.length - this._inputSession.pendingImages.size);

        for (const dataUrl of urls.slice(0, free)) {
            const mimeType = dataUrl.slice('data:'.length, dataUrl.search(/[;,]/));
            this._addImage({ name: `image.${mimeType.split('/')[1] || 'png'}`, mimeType, dataUrl });
        }

        if (urls.length > free) this._warnImage(UIText.IMAGE_TOO_MANY);
        this._focusUserInput();
    }

    _leaveEditMode() {
        const wasEditing = this._editMode;
        this._editMode = false;
        this._renderEditBanner(false);

        if (wasEditing) this.onEditModeChanged.emit(false);
    }

    /**
     * Puts the content of the field aside before the last prompt replaces it, so the draft is not lost.
     */
    _saveDraft() {
        const el = this.elements.userInput;
        const text = el ? el.value : '';
        const images = this._images.slice();

        this._draftBeforeEdit = (text || images.length > 0) ? { text, images } : null;

        this._images = [];
        this._renderAttachments();
    }

    _restoreDraft() {
        const draft = this._draftBeforeEdit;
        if (!draft) return;

        this._draftBeforeEdit = null;

        const el = this.elements.userInput;
        if (!el) return;

        el.value = draft.text || '';
        this._images = Array.isArray(draft.images) ? draft.images : [];
        this._renderAttachments();
        this._handleInput();
    }

    /**
     * Shows or hides the edit banner.
     */
    _renderEditBanner(visible) {
        const wrapper = this.elements.inputWrapper;
        if (!wrapper) return;

        const banner = visible ? this._ensureEditBanner() : wrapper.querySelector('.edit-prompt-banner');

        if (banner) {
            banner.classList.toggle('hidden', !visible);

            const hint = banner.querySelector('.edit-prompt-hint');
            if (hint) hint.classList.toggle('hidden', !this._draftBeforeEdit);
        }

        wrapper.classList.toggle('editing-prompt', !!visible);

        this._syncExpandedState();
    }

    _ensureEditBanner() {
        const wrapper = this.elements.inputWrapper;
        if (!wrapper) return null;

        let banner = wrapper.querySelector('.edit-prompt-banner');
        if (banner) return banner;

        banner = document.createElement('div');
        banner.className = 'edit-prompt-banner hidden';

        const text = document.createElement('span');
        text.className = 'edit-prompt-text';
        text.textContent = UIText.EDIT_BANNER_TEXT;

        const meta = document.createElement('div');
        meta.className = 'edit-prompt-meta';

        const sub = document.createElement('span');
        sub.className = 'edit-prompt-sub';
        sub.textContent = UIText.EDIT_BANNER_SUBTEXT;

        const hint = document.createElement('span');
        hint.className = 'edit-prompt-hint hidden';
        hint.textContent = UIText.EDIT_BANNER_DRAFT_HINT;

        meta.appendChild(sub);
        meta.appendChild(hint);

        const cancel = document.createElement('button');
        cancel.type = 'button';
        cancel.className = 'edit-prompt-cancel';
        cancel.title = UIText.EDIT_CANCEL_TOOLTIP;
        cancel.setAttribute('aria-label', UIText.EDIT_CANCEL_TOOLTIP);
        cancel.innerHTML = Icons.REMOVE;
        cancel.addEventListener('click', (e) => {
            if (e && typeof e.preventDefault === 'function') e.preventDefault();
            if (e && typeof e.stopPropagation === 'function') e.stopPropagation();
            this.exitEditMode();
        });

        banner.appendChild(text);
        banner.appendChild(meta);
        banner.appendChild(cancel);

        wrapper.insertBefore(banner, wrapper.firstChild);
        return banner;
    }

    _initResizer() {
        const resizer = document.getElementById('input-drag-resizer');
        if (!resizer) return;
        this._resizerBound.down = this._onResizerMouseDown.bind(this);
        resizer.addEventListener('mousedown', this._resizerBound.down);
    }

    _onResizerMouseDown(e) {
        const wrapper = this.elements.inputWrapper;
        const el = this.elements.userInput;
        if (!wrapper || !el || !wrapper.classList.contains('expanded')) return;

        this._resizeState.active = true;
        this._resizeState.startY = e.clientY;
        this._resizeState.startHeight = el.getBoundingClientRect().height;

        const resizer = document.getElementById('input-drag-resizer');
        if (resizer) resizer.classList.add('is-resizing');
        document.body.style.cursor = 'ns-resize';
        document.body.style.userSelect = 'none';

        this._resizerBound.move = this._onResizerMouseMove.bind(this);
        this._resizerBound.up = this._onResizerMouseUp.bind(this);
        document.addEventListener('mousemove', this._resizerBound.move);
        document.addEventListener('mouseup', this._resizerBound.up);
    }

    _onResizerMouseMove(e) {
        if (!this._resizeState.active) return;

        const deltaY = e.clientY - this._resizeState.startY;
        const newHeight = Math.min(
            InputComponent.RESIZE_MAX,
            Math.max(InputComponent.RESIZE_MIN, this._resizeState.startHeight - deltaY)
        );
        this.elements.userInput.style.setProperty('min-height', `${newHeight}px`, 'important');
    }

    _onResizerMouseUp() {
        this._resizeState.active = false;

        const resizer = document.getElementById('input-drag-resizer');
        if (resizer) resizer.classList.remove('is-resizing');
        document.body.style.cursor = '';
        document.body.style.userSelect = '';

        document.removeEventListener('mousemove', this._resizerBound.move);
        document.removeEventListener('mouseup', this._resizerBound.up);
        this._resizerBound.move = null;
        this._resizerBound.up = null;
    }

    _destroyResizer() {
        const resizer = document.getElementById('input-drag-resizer');
        if (resizer && this._resizerBound.down)
            resizer.removeEventListener('mousedown', this._resizerBound.down);
        if (this._resizerBound.move)
            document.removeEventListener('mousemove', this._resizerBound.move);
        if (this._resizerBound.up)
            document.removeEventListener('mouseup', this._resizerBound.up);
        this._resizerBound = { down: null, move: null, up: null };
    }

    setup() {
        this.reset();
        this.elements = this._getElements();

        const required = [
            'userInput',
            'mainBtn',
            'contextToggleBtn',
            'subAgentsToggleBtn',
            'dropdownTrigger',
            'dropdown',
        ];
        const missing = required.filter(name => !this.elements[name]);
        if (missing.length > 0) {
            console.error(`InputComponent setup failed: missing elements [${missing.join(', ')}]`);
            return this;
        }

        this._attachEvents();
        this._attachDragDrop();
        this._initResizer();
        this.renderAiToolsOptions();
        this._skillPopup = new SkillPopup({ wrapper: this.elements.inputWrapper });
        this._skillPopup.onPick.on(name => this._applySkill(name));
        this._skillPopup.onSkillsRequested.on(() => this.onSkillsRequested.emit());
        return this;
    }

    updateAppState(state, prev) {
        if (this.elements.userInput && this.elements.mainBtn) {
            this._updateControls(state, prev);
        }

        if (state.status === AppStatus.CLEARING) {
            this.exitEditMode();
        }
    }

    reset() {
        this._draftBeforeEdit = null;
        this._detachDragDrop();
        this._destroyResizer();
        this._detachEvents();
        this.clearInput();
        this._skillPopup?.destroy();
        this._skillPopup = null;
        this.elements = {};
    }

    hideDropdown() {
        if (this.elements.dropdown) this.elements.dropdown.classList.remove('active');
        if (this.elements.aiToolsDropdown) this.elements.aiToolsDropdown.classList.remove('active');
    }

    updateInstructionsState(state, prev) {
        if (!this.elements.dropdownMenu || !this.elements.selectedOption) return;

        if (state.instructions === prev?.instructions && state.selectedTabId === prev?.selectedTabId) return;

        const instructions = state.instructions || [];
        const selectedTabId = state.selectedTabId;

        if (!instructions || !instructions?.length) {
            this.elements.dropdown.style.display = "none";
            return;
        }

        this.elements.dropdownMenu.innerHTML = '';

        let defaultTab = null;
        let tabToSelect = null;

        for (const tab of instructions) {
            if (tab.enabled) {
                const item = document.createElement('div');
                item.className = 'dropdown-item';
                item.setAttribute('data-value', tab.id);
                item.textContent = tab.displayName;
                this.elements.dropdownMenu.appendChild(item);

                if (selectedTabId && tab.id == selectedTabId) {
                    tabToSelect = tab;
                }
                if (!defaultTab) {
                    defaultTab = tab;
                }
            }
        }

        if (!tabToSelect && defaultTab) {
            tabToSelect = defaultTab;
        }

        if (tabToSelect) {
            this.elements.selectedOption.textContent = tabToSelect.displayName;
            this.elements.dropdown.style.display = "block";
        } else {
            this.elements.dropdown.style.display = "none";
        }
    }

    renderAiToolsOptions() {
        if (!this.elements.aiToolsDropdownMenu) return;
        this.elements.aiToolsDropdownMenu.innerHTML = '';
        for (const option of InputComponent.AI_TOOLS_OPTIONS) {
            const item = document.createElement('div');
            item.className = 'dropdown-item';
            item.setAttribute('data-value', option.value);
            item.textContent = option.label;
            this.elements.aiToolsDropdownMenu.appendChild(item);
        }
    }

    updateSettingsState(state, prev) {
        if (!this.elements.aiToolsSelectedOption) return;

        const subAgentsBtn = this.elements.subAgentsToggleBtn;
        if (
            prev &&
            state.EnableAiTools === prev.EnableAiTools &&
            state.EnableAiWriteTools === prev.EnableAiWriteTools &&
            (!subAgentsBtn || state.EnableSubAgents === prev.EnableSubAgents)
        ) {
            return;
        }

        const mode = state.EnableAiTools
            ? (state.EnableAiWriteTools ? 'readwrite' : 'readonly')
            : 'none';

        const option = InputComponent.AI_TOOLS_OPTIONS.find(o => o.value === mode);
        if (option) {
            this.elements.aiToolsSelectedOption.textContent = option.label;
        }

        if (subAgentsBtn) {
            subAgentsBtn.classList.toggle('active', !!state.EnableSubAgents);
        }
    }
};

const inputComponent = new InputComponent();
export { inputComponent };