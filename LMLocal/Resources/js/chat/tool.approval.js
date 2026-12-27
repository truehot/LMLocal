import { RunCommandToolName, UIText } from '@app/constants/app.globals.js';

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

/** Tooltips that differ for a script: its permissions belong to the C# Scripts settings, not to the MCP configuration. */
const SCRIPT_TOOLTIPS = Object.freeze({
    [ToolApprovalDecision.SESSION]: UIText.TOOL_APPROVAL_SCRIPT_SESSION_TOOLTIP,
    [ToolApprovalDecision.ALWAYS]: UIText.TOOL_APPROVAL_SCRIPT_ALWAYS_TOOLTIP
});

/** Tooltips of the buttons a command card offers: a session permission covers one command in one folder. */
const COMMAND_TOOLTIPS = Object.freeze({
    [ToolApprovalDecision.ONCE]: UIText.TOOL_APPROVAL_COMMAND_ONCE_TOOLTIP,
    [ToolApprovalDecision.SESSION]: UIText.TOOL_APPROVAL_COMMAND_SESSION_TOOLTIP,
    [ToolApprovalDecision.DENY]: UIText.TOOL_APPROVAL_COMMAND_DENY_TOOLTIP
});

const BUTTONS = [
    { decision: ToolApprovalDecision.ONCE, label: UIText.TOOL_APPROVAL_ONCE, title: UIText.TOOL_APPROVAL_ONCE_TOOLTIP },
    { decision: ToolApprovalDecision.SESSION, label: UIText.TOOL_APPROVAL_SESSION, title: UIText.TOOL_APPROVAL_SESSION_TOOLTIP },
    { decision: ToolApprovalDecision.ALWAYS, label: UIText.TOOL_APPROVAL_ALWAYS, title: UIText.TOOL_APPROVAL_ALWAYS_TOOLTIP },
    { decision: ToolApprovalDecision.DENY, label: UIText.TOOL_APPROVAL_DENY, title: UIText.TOOL_APPROVAL_DENY_TOOLTIP }
];

/** Builds the approval card of a tool call (MCP arguments, script code, or command line with folder and note) and its answer buttons; a card of a call with exact arguments offers no permanent permission. Returns null without a call id. */
export function createToolApproval(approval) {
    const callId = approval?.CallId || '';
    if (!callId) return null;

    const card = document.createElement('div');
    card.className = 'tool-approval';
    card.setAttribute('data-tool-approval-id', callId);

    const title = document.createElement('div');
    title.className = 'tool-approval-title';
    const parsed = parseArguments(approval.ArgumentsJson);
    const isCommand = approval.ToolName === RunCommandToolName && Boolean(approval.Code);
    const isScript = !isCommand && Boolean(approval.Code);
    const isSaveOnly = isScript && parsed.action === 'save';
    title.textContent = isCommand
        ? UIText.TOOL_APPROVAL_COMMAND_TITLE
        : isScript
            ? (isSaveOnly ? UIText.TOOL_APPROVAL_SCRIPT_SAVE_TITLE : UIText.TOOL_APPROVAL_SCRIPT_TITLE)
            : UIText.TOOL_APPROVAL_TITLE
                .replace('{tool}', approval.ToolName || '')
                .replace('{server}', approval.ServerName || 'MCP');
    card.appendChild(title);

    if (isCommand) {
        const command = document.createElement('pre');
        command.className = 'tool-approval-args tool-approval-code tool-approval-command';
        command.textContent = approval.Code;
        card.appendChild(command);

        String(approval.CodeNote || '')
            .split('\n')
            .map(line => line.trim())
            .filter(Boolean)
            .forEach(line => {
                const note = document.createElement('div');
                note.className = 'tool-approval-code-note';
                note.textContent = line;
                card.appendChild(note);
            });
    } else if (isScript) {
        const code = document.createElement('pre');
        code.className = 'tool-approval-args tool-approval-code';
        code.textContent = approval.Code;
        card.appendChild(code);

        const details = formatCodeDetails(parsed);
        if (details) {
            const line = document.createElement('div');
            line.className = 'tool-approval-code-details';
            line.textContent = details;
            card.appendChild(line);
        }

        if (typeof approval.CodeNote === 'string' && approval.CodeNote) {
            const note = document.createElement('div');
            note.className = 'tool-approval-code-note';
            note.textContent = approval.CodeNote;
            card.appendChild(note);
        }
    } else {
        const args = document.createElement('pre');
        args.className = 'tool-approval-args';
        args.textContent = formatArguments(approval.ArgumentsJson);
        card.appendChild(args);
    }

    const actions = document.createElement('div');
    actions.className = 'tool-approval-actions';

    const buttons = approval.ExactCallOnly
        ? BUTTONS.filter(({ decision }) => decision !== ToolApprovalDecision.ALWAYS)
        : BUTTONS;

    buttons.forEach(({ decision, label, title: tooltip }) => {
        const button = document.createElement('button');
        button.type = 'button';
        button.className = decision === ToolApprovalDecision.DENY ? 'btn-secondary btn-small' : 'btn-primary btn-small';
        button.textContent = label;
        button.title = (isCommand && COMMAND_TOOLTIPS[decision]) || (isScript && SCRIPT_TOOLTIPS[decision]) || tooltip;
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

/** Parsed arguments of a call, or an empty object when they are not JSON. */
function parseArguments(argumentsJson) {
    try {
        return JSON.parse((argumentsJson || '').trim() || '{}') || {};
    } catch (err) {
        return {};
    }
}

/** "action: run   path: …   args: a, b" of a script call; empty when the call has nothing to show. */
function formatCodeDetails(parsed) {
    const action = typeof parsed.action === 'string' ? parsed.action : '';
    const path = typeof parsed.path === 'string' ? parsed.path : '';
    const parts = [];
    if (action) parts.push(`action: ${action}`);
    if (path) parts.push(`${action === 'run_and_save' || action === 'save' ? 'save to' : 'path'}: ${path}`);
    if (Array.isArray(parsed.args) && parsed.args.length) parts.push(`args: ${parsed.args.map(String).join(', ')}`);
    if (!action && typeof parsed.save_as === 'string' && parsed.save_as) parts.push(`save as: ${parsed.save_as}`);
    return parts.join('   ');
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
