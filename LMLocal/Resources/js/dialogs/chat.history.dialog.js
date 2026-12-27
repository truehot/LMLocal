import { createCallback } from '@app/lib/callback.js';
import { AsyncGuard } from '@app/lib/async.guard.js';
import { escapeHtml } from '@app/lib/escape.js';

/** Request value that makes the backend read the folder of the solution open in Visual Studio, which the page does not know. */
const CURRENT_SOLUTION = '*';

/** Request value and select value of "All workspaces": every solution folder is read. */
const ALL_SOLUTIONS = '';

export class ChatHistoryDialog {
    constructor() {
        this.sessions = [];
        this.solutions = [];
        this.currentSolution = null;
        this.selectedSolutionKey = CURRENT_SOLUTION;
        this.filterText = '';
        this.sortAsc = false;
        this.isLoading = false;
        this._guard = new AsyncGuard();
        this.el = null;

        this.onLoadSessions = createCallback();
        this.onLoadSession = createCallback();

        this._onRefreshClick = null;
        this._onCloseClick = null;
        this._onFilterInput = null;
        this._onSolutionChange = null;
        this._onSortClick = null;
        this._onSessionClick = null;
    }

    _getElements() {
        const dialog = document.getElementById('chat-history-dialog');
        if (!dialog) return {};

        return {
            dialog,
            container: dialog.querySelector('#chat-history-container'),
            refreshBtn: dialog.querySelector('#chat-history-refresh-btn'),
            solutionSelect: dialog.querySelector('#chat-history-solution-select'),
            filterInput: dialog.querySelector('#chat-history-filter-input'),
            sortBtn: dialog.querySelector('#chat-history-sort-btn'),
            closeBtn: dialog.querySelector('#chat-history-close'),
        };
    }

    /**
     * Loads the session cards of the selected folder; the solutions of the selection are read only when withSolutions is set, because a change of the folder keeps the selection the dialog already shows.
     */
    async _loadSessions(showLoadingState = true, withSolutions = true) {
        const generation = this._guard.start();
        this.isLoading = true;
        try {
            if (showLoadingState) this._showLoadingState();
            const result = await this.onLoadSessions.emitResult(this.selectedSolutionKey, withSolutions);
            if (!this._guard.isCurrent(generation)) return;
            if (!result?.success) {
                this._showErrorState(result?.error?.message || 'Failed to load chat history');
                return;
            }

            const data = result.data ?? result;
            this.sessions = Array.isArray(data?.sessions) ? data.sessions : [];

            if (withSolutions) {
                this.currentSolution = data?.currentSolution ?? null;
                this.solutions = Array.isArray(data?.solutions) ? data.solutions : [];

                if (this.selectedSolutionKey === CURRENT_SOLUTION) {
                    this.selectedSolutionKey = this.currentSolution ? this.currentSolution.key : ALL_SOLUTIONS;
                }

                this._renderSolutionSelect();
            }

            this._renderSessions();
        } catch (error) {
            console.error('Failed to load chat history:', error);
            if (this._guard.isCurrent(generation)) {
                this._showErrorState(`Failed to load chat history: ${error.message}`);
            }
        } finally {
            if (this.el) {
                this.isLoading = false;
            }
        }
    }

    _showLoadingState() {
        if (this.el.container) {
            this.el.container.innerHTML = `
                <div class="loading-placeholder">
                    <div class="spinner"></div>
                    <span>Loading chat history...</span>
                </div>
            `;
        }
    }

    _showErrorState(errorMessage) {
        if (this.el.container) {
            this.el.container.innerHTML = `
                <div class="error-placeholder">
                    <span style="color: var(--danger-color); padding: 20px;">Error: ${escapeHtml(errorMessage)}</span>
                </div>
            `;
        }
    }

    _showEmptyState() {
        if (!this.el.container) return;
        const isFiltering = this.filterText.length > 0;
        const solution = this._selectedSolution();
        const message = isFiltering
            ? `No sessions match "<strong>${escapeHtml(this.filterText)}</strong>"`
            : solution
                ? `No sessions for <strong>${escapeHtml(solution.name || solution.key)}</strong> yet.`
                : 'No chat history available at the moment.';

        this.el.container.innerHTML = `
            <div class="empty-placeholder">
                <svg width="48" height="48" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1" stroke-linecap="round" stroke-linejoin="round">
                    <circle cx="11" cy="11" r="8"></circle>
                    <line x1="21" y1="21" x2="16.65" y2="16.65"></line>
                </svg>
                <span>${message}</span>
            </div>
        `;
    }

    /**
     * Solution selection above the list: the open solution, then every solution, then the other solutions that have sessions, by name.
     */
    _renderSolutionSelect() {
        if (!this.el?.solutionSelect) return;

        const currentKey = this.currentSolution?.key || null;
        const options = [];

        if (currentKey) {
            options.push(this._renderSolutionOption(currentKey, `${this.currentSolution.name || currentKey} (current)`, this.currentSolution.path));
        }

        options.push(this._renderSolutionOption(ALL_SOLUTIONS, 'All workspaces', ''));

        this.solutions
            .filter(solution => solution?.key && solution.key !== currentKey)
            .sort((left, right) => String(left.name || '').localeCompare(String(right.name || '')))
            .forEach(solution => options.push(this._renderSolutionOption(solution.key, solution.name || solution.key, solution.path)));

        this.el.solutionSelect.innerHTML = options.join('');
        this.el.solutionSelect.value = this.selectedSolutionKey;
        this.el.solutionSelect.title = this._selectedSolution()?.path || '';
    }

    _renderSolutionOption(value, label, path) {
        const title = path ? ` title="${escapeHtml(path)}"` : '';

        return `<option value="${escapeHtml(value)}"${title}>${escapeHtml(label)}</option>`;
    }

    /** Listing of the selected solution: the open one, one of the solutions that have sessions, or null for all of them. */
    _selectedSolution() {
        if (!this.selectedSolutionKey) return null;
        if (this.currentSolution?.key === this.selectedSolutionKey) return this.currentSolution;

        return this.solutions.find(solution => solution?.key === this.selectedSolutionKey) || null;
    }

    _renderSessions() {
        if (!this.el.container) return;

        const filter = this.filterText;

        let displayList = this.sessions.filter(session => {
            const promptMatch = (session.prompt || '').toLowerCase().includes(filter);

            const modelMatch = (session.models || []).some(model =>
                typeof model === 'string' && model.toLowerCase().includes(filter));

            const solutionMatch = [session.solution?.name, session.solution?.path].some(value =>
                typeof value === 'string' && value.toLowerCase().includes(filter));

            return promptMatch || modelMatch || solutionMatch;
        });

        if (displayList.length === 0) {
            this._showEmptyState();
            return;
        }

        displayList.sort((a, b) => {
            const timeA = a.timestamp || '';
            const timeB = b.timestamp || '';
            return this.sortAsc ? timeA.localeCompare(timeB) : timeB.localeCompare(timeA);
        });

        const sessionsHtml = displayList.map(session => {
            const prompt = escapeHtml(session.prompt || '(empty prompt)');
            const timestamp = this._formatTimestamp(session.timestamp);
            const count = session.messageCount || 0;
            const stepLabel = count === 1 ? 'step' : 'steps';
            const sessionId = escapeHtml(session.sessionId);
            const models = this._renderModelsBadge(session.models);
            const solution = this._renderSolutionBadge(session.solution);

            return `
                <div class="chat-history-card" data-session-id="${sessionId}">
                    <div class="chat-history-card-body">
                        <div class="chat-history-prompt">${prompt}</div>
                        <div class="chat-history-meta">
                            <span class="chat-history-time">${timestamp}</span>
                            <span class="chat-history-count">${count} ${stepLabel}</span>
                            ${models}${solution}
                        </div>
                    </div>
                    <button class="btn-small btn-secondary chat-history-load" type="button">Load</button>
                </div>
            `;
        }).join('');

        this.el.container.innerHTML = sessionsHtml;
    }

    /**
     * Renders the model badge of a session card; empty string when the log carries no model information.
     * Long ids are clipped by CSS, the full list stays in the tooltip.
     */
    _renderModelsBadge(models) {
        const list = Array.isArray(models) ? models.filter(model => typeof model === 'string' && model.length > 0) : [];
        if (list.length === 0) return '';

        const fullList = escapeHtml(list.join(', '));
        const label = list.length > 1 ? `${list[0]} +${list.length - 1}` : list[0];

        return `<span class="chat-history-model" title="${fullList}">${escapeHtml(label)}</span>`;
    }

    /** Solution badge of a session card: the solution of its first line, the path in the tooltip; empty when none. */
    _renderSolutionBadge(solution) {
        if (!solution || typeof solution.name !== 'string' || solution.name.length === 0) return '';

        const fullPath = escapeHtml(solution.path || solution.name);

        return `<span class="chat-history-solution" title="${fullPath}">${escapeHtml(solution.name)}</span>`;
    }

    _formatTimestamp(timestamp) {
        if (!timestamp) return '';
        const date = new Date(timestamp);
        if (isNaN(date.getTime())) return escapeHtml(timestamp);
        return date.toLocaleString();
    }

    async _loadSession(sessionId) {
        try {
            const result = await this.onLoadSession.emitResult(sessionId);
            if (result?.success === false) {
                const errorMessage = result?.error?.message || result?.error || 'Failed to load session';
                this._showErrorState(errorMessage);
                return;
            }
            this.el.dialog.close();
        } catch (error) {
            console.error('Session load failed:', error);
            this._showErrorState(`Session load failed: ${error.message}`);
        }
    }

    _attachEvents() {
        this._onRefreshClick = (e) => {
            e.stopPropagation();
            const refreshBtn = this.el.refreshBtn;
            refreshBtn.classList.add('spinning');
            this._loadSessions(false, true).finally(() => {
                refreshBtn.classList.remove('spinning');
            });
        };
        this._onCloseClick = () => {
            this.el.dialog.close();
        };
        this._onFilterInput = (e) => {
            this.filterText = e.target.value.toLowerCase();
            this._renderSessions();
        };
        this._onSolutionChange = async () => {
            this.selectedSolutionKey = this.el.solutionSelect.value;
            this.el.solutionSelect.title = this._selectedSolution()?.path || '';
            await this._loadSessions(true, false);
        };
        this._onSortClick = () => {
            this.sortAsc = !this.sortAsc;
            this._renderSessions();
        };
        this._onSessionClick = async (e) => {
            const card = e.target.closest('.chat-history-card');
            if (!card) return;
            e.stopPropagation();

            if (!e.target.closest('.chat-history-load')) return;

            const sessionId = card.dataset.sessionId;
            if (sessionId) await this._loadSession(sessionId);
        };

        this.el.solutionSelect.addEventListener('change', this._onSolutionChange);
        this.el.filterInput.addEventListener('input', this._onFilterInput);
        this.el.sortBtn.addEventListener('click', this._onSortClick);
        this.el.refreshBtn.addEventListener('click', this._onRefreshClick);
        this.el.closeBtn.addEventListener('click', this._onCloseClick);
        this.el.container.addEventListener('click', this._onSessionClick);
    }

    _detachEvents() {
        this.el.solutionSelect.removeEventListener('change', this._onSolutionChange);
        this.el.filterInput.removeEventListener('input', this._onFilterInput);
        this.el.sortBtn.removeEventListener('click', this._onSortClick);
        this.el.refreshBtn.removeEventListener('click', this._onRefreshClick);
        this.el.closeBtn.removeEventListener('click', this._onCloseClick);
        this.el.container.removeEventListener('click', this._onSessionClick);
        this._onRefreshClick = null;
        this._onCloseClick = null;
        this._onFilterInput = null;
        this._onSolutionChange = null;
        this._onSortClick = null;
        this._onSessionClick = null;
    }

    /**
     * Opens the dialog and resolves when it closes; the close listener is attached before the first load, so closing while the list loads still ends the promise and drops the handlers.
     */
    async show() {
        if (this.el?.dialog?.open) {
            this.el.dialog.close();
        }

        this.el = this._getElements();
        this.filterText = '';
        this.sortAsc = false;
        this.selectedSolutionKey = CURRENT_SOLUTION;
        this.currentSolution = null;
        this.solutions = [];
        this._guard.invalidate();

        if (!this.el.dialog) throw new Error('Dialog #chat-history-dialog not found');

        this.el.filterInput.value = '';

        const closed = new Promise((resolve) => {
            const onClose = () => {
                try {
                    this._detachEvents();
                    this.onLoadSessions.off();
                    this.onLoadSession.off();
                    resolve(null);
                } catch (err) {
                    console.error('Error during dialog close cleanup:', err);
                    resolve(null);
                } finally {
                    this.el?.dialog?.removeEventListener('close', onClose);
                    this._guard.invalidate();
                    this.el = null;
                }
            };

            this.el.dialog.addEventListener('close', onClose);
        });

        this._attachEvents();

        this.el.dialog.showModal();

        this._loadSessions();

        return closed;
    }
}
