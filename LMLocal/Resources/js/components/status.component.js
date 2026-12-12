import { UIText } from '@app/constants/app.globals.js';
import { AppStatus } from '@app/store/app.status.js';
import { appSelectors } from '@app/store/app.selectors.js';
import { createCallback } from '@app/lib/callback.js';
import { formatDuration, formatSpeed } from '@app/lib/formatting.js';
import { toolbarComponent } from '@app/components/toolbar.component.js';

/** Interval of the elapsed time of a request; the value is computed from the start time, not incremented per tick. */
const ELAPSED_TICK_MS = 1000;

/** Most names the skills tip line lists before it is shortened. */
const SKILL_NAME_LIMIT = 10;

/** Most "large" skills and skipped folders the tip lines list. */
const SKILL_LARGE_LINES = 3;
const SKILL_SKIPPED_LINES = 5;

/**
 * UI component that displays application connection and token usage status. The component wires DOM elements, updates visual state from the application store, and exposes an `onRetry` callback for retrying connections.
 **/
class StatusComponent {
    constructor() {
        this.elements = {};
        this.retryTimeout = null;
        this.connectTimeout = null;
        this._elapsedTimer = null;
        this._elapsedStartedAt = 0;
        this.onRetry = createCallback();
        this.onConnect = createCallback();
        this.onClearChat = createCallback();
        this._providerName = null;
        this._currentAppState = null;
        this._settingsState = null;
        this._currentInstructionsState = null;
        this._lastSignature = null;
        this._tipAnchors = [];
        this._projectInstructionsInfo = null;
        this._skillsInfo = null;
    }

    _getElements() {
        return {
            connStatus: document.getElementById('conn-status'),
            retryBtn: document.getElementById('retry-btn'),
            connectBtn: document.getElementById('connect-btn'),
            statusText: document.getElementById('status-text'),
            statusBar: document.getElementById('status-bar'),
            rateLimitStatus: document.getElementById('rate-limit-status'),
            liveTokenCount: document.getElementById('live-token-count'),
            elapsedTime: document.getElementById('elapsed-time'),
            tokenCountText: document.getElementById('token-number'),
            tokensSpeed: document.getElementById('tokens-speed'),
            clearChatBtn: document.getElementById('clear-chat-btn'),
            toolsModeStatus: document.getElementById('tools-mode-status'),
        };
    }

    _updateConnectionStatus(appState, prevAppState) {
        if (prevAppState && appState.status === prevAppState.status) return;

        const status = appState.status;
        const error = appState.error;
        let connText = '', connClass = '';

        switch (status) {
            case AppStatus.INITIALIZING:
            case AppStatus.CONNECTING:
                connText = UIText.STATUS_CONNECTING;
                connClass = 'status-label waiting';
                break;
            case AppStatus.OFFLINE:
                connText = UIText.STATUS_OFFLINE;
                if (error) {
                    connClass = 'status-label offline';
                } else {
                    connClass = 'status-label waiting';
                }
                break;
            case AppStatus.IDLE:
            case AppStatus.PROCESSING:
            case AppStatus.STREAMING:
            case AppStatus.THINKING:
            case AppStatus.FINISHING:
            case AppStatus.EXECUTING:
            case AppStatus.STEPPING:
            case AppStatus.RESPONDING:
            case AppStatus.COMPACTING:
            case AppStatus.STOPPING:
            case AppStatus.ERROR:
                connText = this._providerName || UIText.STATUS_ONLINE;
                connClass = 'status-label online';
                break;
            default:
                connText = UIText.STATUS_UNKNOWN;
                connClass = 'status-label';
        }

        if (this.elements.connStatus) {
            this.elements.connStatus.textContent = connText;
            this.elements.connStatus.className = connClass;
        }

        if (this.elements.retryBtn && this.elements.connectBtn) {
            if (status === AppStatus.OFFLINE) {
                if (error) {
                    this.elements.retryBtn.style.display = 'inline-block';
                    this.elements.connectBtn.style.display = 'none';
                } else {
                    this.elements.retryBtn.style.display = 'none';
                    this.elements.connectBtn.style.display = 'inline-block';
                }
            } else {
                this.elements.retryBtn.style.display = 'none';
                this.elements.connectBtn.style.display = 'none';
            }
        } else if (this.elements.retryBtn) {
            this.elements.retryBtn.style.display = status === AppStatus.OFFLINE ? 'inline-block' : 'none';
        }
    }

    /** Live counter: elapsed time, then SubAgent or main model numbers; visible for the whole request, so it never blinks. */
    _updateTokenCounter(appState, prevAppState) {
        const statusChanged = !prevAppState || appState.status !== prevAppState.status;
        const tokensChanged = !prevAppState ||
            appState.roundTokens !== prevAppState.roundTokens ||
            appState.tokenSpeed !== prevAppState.tokenSpeed;
        const subAgentsChanged = !prevAppState || appState.subAgentTokens !== prevAppState.subAgentTokens;

        if (!statusChanged && !tokensChanged && !subAgentsChanged) return;

        const busy = this._isRequestStatus(appState.status);
        this._syncElapsedTimer(busy);

        if (this.elements.liveTokenCount) {
            this.elements.liveTokenCount.style.display = busy ? "inline-flex" : "none";
        }

        if (busy) this._renderTokenCounter(appState);
    }

    /** Status of a running request; CONNECTING, INITIALIZING and CLEARING are busy but no request. */
    _isRequestStatus(status) {
        return appSelectors.isGenerating(status) ||
            status === AppStatus.COMPACTING ||
            status === AppStatus.STOPPING;
    }

    /** Runs the 1 s timer of the elapsed time only while a request runs. */
    _syncElapsedTimer(busy) {
        if (busy) {
            if (this._elapsedTimer) return;
            this._elapsedStartedAt = Date.now();
            this._elapsedTimer = setInterval(() => this._renderTokenCounter(this._currentAppState), ELAPSED_TICK_MS);
            return;
        }

        if (this._elapsedTimer) {
            clearInterval(this._elapsedTimer);
            this._elapsedTimer = null;
        }
        this._elapsedStartedAt = 0;
    }

    /** Writes the elapsed time, then the numbers: the running SubAgents' own, else the main model's while it streams. */
    _renderTokenCounter(appState) {
        if (!appState) return;

        // Starts at 1s: a running request never shows 0s.
        const elapsed = this._elapsedStartedAt > 0
            ? formatDuration(Math.max(1000, Date.now() - this._elapsedStartedAt), true)
            : "";

        const subAgent = this._subAgentTokenText(appState.subAgentTokens);

        const generating = appState.status === AppStatus.THINKING ||
            appState.status === AppStatus.STREAMING ||
            appState.status === AppStatus.FINISHING;

        let number = "";
        let speed = "";

        if (subAgent) {
            number = subAgent.number;
            speed = subAgent.speed;
        } else if (generating) {
            number = appState.roundTokens > 0 ? `${appState.roundTokens} ${UIText.TEXT_TOKENS}` : "";
            speed = appState.tokenSpeed > 0 ? `(${formatSpeed(appState.tokenSpeed)} ${UIText.TEXT_TOKENS_PER_SECOND})` : "";
        }

        this._setText(this.elements.elapsedTime, elapsed);
        this._setText(this.elements.tokenCountText, number);
        this._setText(this.elements.tokensSpeed, speed);
    }

    /** Summed numbers of the running SubAgents, or null when none runs; the names are not repeated, the header shows them. */
    _subAgentTokenText(subAgentTokens) {
        const entries = Object.values(subAgentTokens || {}).filter(Boolean);
        if (entries.length === 0) return null;

        const tokens = entries.reduce((sum, entry) => sum + (Number(entry.tokens) || 0), 0);
        const speed = entries.reduce((sum, entry) => sum + (Number(entry.speed) || 0), 0);

        return {
            number: tokens > 0 ? `${tokens} ${UIText.TEXT_TOKENS}` : "",
            speed: speed > 0 ? `(${formatSpeed(speed)} ${UIText.TEXT_TOKENS_PER_SECOND})` : ""
        };
    }

    /** Writes text only when it actually differs, so a repeated event does not touch the DOM. */
    _setText(element, text) {
        if (!element) return;
        if (element.textContent === text) return;
        element.textContent = text;
    }

    _updateStatusText(appState, prevAppState) {
        if (prevAppState && appState.status === prevAppState.status && appState.error === prevAppState.error
            && appState.stoppedByUser === prevAppState.stoppedByUser) return;
        if (!this.elements.statusText) return;

        const status = appState.status;
        this.elements.statusText.classList.remove('error', 'offline');
        switch (status) {
            case AppStatus.ERROR:
                if (appState.stoppedByUser) {
                    this.elements.statusText.textContent = UIText.STATUS_STOPPED;
                } else {
                    this.elements.statusText.textContent = UIText.STATUS_ERROR;
                    this.elements.statusText.classList.add('error');
                }
                break;
            case AppStatus.OFFLINE:
                {
                    const label = UIText[`TEXT_NOT_READY`] || UIText.STATUS_UNKNOWN;
                    this.elements.statusText.textContent = label;
                    if (appState.error) {
                        this.elements.statusText.textContent += " | " + appState.error;
                        this.elements.statusText.classList.add('error');
                    } else {
                        this.elements.statusText.classList.add('offline');
                    }

                }
                break;
            case AppStatus.INITIALIZING:
            case AppStatus.CONNECTING:
                this.elements.statusText.classList.add('offline');
                this.elements.statusText.textContent = UIText[`TEXT_NOT_READY`] || UIText.STATUS_UNKNOWN;
                break;
            case AppStatus.CLEARING:
                this.elements.statusText.textContent = UIText.STATUS_CLEARING;
                break;
            default: {
                const label = UIText[`STATUS_${status}`] || UIText.STATUS_UNKNOWN;
                if (label !== this.elements.statusText.textContent) {
                    this.elements.statusText.textContent = label;
                }
            }
        }

        toolbarComponent.setTipText(
            this.elements.statusText,
            this.elements.statusText.classList.contains('error')
                ? (appState.error || this.elements.statusText.textContent)
                : '');
    }

    /**
     * Renders the rate-limit banner.
     */
    _updateRateLimitWait(appState, prevAppState) {
        const wait = appState.rateLimitWait;
        if (prevAppState && wait === prevAppState.rateLimitWait) return;

        const el = this.elements.rateLimitStatus;
        if (!el) return;

        if (!wait) {
            el.textContent = '';
            el.classList.remove('visible');
            return;
        }

        const seconds = Math.max(0, Math.round(Number(wait.delaySeconds) || 0));
        el.textContent = UIText.STATUS_RATE_LIMIT_WAIT
            .replace('{attempt}', String(wait.attempt))
            .replace('{max}', String(wait.maxAttempts))
            .replace('{seconds}', String(seconds));
        el.classList.add('visible');
    }

    _updateGeneratingAnimation(appState, prevAppState) {
        const isTerminalState = appSelectors.isTerminal(appState.status);
        if (prevAppState && isTerminalState === appSelectors.isTerminal(prevAppState.status)) return;

        if (this.elements.statusBar) {
            this.elements.statusBar.classList.toggle('generating', !isTerminalState);
        }
    }

    _onRetryClick = async (e) => {
        if (this.retryTimeout) clearTimeout(this.retryTimeout);
        const btn = e.currentTarget;
        btn.classList.add('retry-animate');
        this.retryTimeout = setTimeout(() => {
            if (btn) btn.classList.remove('retry-animate');
            this.retryTimeout = null;
        }, 500);
        await this.onRetry.emit();
    };

    _onConnectClick = async (e) => {
        if (this.connectTimeout) clearTimeout(this.connectTimeout);
        const btn = e.currentTarget;
        btn.classList.add('retry-animate');
        this.connectTimeout = setTimeout(() => {
            if (btn) btn.classList.remove('retry-animate');
            this.connectTimeout = null;
        }, 500);
        await this.onConnect.emit();
    };

    _onClearChatClick = async () => {
        await this.onClearChat.emit();
    }

    _attachEvents() {
        if (this.elements.retryBtn) {
            this.elements.retryBtn.addEventListener('click', this._onRetryClick);
        }
        if (this.elements.connectBtn) {
            this.elements.connectBtn.addEventListener('click', this._onConnectClick);
        }
        if (this.elements.clearChatBtn) {
            this.elements.clearChatBtn.addEventListener('click', this._onClearChatClick);
        }
    }

    _detachEvents() {
        if (this.elements.retryBtn) {
            this.elements.retryBtn.removeEventListener('click', this._onRetryClick);
        }
        if (this.elements.connectBtn) {
            this.elements.connectBtn.removeEventListener('click', this._onConnectClick);
        }
        if (this.elements.clearChatBtn) {
            this.elements.clearChatBtn.removeEventListener('click', this._onClearChatClick);
        }
    }

    setup() {
        this.reset();
        this.elements = this._getElements();
        this._attachEvents();
        this._attachTooltips();
        return this;
    }

    reset() {
        this._detachEvents();
        this._detachTooltips();
        if (this.retryTimeout) {
            clearTimeout(this.retryTimeout);
            this.retryTimeout = null;
        }
        if (this.connectTimeout) {
            clearTimeout(this.connectTimeout);
            this.connectTimeout = null;
        }
        if (this._elapsedTimer) {
            clearInterval(this._elapsedTimer);
            this._elapsedTimer = null;
        }
        this._elapsedStartedAt = 0;
        this.elements = {};
        this._providerName = null;
        this._currentAppState = null;
        this._settingsState = null;
        this._currentInstructionsState = null;
        this._lastSignature = null;
        this._projectInstructionsInfo = null;
        this._skillsInfo = null;
    }

    updateAppState(appState, prevAppState) {
        this._currentAppState = appState;
        this._updateConnectionStatus(appState, prevAppState);
        this._updateTokenCounter(appState, prevAppState);
        this._updateStatusText(appState, prevAppState);
        this._updateRateLimitWait(appState, prevAppState);
        this._updateGeneratingAnimation(appState, prevAppState);
    }

    updateProviderName(name) {
        if (this._providerName === name) return;
        this._providerName = name;

        if (this._currentAppState) {
            this._updateConnectionStatus(this._currentAppState, null);
        }
    }

    _getSelectedInstruction(instructionsState) {
        const instructions = instructionsState?.instructions;
        const selectedTabId = instructionsState?.selectedTabId;
        if (!Array.isArray(instructions) || !selectedTabId) return null;
        return instructions.find((tab) => tab && tab.enabled && tab.id == selectedTabId) || null;
    }

    _instructionSegment() {
        const tab = this._getSelectedInstruction(this._currentInstructionsState);
        return tab ? tab.displayName : null;
    }

    _toolsSegment() {
        const settings = this._settingsState;
        if (!settings || !settings.EnableAiTools) return null;
        return settings.EnableAiWriteTools ? UIText.STATUS_TOOLS_READ_WRITE : UIText.STATUS_TOOLS_READ;
    }

    /**
     * Subscribes the status bar labels to the shared popover tooltip owned by the toolbar, so they
     * render the same styled tooltip as the neighbouring token bar and model name.
     */
    _attachTooltips() {
        this._tipAnchors = [this.elements.connStatus, this.elements.statusText, this.elements.toolsModeStatus]
            .filter(Boolean);

        for (const anchor of this._tipAnchors) {
            toolbarComponent.registerTipAnchor(anchor);
        }
    }

    _detachTooltips() {
        for (const anchor of this._tipAnchors) {
            toolbarComponent.unregisterTipAnchor(anchor);
        }
        this._tipAnchors = [];
    }

    /**
     * Endpoint of the active provider. Recomputed from the live settings on every settings change,
     * so a new base URL is reflected even when the provider type itself did not change.
     */
    _providerTooltip() {
        const settings = this._settingsState;
        if (!settings || !settings.Provider) return '';

        return [
            UIText.STATUS_TOOLTIP_PROVIDER.replace('{provider}', settings.Provider),
            UIText.STATUS_TOOLTIP_BASE_URL.replace('{url}', settings.LmStudioBaseUrl ?? ''),
        ].join('\n');
    }

    _composeTooltip() {
        const lines = [];

        const tab = this._getSelectedInstruction(this._currentInstructionsState);
        lines.push(tab
            ? UIText.STATUS_TOOLTIP_INSTRUCTIONS
                .replace('{name}', tab.displayName)
                .replace('{temperature}', tab.temperature)
            : UIText.STATUS_TOOLTIP_INSTRUCTIONS_DISABLED);

        const projectInstructions = this._projectInstructionsLine();
        if (projectInstructions) lines.push(projectInstructions);

        const skills = this._skillsLines();
        if (skills.length > 0) lines.push(...skills);

        const tools = this._toolsSegment();
        if (tools === UIText.STATUS_TOOLS_READ_WRITE) {
            lines.push(UIText.STATUS_TOOLTIP_TOOLS_READ_WRITE);
        } else if (tools === UIText.STATUS_TOOLS_READ) {
            lines.push(UIText.STATUS_TOOLTIP_TOOLS_READ);
        } else {
            lines.push(UIText.STATUS_TOOLTIP_TOOLS_DISABLED);
        }

        lines.push(this._settingsState?.EnableSubAgents
            ? UIText.STATUS_TOOLTIP_SUBAGENTS_ENABLED
            : UIText.STATUS_TOOLTIP_SUBAGENTS_DISABLED);

        return lines.join('\n');
    }

    _renderToolsMode() {
        if (!this.elements.toolsModeStatus) return;

        const parts = [];
        const instruction = this._instructionSegment();
        if (instruction) parts.push(instruction);

        const tools = this._toolsSegment();
        if (tools) {
            parts.push(tools);
            if (this._settingsState && this._settingsState.EnableSubAgents) {
                parts.push(UIText.STATUS_SUBAGENTS);
            }
        }

        const signature = parts.join('\u0000');
        if (signature === this._lastSignature) return;
        this._lastSignature = signature;

        const container = this.elements.toolsModeStatus;
        container.textContent = '';

        parts.forEach((segment, index) => {
            if (index > 0) {
                const separator = document.createElement('span');
                separator.className = 'status-segment-separator';
                separator.setAttribute('aria-hidden', 'true');
                separator.textContent = UIText.STATUS_SEGMENT_SEPARATOR;
                container.appendChild(separator);
            }

            const segmentElement = document.createElement('span');
            segmentElement.className = 'status-segment';
            segmentElement.textContent = segment;
            container.appendChild(segmentElement);
        });

        toolbarComponent.setTipText(container, this._composeTooltip());
    }

    updateSettingsState(settingsState, prevSettingsState) {
        this._settingsState = settingsState;
        this._renderToolsMode();
        toolbarComponent.setTipText(this.elements.connStatus, this._providerTooltip());
    }

    updateInstructionsState(instructionsState, prevInstructionsState) {
        this._currentInstructionsState = instructionsState;
        this._renderToolsMode();
    }

    /** Project instructions info, shown as a line of the tools mode tip. */
    setProjectInstructions(info) {
        this._projectInstructionsInfo = info || null;

        // _renderToolsMode skips unchanged segments, so the tip is refreshed here.
        if (this.elements.toolsModeStatus) {
            toolbarComponent.setTipText(this.elements.toolsModeStatus, this._composeTooltip());
        }
    }

    /** Skills info, shown as lines of the tools mode tip next to the project instructions. */
    setSkillsInfo(info) {
        this._skillsInfo = info || null;

        if (this.elements.toolsModeStatus) {
            toolbarComponent.setTipText(this.elements.toolsModeStatus, this._composeTooltip());
        }
    }

    /** Tip lines of the skills setting: the list, the large ones and the skipped folders. */
    _skillsLines() {
        const info = this._skillsInfo;
        if (!info) return [];

        if (info.mode === 'off') return [UIText.STATUS_TOOLTIP_SKILLS_OFF];

        const skills = Array.isArray(info.skills) ? info.skills : [];
        if (skills.length === 0) return [UIText.STATUS_TOOLTIP_SKILLS_NONE];

        const lines = [UIText.STATUS_TOOLTIP_SKILLS
            .replace('{count}', String(skills.length))
            .replace('{names}', this._skillNames(skills))];

        for (const skill of skills.filter(s => s && s.large).slice(0, SKILL_LARGE_LINES)) {
            lines.push(UIText.STATUS_TOOLTIP_SKILLS_LARGE
                .replace('{name}', skill.name)
                .replace('{size}', String(Math.round((skill.size || 0) / 1000))));
        }

        const skipped = Array.isArray(info.skipped) ? info.skipped : [];
        if (skipped.length > 0) {
            lines.push(UIText.STATUS_TOOLTIP_SKILLS_SKIPPED.replace('{count}', String(skipped.length)));

            for (const item of skipped.slice(0, SKILL_SKIPPED_LINES)) {
                lines.push(UIText.STATUS_TOOLTIP_SKILLS_SKIPPED_ITEM
                    .replace('{name}', item.name || '?')
                    .replace('{reason}', item.reason || ''));
            }

            if (skipped.length > SKILL_SKIPPED_LINES) lines.push(UIText.STATUS_TOOLTIP_SKILLS_MORE);
        }

        return lines;
    }

    /** Names of the skills in one row; a long list would make the tip unreadable. */
    _skillNames(skills) {
        const names = skills.slice(0, SKILL_NAME_LIMIT).map(skill => skill.name + (skill.large ? ' (large)' : ''));
        if (skills.length > SKILL_NAME_LIMIT) names.push('…');

        return names.join(', ');
    }

    /** Tip line with the file name and its size, truncation or read error; null without a file. */
    _projectInstructionsLine() {
        const info = this._projectInstructionsInfo;
        if (!info || !info.fileName) return null;

        let detail;
        if (info.error) {
            detail = UIText.STATUS_TOOLTIP_PROJECT_INSTRUCTIONS_ERROR.replace('{error}', info.error);
        } else if (info.truncated) {
            detail = UIText.STATUS_TOOLTIP_PROJECT_INSTRUCTIONS_TRUNCATED
                .replace('{used}', String(info.used ?? 0))
                .replace('{size}', String(info.size ?? 0));
        } else {
            detail = UIText.STATUS_TOOLTIP_PROJECT_INSTRUCTIONS_SIZE.replace('{size}', String(info.size ?? 0));
        }

        return UIText.STATUS_TOOLTIP_PROJECT_INSTRUCTIONS
            .replace('{name}', info.fileName)
            .replace('{detail}', detail);
    }
}

const statusComponent = new StatusComponent();
export { statusComponent };