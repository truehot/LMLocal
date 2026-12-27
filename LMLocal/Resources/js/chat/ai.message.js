import { formatTokenStats, formatSummaryStats } from '@app/lib/token.stats.js';
import { startTooling as startToolStatus, stepTooling as stepToolStatus, finishTooling as finishToolStatus, updateToolGroup as updateToolGroupStatus, showToolCode as showToolCodeBlock, stopRunningTools } from '@app/chat/tool.status.js';
import { createGenerationStopped } from '@app/chat/generation.stopped.js';
import { createToolApproval, removeToolApproval } from '@app/chat/tool.approval.js';

/**
 * Factory that creates a message DOM element, caches its internal blocks and returns an API to manipulate the message.
 */
export function createAiMessage(container, highlightWorkerClient, currentPipeline, iterating = false) {

    const thoughtHtml = `<div class="thought-container" style="display: none;" data-element="thought-container">
        <div class="reasoning-header">
            <div class="reasoning-title">Thoughts
                <div class="loading-indicator" data-element="thought-loader">
                    <div class="dot"></div><div class="dot"></div><div class="dot"></div>
                </div>
            </div>
            <button class="toggle-thought-btn"></button>
        </div>
        <div class="thought-content" data-element="thought-content"></div>
    </div>`;
    const toolHtml = `<div class="ai-tool-container" data-element="ai-tool-container"></div>`;
    const respHtml = `<div class="ai-response-container" style="display: none;" data-element="response-container"></div>`;

    const html = `<div>
        <div class="loading-indicator" data-element="loading-indicator"><div class="dot"></div><div class="dot"></div><div class="dot"></div></div>
        ${thoughtHtml}
        ${respHtml}
        ${toolHtml}
        </div>`;

    let element;
    let root;

    if (iterating) {
        root = container.lastElementChild;
        root.insertAdjacentHTML('beforeend', html);
        element = root.lastElementChild;
    } else {
        element = document.createElement('div');
        element.className = 'message ai-message';
        element.innerHTML = html;
        container.appendChild(element);
        root = element;
    }

    let elements = {
        loadingIndicator: element.querySelector('[data-element="loading-indicator"]'),
        thoughtContainer: element.querySelector('[data-element="thought-container"]'),
        thoughtContent: element.querySelector('[data-element="thought-content"]'),
        responseContainer: element.querySelector('[data-element="response-container"]'),
        toolContainer: element.querySelector('[data-element="ai-tool-container"]'),
        thoughtLoader: element.querySelector('[data-element="thought-loader"]'),
    };

    let isStreaming = false;

    function stopLoadingIndicator() {
        if (elements.loadingIndicator) elements.loadingIndicator.remove();
        elements.loadingIndicator = null;
    }

    function stopThoughts() {
        if (elements.thoughtContainer) elements.thoughtContainer.classList.remove('is-thinking');
        if (elements.thoughtLoader) elements.thoughtLoader.style.display = 'none';
    }

    function resetState() {
        elements = null;
        isStreaming = false;
    }

    const api = {
        isCollapsible: false,
        root,

        stopLoadingIndicator: () => {
            stopLoadingIndicator();
        },

        updateThought: (text) => {
            stopLoadingIndicator();
            if (elements.thoughtContent) elements.thoughtContent.textContent = text;
            if (elements.thoughtContainer) {
                elements.thoughtContainer.style.display = 'block';
                elements.thoughtContainer.classList.add('is-thinking');
            }
        },

        stopThoughts: () => {
            stopThoughts();
        },

        startStreaming: (text) => {
            stopLoadingIndicator();
            if (elements.responseContainer) {
                elements.responseContainer.classList.add('is-generating');
                elements.responseContainer.style.display = 'block';
                if (!isStreaming) {
                    currentPipeline.attach(elements.responseContainer);
                }
            }
            isStreaming = true;
        },

        updateStreaming: (text) => {
            if (!isStreaming) api.startStreaming(text);
            currentPipeline.write(text);
        },

        finishStreaming: () => {
            const responseContainer = elements?.responseContainer;
            const pipeline = currentPipeline;
            return new Promise((resolve) => {
                pipeline.onEnd(async () => {
                    element?.classList.add('completed');
                    try {
                        await highlightWorkerClient.highlightContainer(responseContainer);
                    } catch (err) {
                        console.error('Highlighting failed', err);
                    }

                    if (responseContainer?.isConnected) {
                        responseContainer.classList.remove('is-generating');
                    }

                    resolve();
                });

                const wasActive = pipeline.end();
                if (!wasActive) {
                    resolve();
                }
            });
        },

        startTooling: (callId, message) => {
            stopLoadingIndicator();
            startToolStatus(elements.toolContainer, callId, message);
        },

        stepTooling: (callId, step, message) => {
            stepToolStatus(elements.toolContainer, callId, step, message);
        },

        finishTooling: (callId, withError, message) => {
            removeToolApproval(elements.toolContainer, callId);
            finishToolStatus(elements.toolContainer, callId, withError, message);
        },

        /** Flat mode has no group to hide the call, so the card sits under the status line of the call itself. */
        showToolApproval: (approval) => {
            const callId = approval?.CallId || '';
            const toolDiv = callId ? elements.toolContainer?.querySelector(`[data-tool-call-id="${callId}"]`) : null;
            const card = toolDiv ? createToolApproval(approval) : null;
            if (!card) return false;

            removeToolApproval(elements.toolContainer, callId);
            // A sibling, not a child: the status line is an inline-flex row.
            const codeBlock = elements.toolContainer.querySelector(`.tool-code[data-tool-code-id="${callId}"]`);
            (codeBlock || toolDiv).after(card);
            return true;
        },

        showToolCode: (callId, code, toolName) => showToolCodeBlock(elements.toolContainer, callId, code, toolName),

        updateToolGroup: (groupId, completed, total) => {
            updateToolGroupStatus(elements.toolContainer, groupId, completed, total);
        },

        stopStreaming: (message, options = {}) => {
            if (isStreaming) {
                currentPipeline.abort();
                isStreaming = false;
            }
            stopLoadingIndicator();
            stopThoughts();
            removeToolApproval(elements.toolContainer);
            stopRunningTools(elements.toolContainer);
            if (elements.responseContainer) {
                elements.responseContainer.classList.remove('is-generating');
                elements.responseContainer.style.display = 'block';
                elements.responseContainer.appendChild(createGenerationStopped(message, options));
            }
            element.classList.add('stopped');
        },

        finalize: () => {
            stopLoadingIndicator();
            stopThoughts();
            if (isStreaming) {
                isStreaming = false;
                currentPipeline?.abort();
            }
        },

        showTokenStats: (stats) => {
            if (!elements?.responseContainer) return;
            if (elements.responseContainer.querySelector('.token-stats')) return;
            const div = document.createElement('div');
            div.className = 'token-stats';
            div.innerHTML = formatTokenStats(stats);
            elements.responseContainer.appendChild(div);
        },

        showSummaryStats: (stats) => {
            if (!elements?.responseContainer) return;
            if (elements.responseContainer.querySelector('.summary-stats')) return;
            const div = document.createElement('div');
            div.className = 'summary-stats';
            div.innerHTML = formatSummaryStats(stats);
            elements.responseContainer.appendChild(div);
        },

        clear: () => {
            stopLoadingIndicator();
            stopThoughts();
            if (isStreaming) {
                isStreaming = false;
                currentPipeline?.abort();
            }
            if (element) {
                element.replaceChildren();
                element.remove();
                element = null;
            }
            resetState();
            currentPipeline = null;
            container = null;
            highlightWorkerClient = null;
        },
    };

    return api;
}
