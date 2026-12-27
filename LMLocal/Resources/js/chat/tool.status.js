import { RunCommandToolName, UIText } from '@app/constants/app.globals.js';

/**
 * Shared tool-status DOM helpers for AI message views.
 */
export function startTooling(toolContainer, callId, message) {
    const toolDiv = document.createElement('div');
    toolDiv.className = 'tool-status';
    toolDiv.setAttribute('data-tool-call-id', callId);

    const header = document.createElement('span');
    header.className = 'tool-status-message';
    header.textContent = message || 'Tooling started.';
    toolDiv.appendChild(header);

    const stepSpan = document.createElement('span');
    stepSpan.className = 'tool-status-step';
    stepSpan.style.opacity = '0.85';
    stepSpan.textContent = '';
    header.appendChild(stepSpan);

    toolDiv._stepSpan = stepSpan;
    toolDiv.setAttribute('data-step', '');
    toolDiv.setAttribute('data-message', '');
    toolContainer.appendChild(toolDiv);
}

/** Shows tool progress as `Step N: <message>`, with `<category> · ` before the message when `options.category` is set; another event of the same step (e.g. `done`) is appended as ` · <message>`. */
export function stepTooling(toolContainer, callId, step, message, options = {}) {
    if (!callId || !toolContainer) return;
    const toolDiv = toolContainer.querySelector(`[data-tool-call-id="${callId}"]`);
    if (!toolDiv) return;
    if (toolDiv.classList.contains('tool-status-error') || toolDiv.classList.contains('tool-status-completed')) {
        return;
    }

    const stepSpan = toolDiv._stepSpan;
    if (!stepSpan) return;

    const text = message || '';
    const category = typeof options.category === 'string' ? options.category : '';

    const hasStep = typeof step === 'number' && !Number.isNaN(step);
    const sameStep = hasStep && toolDiv.getAttribute('data-step') === String(step);

    if (sameStep) {
        if (toolDiv.getAttribute('data-message') === text) return;
        stepSpan.textContent += ` · ${text}`;
    } else {
        stepSpan.textContent = ' ' + (hasStep ? `Step ${step}: ` : '') + (category ? `${category} · ` : '') + text;
    }

    if (hasStep) toolDiv.setAttribute('data-step', String(step));
    toolDiv.setAttribute('data-message', text);
}

export function finishTooling(toolContainer, callId, withError, message) {
    if (!toolContainer) return;
    const toolDiv = toolContainer.querySelector(`[data-tool-call-id="${callId}"]`);
    if (!toolDiv) return;
    toolDiv.className = withError ? 'tool-status-error' : 'tool-status-completed';

    const stepSpan = toolDiv._stepSpan;
    if (stepSpan) {
        stepSpan.textContent = ' ' + (message || 'Tooling stopped.');
        stepSpan.style.opacity = '1';
    }
}

export const TOOL_CODE_TOGGLE_SELECTOR = '.tool-code-toggle';

/** Adds an arrow to the status line of a call that opens the code it runs in a hidden block under the line; a command is plain text and everything else is highlighted as C#. Returns false when the call has no status line. */
export function showToolCode(toolContainer, callId, code, toolName = '') {
    if (!toolContainer || !callId || typeof code !== 'string') return false;
    const toolDiv = toolContainer.querySelector(`[data-tool-call-id="${callId}"]`);
    if (!toolDiv) return false;

    toolContainer.querySelector(`.tool-code[data-tool-code-id="${callId}"]`)?.remove();
    toolDiv.querySelector('.tool-code-toggle')?.remove();

    const block = document.createElement('div');
    block.className = 'tool-code';
    block.setAttribute('data-tool-code-id', callId);
    block.hidden = true;

    const pre = document.createElement('pre');
    const codeElement = document.createElement('code');
    codeElement.className = toolName === RunCommandToolName ? 'language-text' : 'language-csharp';
    codeElement.textContent = code;
    pre.appendChild(codeElement);
    block.appendChild(pre);

    const toggle = document.createElement('button');
    toggle.type = 'button';
    toggle.className = 'tool-code-toggle';
    toggle.textContent = '▸';
    toggle.title = UIText.TOOL_CODE_SHOW;
    toggle.setAttribute('aria-expanded', 'false');

    toolDiv.appendChild(toggle);
    toolDiv.after(block);
    return true;
}

/**
 * Opens or closes the code block of the arrow's call; C# is highlighted when first opened.
 */
export function toggleToolCode(toggle, highlightWorkerClient) {
    const toolDiv = toggle?.closest('[data-tool-call-id]');
    const callId = toolDiv?.getAttribute('data-tool-call-id');
    const block = callId ? toolDiv.parentElement?.querySelector(`.tool-code[data-tool-code-id="${callId}"]`) : null;
    if (!block) return;

    block.hidden = !block.hidden;
    toggle.textContent = block.hidden ? '▸' : '▾';
    toggle.title = block.hidden ? UIText.TOOL_CODE_SHOW : UIText.TOOL_CODE_HIDE;
    toggle.setAttribute('aria-expanded', String(!block.hidden));
    if (block.hidden || block.dataset.highlighted) return;
    block.dataset.highlighted = 'true';
    if (!block.querySelector('.language-csharp')) return;
    highlightWorkerClient?.highlightContainer(block)?.catch(err => console.warn('Tool code highlighting failed.', err));
}

/**
 * Closes every tool that is still running.
 */
export function stopRunningTools(toolContainer, message) {
    if (!toolContainer) return;

    toolContainer.querySelectorAll('.tool-status').forEach(toolDiv => {
        toolDiv.className = 'tool-status-stopped';
        const stepSpan = toolDiv._stepSpan;
        if (stepSpan) {
            stepSpan.textContent = ' ' + (message || 'Stopped.');
            stepSpan.style.opacity = '1';
        }
    });

    toolContainer.querySelectorAll('.tool-group-status:not(.tool-group-status-completed)').forEach(groupDiv => {
        groupDiv.classList.add('tool-group-status-stopped');
        const header = groupDiv.querySelector('.tool-group-status-message');
        if (header && !header.textContent.endsWith('(stopped)')) {
            header.textContent += ' (stopped)';
        }
    });
}

/**
 * Renders/updates the "N/M done" header for a parallel SubAgent fan-out group.
 */
export function updateToolGroup(toolContainer, groupId, completed, total) {
    if (!toolContainer || !groupId) return;

    let groupDiv = toolContainer.querySelector(`[data-tool-group-id="${groupId}"]`);
    if (!groupDiv) {
        groupDiv = document.createElement('div');
        groupDiv.className = 'tool-group-status';
        groupDiv.setAttribute('data-tool-group-id', groupId);

        const header = document.createElement('span');
        header.className = 'tool-group-status-message';
        groupDiv.appendChild(header);

        toolContainer.insertBefore(groupDiv, toolContainer.firstChild);
    }

    const totalCount = typeof total === 'number' ? total : 0;
    const doneCount = typeof completed === 'number' ? completed : 0;
    const isComplete = totalCount > 0 && doneCount >= totalCount;

    const header = groupDiv.querySelector('.tool-group-status-message');
    if (header) {
        header.textContent = totalCount > 0
            ? `Parallel agents: ${Math.min(doneCount, totalCount)}/${totalCount} done`
            : 'Parallel agents';
    }

    groupDiv.classList.toggle('tool-group-status-completed', isComplete);
}
