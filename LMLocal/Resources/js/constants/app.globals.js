"use strict";

/**
 * Values of ExecutePromptRequest.replaceLast. Must match LMLocal.Core.Models.ReplaceLastModes.
 */
export const ReplaceLastMode = Object.freeze({
    Answer: 'answer',     // regenerate: keep the last prompt, ask it again
    Exchange: 'exchange'  // edit: the new prompt replaces the last prompt and its answer
});

/**
 * Values of AppSettings.ChangesPanelMode. Must match LMLocal.Core.Models.ChangesPanelModes.
 */
export const ChangesPanelModes = Object.freeze({
    Panel: 'panel',   // the panel is shown in the chat whenever there are changed files
    Button: 'button', // a button under the last answer opens the panel
    Hidden: 'hidden'  // only the menu opens the panel
});

/**
 * Values of AppSettings.KeepChangesMode. Must match LMLocal.Core.Models.KeepChangesModes.
 */
export const KeepChangesModes = Object.freeze({
    Accepted: 'accepted',
    LastRequest: 'last-request'
});

/**
 * Values of AppSettings.ReplacedAnswerMode. Must match LMLocal.Core.Models.ReplacedAnswerModes.
 */
export const ReplacedAnswerModes = Object.freeze({
    Keep: 'keep',
    Discard: 'discard'
});

/**
 * Known changes panel mode; an empty or unknown value shows the panel, as every earlier version did.
 */
export function resolveChangesPanelMode(value) {
    const mode = (value || '').toString().trim().toLowerCase();

    if (mode === ChangesPanelModes.Button || mode === ChangesPanelModes.Hidden)
        return mode;

    return ChangesPanelModes.Panel;
}

/**
 * Number of files as the UI writes it: "1 file", "3 files".
 */
export function formatFileCount(count) {
    const value = Math.max(0, count || 0);
    return `${value} file${value === 1 ? '' : 's'}`;
}

/**
 * Name of the built-in task list tool. Must match TodoWrite.ToolName (LMLocal.Infrastructure.Tooling.BuiltInVs).
 */
export const TodoToolName = 'todo_write';

/** Name of the built-in command tool. Must match RunCommand.Name. */
export const RunCommandToolName = 'run_command';

/**
 * Item statuses of the todo_write list. Must match TodoWrite.StatusPending / StatusInProgress / StatusDone.
 */
export const TodoStatus = Object.freeze({
    Pending: 'pending',
    InProgress: 'in_progress',
    Done: 'done'
});

/**
 * Shared  UI text.
 */

export const UIText = Object.freeze({
    BUTTON_CONTINUE: 'Continue',
    BUTTON_SEND: 'Send',
    BUTTON_STOP: 'Stop',
    BUTTON_WAIT: '...',
    COPY_LABEL: 'Copy',
    REGENERATE_LABEL: 'Regenerate',
    REGENERATE_TOOLTIP: 'Regenerate response with the selected model.',
    EDIT_LABEL: 'Edit',
    EDIT_TOOLTIP: 'Edit prompt. Sending replaces the last response.',
    EDITS_KEPT_TOOLTIP: 'File edits are not undone.',
    EDITS_KEPT_LAST_REQUEST_TOOLTIP: 'File edits are not undone. If the new response edits files, they can no longer be discarded.',
    EDITS_DISCARDED_TOOLTIP: 'File edits of the replaced response are discarded.',
    CHANGES_LABEL: 'Changes',
    CHANGES_MENU_COUNT: 'Changes ({count})',
    CHANGES_SHOW_TOOLTIP: 'Show changes ({files})',
    CHANGES_HIDE_TOOLTIP: 'Hide changes',
    EDIT_BANNER_TEXT: 'Editing last prompt',
    EDIT_BANNER_SUBTEXT: 'Send replaces the last response',
    EDIT_CANCEL_TOOLTIP: 'Cancel editing',
    EDIT_BUSY_TOOLTIP: 'Finish or cancel editing first',
    EDIT_BANNER_DRAFT_HINT: 'Your draft will be restored',
    SHOW_LESS: 'less',
    SHOW_MORE: 'more',
    STATUS_CLEARING: 'Clearing conversation',
    STATUS_COMPACTING: 'Summarizing history',
    STATUS_CONNECTING: 'Connecting',
    STATUS_ERROR: 'Error',
    STATUS_STOPPED: 'Stopped',
    STATUS_EXECUTING: 'Running tool',
    STATUS_FINISHING: 'Finishing',
    STATUS_IDLE: 'Ready',
    STATUS_OFFLINE: 'Disconnected',
    STATUS_ONLINE: 'Connected',
    STATUS_PROCESSING: 'Thinking',
    STATUS_RESPONDING: 'Tool result ready',
    STATUS_STEPPING: 'SubAgent working',
    STATUS_STOPPING: 'Stopping',
    TEXT_SUMMARIZE_FAILED: 'Could not summarize the conversation. The history is unchanged.',
    TEXT_SUMMARY_NOT_SHOWN: 'The conversation was summarized, but the summary could not be shown.',
    STATUS_RATE_LIMIT_WAIT: 'Rate limited — retrying, attempt {attempt}/{max} ({seconds}s)',
    STATUS_STREAMING: 'Generating',
    STATUS_THINKING: 'Reasoning',
    STATUS_UNKNOWN: 'Wait',
    STATUS_TOOLS_READ: 'Read',
    STATUS_TOOLS_READ_WRITE: 'Read & Write',
    STATUS_SUBAGENTS: 'SubAgents',
    STATUS_SEGMENT_SEPARATOR: ' | ',
    STATUS_TOOLTIP_INSTRUCTIONS_DISABLED: 'Instructions: Disabled',
    STATUS_TOOLTIP_INSTRUCTIONS: 'Instructions: {name} (t={temperature})',
    STATUS_TOOLTIP_TOOLS_READ: 'Tools: Read',
    STATUS_TOOLTIP_TOOLS_READ_WRITE: 'Tools: Read & Write',
    STATUS_TOOLTIP_TOOLS_DISABLED: 'Tools: Disabled',
    STATUS_TOOLTIP_SUBAGENTS_ENABLED: 'SubAgents: Enabled',
    STATUS_TOOLTIP_SUBAGENTS_DISABLED: 'SubAgents: Disabled',
    STATUS_TOOLTIP_PROVIDER: 'Provider type: {provider}',
    STATUS_TOOLTIP_BASE_URL: 'Base url: {url}',
    STATUS_TOOLTIP_PROJECT_INSTRUCTIONS: 'Project instructions: {name} ({detail})',
    STATUS_TOOLTIP_PROJECT_INSTRUCTIONS_SIZE: '{size} characters',
    STATUS_TOOLTIP_PROJECT_INSTRUCTIONS_TRUNCATED: 'truncated, first {used} of {size} characters',
    STATUS_TOOLTIP_PROJECT_INSTRUCTIONS_ERROR: 'cannot read: {error}',
    STATUS_TOOLTIP_SKILLS: 'Skills ({count}): {names}',
    STATUS_TOOLTIP_SKILLS_OFF: 'Skills: off',
    STATUS_TOOLTIP_SKILLS_NONE: 'Skills: none found',
    STATUS_TOOLTIP_SKILLS_SKIPPED: 'Skipped ({count}):',
    STATUS_TOOLTIP_SKILLS_SKIPPED_ITEM: '{name}: {reason}',
    STATUS_TOOLTIP_SKILLS_LARGE: '{name}: large, ~{size}k chars',
    STATUS_TOOLTIP_SKILLS_MORE: 'see log',
    SKILL_LABEL: 'skill: {name}',
    TEXT_GENERATION_STOPPED: 'Generation stopped.',
    TOOL_CODE_SHOW: 'Show code',
    TOOL_CODE_HIDE: 'Hide code',
    TOOL_APPROVAL_TITLE: 'Allow the tool "{tool}" of server "{server}" to run?',
    TOOL_APPROVAL_NO_ARGUMENTS: '(no arguments)',
    TOOL_APPROVAL_ONCE: 'Allow once',
    TOOL_APPROVAL_ONCE_TOOLTIP: 'Run this call only.',
    TOOL_APPROVAL_SESSION: 'Allow for this session',
    TOOL_APPROVAL_SESSION_TOOLTIP: 'Run every call of this tool in this chat.',
    TOOL_APPROVAL_ALWAYS: 'Always allow',
    TOOL_APPROVAL_ALWAYS_TOOLTIP: 'Store the permission in the MCP configuration.',
    TOOL_APPROVAL_DENY: 'Deny',
    TOOL_APPROVAL_DENY_TOOLTIP: 'Do not run this call.',
    TOOL_APPROVAL_SCRIPT_TITLE: 'Run this C# script?',
    TOOL_APPROVAL_SCRIPT_SAVE_TITLE: 'Save this C# script without running it?',
    TOOL_APPROVAL_SCRIPT_SESSION_TOOLTIP: 'Run every script in this chat without asking.',
    TOOL_APPROVAL_SCRIPT_ALWAYS_TOOLTIP: 'Run every script without asking: sets "Script runs" to "Allow all" in the C# Scripts settings, which also lets sub-agents run scripts.',
    TOOL_APPROVAL_COMMAND_TITLE: 'Run this command?',
    TOOL_APPROVAL_COMMAND_ONCE_TOOLTIP: 'Run this command once.',
    TOOL_APPROVAL_COMMAND_SESSION_TOOLTIP: 'Run this exact command in this folder without asking again in this chat.',
    TOOL_APPROVAL_COMMAND_DENY_TOOLTIP: 'Do not run this command.',
    TOOL_APPROVAL_WAITING: 'Waiting for the extension…',
    TOOL_APPROVAL_EXPIRED: 'The call is no longer waiting for an answer.',
    TOOL_APPROVAL_FAILED: 'Failed to answer: the call is still waiting.',
    TEXT_NOT_READY: 'Not ready',
    TEXT_TOKENS: 'tokens',
    TEXT_TOKENS_PER_SECOND: 't/s',
    TEXT_TOKENS_CACHED: 'cached',
    TEXT_HISTORY_SUMMARIZED: 'History summarized',
    TEXT_TIME_SECONDS: 's',
    TEXT_TIME_MINUTES: 'm',
    TEXT_TIME_HOURS: 'h',
    TOKEN_STATS_SEPARATOR: ' · ',
    IMAGE_TOO_MANY: 'Max 3 images allowed',
    IMAGE_TOO_LARGE: 'Image exceeds 4 MB limit',
    IMAGE_UNSUPPORTED: 'Unsupported image format',
    IMAGE_PROCESSING: 'Images are still processing — please wait',
    FILES_PROCESSING: 'Files are still loading — please wait',
    FILES_TOO_LARGE: 'File exceeds size limit',
    FILES_UNSUPPORTED: 'Unsupported file type',

    // Providers dialog
    NO_ACTIVE_PROVIDER: 'No active provider selected',
    PROVIDERS_EMPTY_FILTERED: 'No providers match the current filter.',
    PROVIDERS_EMPTY: 'No custom providers added yet. Click " + Add Profile" to create one.',
    PROVIDERS_SAVE_FAILED: 'Failed to save providers',
    // Save profile dialog
    SAVE_PROFILE_TITLE: 'Save this connection before switching?',
    SAVE_PROFILE_MESSAGE: 'The API base URL and API key you entered for "{provider}" will be replaced in Settings. They are not saved anywhere else, so you will not be able to get them back.',
    SAVE_PROFILE_HINT: 'Save them as a profile to switch back to this connection later.',
    SAVE_PROFILE_NAME_LABEL: 'Profile name',
    SAVE_PROFILE_CONFIRM: 'Save as profile',
    SAVE_PROFILE_SKIP: "Don't save",
    SAVE_PROFILE_CANCEL: 'Cancel',
    SAVE_PROFILE_FAILED: 'Failed to save the profile',

    // Models dialog
    MODELS_NONE: 'No models available.',
    MODELS_NONE_AT_MOMENT: 'No models available at the moment.',
    MODELS_MATCH_NONE: 'No models match',
    MODELS_EMPTY_FILTERED: 'No models match the current filter.',
    MODELS_EMPTY: 'No models added yet. Click "+ Add Model" to create one.',

    // Startup
    MODELS_UNAVAILABLE: 'No models available',

    // Connection / certificate test toasts
    CONNECTION_TEST_FAILED: 'Connection test failed',
    CERTIFICATE_VALID: 'Certificate valid',
    CERTIFICATE_TEST_FAILED: 'Certificate test failed',

    // API key storage
    API_KEY_UNREADABLE: 'This key cannot be decrypted on this computer or Windows account. Enter it again.',
    API_KEY_MODE_PLAIN_DONE: 'API keys are stored as plain text now',
    API_KEY_MODE_DPAPI_DONE: 'API keys are encrypted with Windows DPAPI now',
    API_KEY_MODE_FAILED: 'Failed to change the API key storage mode',
    API_KEY_MODE_STATUS_FAILED: 'Failed to read the API key storage mode',
    API_KEY_FILE_UNREADABLE: '{file}: the file cannot be read',
    API_KEY_FILE_INVALID_JSON: '{file}: not valid JSON, fix it before changing the mode',
    API_KEY_FILE_MISMATCH: '{file}: {count} key(s) are not in the selected mode yet, they will be converted the next time the extension saves this file',
    API_KEY_KEYS_UNREADABLE: '{file}: {count} key(s) cannot be decrypted here, enter them again',
    SETTINGS_SAVE_FAILED: 'Failed to save settings',

    // Chat history of earlier versions
    EARLIER_HISTORY_IMPORTING: 'Importing…',
    EARLIER_HISTORY_DONE: 'Imported {count} conversations. The old log files were moved to ChatHistory_Old.',
    EARLIER_HISTORY_NOTHING: 'Nothing left to import.',
    EARLIER_HISTORY_PARTIAL: 'Imported {count} conversations. Some old log files could not be moved to ChatHistory_Old; press Import again.',
    EARLIER_HISTORY_NOT_MOVED: 'Some old log files could not be moved to ChatHistory_Old; press Import again.',
    EARLIER_HISTORY_FAILED: 'Import failed: {error}. Nothing was moved; you can try again.',
    EARLIER_HISTORY_REQUEST_FAILED: 'Import failed: the host did not answer.',

    PROVIDER_REMOVED: 'Removed provider',
});

export const Config = {
    MAX_DISPLAYED_MESSAGES: 200,
    RENDER_THROTTLE_MS: 90,
    RENDER_BATCH_SIZE_WORDS: 2,
    STREAM_BUFFER_INTERVAL_MS: 100,
    USER_MESSAGE_COLLAPSE_CHAR_LIMIT: 500,
    USER_MESSAGE_COLLAPSE_LINES_LIMIT: 8,
    MAX_TOKENS: 16384,
    COPY_STATUS_RESET_MS: 2000,
    SCROLL_THRESHOLD_PX: 150,
    STREAM_INACTIVITY_TIMEOUT_MS: 30000,

    // Drag-and-drop file upload
    DRAG_DROP_MAX_FILES: 10,
    DRAG_DROP_MAX_FILE_SIZE_BYTES: 200 * 1024,
    DRAG_DROP_ALLOWED_EXTENSIONS: /\.(cs|json|js|ts|html|css|md|xml|txt|yaml|yml|py|java|cpp|c|h|sql|env|config|ini|log|sh|bat|ps1|rb|go|rs|php|vue|svelte|scss|less|jpg|jpeg|png)$/i,

    // Pasted images (multimodal chat)
    IMAGE_MAX_COUNT: 3,
    IMAGE_MAX_FILE_SIZE_BYTES: 4 * 1024 * 1024,
    IMAGE_ALLOWED_TYPES: ['image/jpeg', 'image/png'],

    // Set IMAGE_COMPRESSION_ENABLED = true to re-encode pasted images as WebP (quality 0.8, max 1024 px long side) before sending. Disabled by default —original images (JPEG/PNG/WebP) are sent as-is.
    IMAGE_COMPRESSION_ENABLED: false,
    IMAGE_COMPRESSION_QUALITY: 0.8,
    IMAGE_COMPRESSION_MAX_DIMENSION: 1024,   // long side; 0 = no downscale
};

/**
 * Shown when a base URL appears to include the "/v1" version segment.
 */
export const V1_TIP =
    '💡 Tip: the URL appears to contain /v1 — remove the /v1 suffix, it is added automatically.';

/**
 * Shared inline SVG icons for UI buttons.
 */
export const Icons = Object.freeze({
    LINK: `<svg class="btn-icon" width="16" height="16" viewBox="0 0 16 16" fill="currentColor" xmlns="http://www.w3.org/2000/svg">
        <path d="M4 5.5a2.5 2.5 0 0 0 0 5h2.5a.5.5 0 0 0 0-1H4a1.5 1.5 0 0 1 0-3h2.5a.5.5 0 0 0 0-1H4zm8 0H9.5a.5.5 0 0 0 0 1H12a1.5 1.5 0 0 1 0 3H9.5a.5.5 0 0 0 0 1H12a2.5 2.5 0 0 0 0-5z" />
        <path d="M5.5 7.5h5a.5.5 0 0 1 0 1h-5a.5.5 0 0 1 0-1z" />
    </svg>`,
    SUCCESS: `<svg class="btn-icon" width="14" height="14" viewBox="0 0 16 16" fill="currentColor"><path d="M13.854 3.646a.5.5 0 0 1 0 .708l-7 7a.5.5 0 0 1-.708 0l-3.5-3.5a.5.5 0 1 1 .708-.708L6.5 10.293l6.646-6.647a.5.5 0 0 1 .708 0z"/></svg>`,
    ERROR: `<svg class="btn-icon" width="14" height="14" viewBox="0 0 16 16" fill="currentColor"><path d="M4.646 4.646a.5.5 0 0 1 .708 0L8 7.293l2.646-2.647a.5.5 0 0 1 .708.708L8.707 8l2.647 2.646a.5.5 0 0 1-.708.708L8 8.707l-2.646 2.647a.5.5 0 0 1-.708-.708L7.293 8 4.646 5.354a.5.5 0 0 1 0-.708z"/></svg>`,
    COPY: `<svg class="btn-icon" width="14" height="14" viewBox="0 0 16 16" fill="currentColor"><path d="M4.5 3A1.5 1.5 0 0 1 6 1.5h5.5A1.5 1.5 0 0 1 13 3v7a1.5 1.5 0 0 1-1.5 1.5H6A1.5 1.5 0 0 1 4.5 10V3z" opacity=".55"/><path d="M2 5.5A1.5 1.5 0 0 1 3.5 4H4v1h-.5a.5.5 0 0 0-.5.5v7a.5.5 0 0 0 .5.5H9a.5.5 0 0 0 .5-.5V12h1v.5A1.5 1.5 0 0 1 9 14H3.5A1.5 1.5 0 0 1 2 12.5v-7z"/></svg>`,
    CHANGES: `<svg width="14" height="14" viewBox="0 0 16 16" fill="currentColor"><path d="M4 1.5A1.5 1.5 0 0 0 2.5 3v10A1.5 1.5 0 0 0 4 14.5h8a1.5 1.5 0 0 0 1.5-1.5V3A1.5 1.5 0 0 0 12 1.5H4zM4 2.5h8a.5.5 0 0 1 .5.5v10a.5.5 0 0 1-.5.5H4a.5.5 0 0 1-.5-.5V3a.5.5 0 0 1 .5-.5z"/><path d="M7.5 4.5h1V7H11v1H8.5v2.5h-1V8H5V7h2.5V4.5z"/></svg>`,
    REGENERATE: `<svg class="btn-icon" width="14" height="14" viewBox="0 0 16 16" fill="currentColor"><path d="M11.534 7h3.932a.25.25 0 0 1 .192.41l-1.966 2.36a.25.25 0 0 1-.384 0l-1.966-2.36a.25.25 0 0 1 .192-.41zm-11 2h3.932a.25.25 0 0 0 .192-.41L2.692 6.23a.25.25 0 0 0-.384 0L.342 8.59A.25.25 0 0 0 .534 9z"/><path fill-rule="evenodd" d="M8 3c-1.552 0-2.94.707-3.857 1.818a.5.5 0 1 1-.771-.636A6.002 6.002 0 0 1 13.917 7H12.9A5.002 5.002 0 0 0 8 3zM3.1 9a5.002 5.002 0 0 0 8.757 2.182.5.5 0 1 1 .771.636A6.002 6.002 0 0 1 2.083 9H3.1z"/></svg>`,
    EDIT: `<svg class="btn-icon" width="14" height="14" viewBox="-2.5 -2.5 21 21" fill="currentColor"><path d="M12.146.146a.5.5 0 0 1 .708 0l3 3a.5.5 0 0 1 0 .708l-10 10a.5.5 0 0 1-.168.11l-5 2a.5.5 0 0 1-.65-.65l2-5a.5.5 0 0 1 .11-.168l10-10zM11.207 2.5 13.5 4.793 14.793 3.5 12.5 1.207 11.207 2.5zm1.586 3L10.5 3.207 4 9.707V10h.5a.5.5 0 0 1 .5.5v.5h.5a.5.5 0 0 1 .5.5v.5h.293l6.5-6.5zm-9.761 5.175-.106.106-1.528 3.821 3.821-1.528.106-.106A.5.5 0 0 1 5 12.5V12h-.5a.5.5 0 0 1-.5-.5V11h-.5a.5.5 0 0 1-.468-.325z"/></svg>`,
    REMOVE: `<svg class="btn-icon" width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><line x1="18" y1="6" x2="6" y2="18"></line><line x1="6" y1="6" x2="18" y2="18"></line></svg>`,
    RESTORE: `<svg class="btn-icon" width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><polyline points="1 4 1 10 7 10"></polyline><path d="M3.51 15a9 9 0 1 0 2.13-9.36L1 10"></path></svg>`,
    PLUG: `<svg class="btn-icon" width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M2 22 6.5 17.5"/><path d="M17.5 6.5 22 2"/><path d="M7.8 18.8a2.4 2.4 0 0 0 3.4 0L15 15 9 9l-3.8 3.8a2.4 2.4 0 0 0 0 3.4Z"/><path d="M9 9 15 15l3.8-3.8a2.4 2.4 0 0 0 0-3.4l-2.6-2.6a2.4 2.4 0 0 0-3.4 0Z"/></svg>`,
    UNPLUG: `<svg class="btn-icon" width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="m19 5 3-3"/><path d="m2 22 3-3"/><path d="M6.3 20.3a2.4 2.4 0 0 0 3.4 0L12 18l-6-6-2.3 2.3a2.4 2.4 0 0 0 0 3.4Z"/><path d="M7.5 13.5 10 11"/><path d="M10.5 16.5 13 14"/><path d="m12 6 6 6 2.3-2.3a2.4 2.4 0 0 0 0-3.4l-2.6-2.6a2.4 2.4 0 0 0-3.4 0Z"/></svg>`,
});
