import { UIText } from '@app/constants/app.globals.js';

/** Answers of an approval card, as the host expects them. */
export const ToolApprovalDecision = Object.freeze({
    ONCE: 'once',
    SESSION: 'session',
    ALWAYS: 'always',
    DENY: 'deny'
});

/** Selector of the answer buttons; the chat controller handles their clicks. */
export const TOOL_APPROVAL_BUTTON_SELECTOR = '.tool-approval [data-decision]';

const CARD_SELECTOR = '.tool-approval';

const BUTTONS = [
    { decision: ToolApprovalDecision.ONCE, label: UIText.TOOL_APPROVAL_ONCE, title: UIText.TOOL_APPROVAL_ONCE_TOOLTIP },
    { decision: ToolApprovalDecision.SESSION, label: UIText.TOOL_APPROVAL_SESSION, title: UIText.TOOL_APPROVAL_SESSION_TOOLTIP },
    { decision: ToolApprovalDecision.ALWAYS, label: UIText.TOOL_APPROVAL_ALWAYS, title: UIText.TOOL_APPROVAL_ALWAYS_TOOLTIP },
    { decision: ToolApprovalDecision.DENY, label: UIText.TOOL_APPROVAL_DENY, title: UIText.TOOL_APPROVAL_DENY_TOOLTIP }
];

/**
 * Builds the approval card of an MCP tool call: which server and tool asks, with which arguments, and the answer buttons.
 * Returns null without a call id.
 */
export function createToolApproval(approval) {
    const callId = approval?.CallId || '';
    if (!callId) return null;

    const card = document.createElement('div');
    card.className = 'tool-approval';
    card.setAttribute('data-tool-approval-id', callId);

    const title = document.createElement('div');
    title.className = 'tool-approval-title';
    title.textContent = UIText.TOOL_APPROVAL_TITLE
        .replace('{tool}', approval.ToolName || '')
        .replace('{server}', approval.ServerName || 'MCP');
    card.appendChild(title);

    const args = document.createElement('pre');
    args.className = 'tool-approval-args';
    args.textContent = formatArguments(approval.ArgumentsJson);
    card.appendChild(args);

    const actions = document.createElement('div');
    actions.className = 'tool-approval-actions';

    BUTTONS.forEach(({ decision, label, title: tooltip }) => {
        const button = document.createElement('button');
        button.type = 'button';
        button.className = decision === ToolApprovalDecision.DENY ? 'btn-secondary btn-small' : 'btn-primary btn-small';
        button.textContent = label;
        button.title = tooltip;
        button.setAttribute('data-decision', decision);
        actions.appendChild(button);
    });

    const status = document.createElement('span');
    status.className = 'tool-approval-status';
    actions.appendChild(status);

    card.appendChild(actions);
    return card;
}

/** Call id of the card a button belongs to, or an empty string. */
export function getToolApprovalCallId(card) {
    return card?.getAttribute('data-tool-approval-id') || '';
}

/** Card that holds an answer button. */
export function getToolApprovalCard(button) {
    return button?.closest(CARD_SELECTOR) || null;
}

/**
 * Locks the card while its answer is on the way, or unlocks it with a status text so a
 * failed answer can be given again.
 */
export function setToolApprovalPending(card, pending, statusText = '') {
    if (!card) return;

    if (pending) card.dataset.answered = 'true';
    else delete card.dataset.answered;

    card.querySelectorAll('[data-decision]').forEach(button => { button.disabled = pending; });

    const status = card.querySelector('.tool-approval-status');
    if (status) status.textContent = statusText;
}

/** Marks a card whose call no longer waits: the buttons stay disabled and the status says why. */
export function closeToolApproval(card, statusText) {
    if (!card) return;

    card.dataset.answered = 'true';
    card.querySelectorAll('[data-decision]').forEach(button => { button.disabled = true; });

    const status = card.querySelector('.tool-approval-status');
    if (status) status.textContent = statusText || '';
}

/** True while the card waits for its answer to reach the host. */
export function isToolApprovalPending(card) {
    return card?.dataset.answered === 'true';
}

/** Drops the card of the call from the host element, or every card when no call id is given. */
export function removeToolApproval(host, callId) {
    if (!host) return;

    host.querySelectorAll(CARD_SELECTOR).forEach(card => {
        if (!callId || getToolApprovalCallId(card) === callId) card.remove();
    });
}

/** Arguments for display: pretty-printed JSON when it parses, the raw text otherwise; never empty. */
function formatArguments(argumentsJson) {
    const text = (argumentsJson || '').trim();
    if (!text) return UIText.TOOL_APPROVAL_NO_ARGUMENTS;

    try {
        return JSON.stringify(JSON.parse(text), null, 2);
    } catch (err) {
        return text;
    }
}
