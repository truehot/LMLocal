import { Config, TodoToolName } from '@app/constants/app.globals.js';
import { AppStatus } from '@app/store/app.status.js';
import appStore from '@app/store/app.store.js';
import sessionStore from '@app/store/session.store.js';
import changesStore from '@app/store/changes.store.js';
import todoStore from '@app/store/todo.store.js';
import { ChunkBuffer } from '@app/lib/chunk.buffer.js';
import { createCallback } from '@app/lib/callback.js';
import { subAgentNameFromMessage } from '@app/lib/tool.activity.js';
import { applyRateLimitWait } from '@app/store/rate.limit.state.js';

class BridgeMessageHandler {
    constructor() {
        this.contentBuffer = new ChunkBuffer(Config.STREAM_BUFFER_INTERVAL_MS);
        this.thoughtBuffer = new ChunkBuffer(Config.STREAM_BUFFER_INTERVAL_MS);
        this.onToolRoundStart = createCallback();
        this.onFinalRound = createCallback();
        this.onToolApproval = createCallback();
        this.onToolCode = createCallback();
        this.onHistorySummarized = createCallback();

        this.onReplaceRefused = createCallback();
        this.onProjectInstructionsChanged = createCallback();
        this.onSolutionChanged = createCallback();
        this.onChatOfAnotherSolution = createCallback();
    }

    handleCompactionStart() {
        appStore.setState({ status: AppStatus.COMPACTING });
    }

    handleCompactionEnd(data) {
        if (data && data.Continues) {

            this.contentBuffer.reset();
            this.thoughtBuffer.reset();

            appStore.setState({
                status: AppStatus.PROCESSING,
                accumulatedText: '',
                accumulatedThoughtText: '',
                roundTokens: 0,
                tokenSpeed: 0
            });
            return;
        }

        if (appStore.getState().status !== AppStatus.ERROR) {
            appStore.setState({ status: AppStatus.IDLE });
        }

        // The IDLE transition after COMPACTING draws no statistics, so the summary line gets its numbers here.
        if (data && data.TotalTokens) {
            this.onHistorySummarized.emit({
                totalTokens: data.TotalTokens,
                reasoningTokens: data.ReasoningTokens || 0,
                cachedTokens: data.CachedTokens || 0,
                durationMs: data.DurationMs || 0
            });
        }
    }

    handleStreamThought(chunk, count, speed) {
        const status = appStore.getState().status;

        if (status !== AppStatus.THINKING && status === AppStatus.PROCESSING) {
            appStore.setState({ status: AppStatus.THINKING });
        }

        this.thoughtBuffer.append(chunk);
        const now = Date.now();
        if (this.thoughtBuffer.shouldFlush(now)) {
            const flushed = this.thoughtBuffer.flush();
            appStore.setState(prevState => ({
                status: AppStatus.THINKING,
                accumulatedThoughtText: prevState.accumulatedThoughtText + flushed,
                roundTokens: count,
                tokenSpeed: speed
            }));
        }
    }

    handleStreamContent(chunk, count, speed) {
        const status = appStore.getState().status;

        if (status === AppStatus.PROCESSING || status === AppStatus.THINKING) {
            appStore.setState({ status: AppStatus.STREAMING });
        }

        this.contentBuffer.append(chunk);
        const now = Date.now();
        if (this.contentBuffer.shouldFlush(now)) {
            const flushed = this.contentBuffer.flush();
            appStore.setState(prevState => ({
                status: AppStatus.STREAMING,
                accumulatedText: prevState.accumulatedText + flushed,
                roundTokens: count,
                tokenSpeed: speed
            }));
        }
    }

    handleStreamEnd() {
        if (!this.thoughtBuffer.isEmpty()) {
            const flushedThought = this.thoughtBuffer.flush();
            appStore.setState(prevState => ({
                accumulatedThoughtText: prevState.accumulatedThoughtText + flushedThought
            }));
        }

        if (!this.contentBuffer.isEmpty()) {
            const flushed = this.contentBuffer.flush();
            appStore.setState(prevState => ({
                accumulatedText: prevState.accumulatedText + flushed
            }));
        }

        appStore.setState({
            status: AppStatus.FINISHING,
        });
    }

    handleChatSessionIterating(data) {
        const estimatedToolResultTokens = data.EstimatedToolResultTokens || 0;
        if (estimatedToolResultTokens > 0) {
            sessionStore.setState(prevState => ({
                toolResultTokens: (prevState?.toolResultTokens || 0) + estimatedToolResultTokens
            }));
        }

        if (!!data.IsFinalRound) {
            this.onFinalRound.emit();
            return;
        }

        this._clearSubAgentTokens();
        this.onToolRoundStart.emit(data.RoundNumber || 0);
    }

    handleChatSessionCancelled(errorMessage) {
        this.contentBuffer.reset();
        this.thoughtBuffer.reset();

        appStore.setState({
            status: AppStatus.ERROR,
            error: errorMessage,
            stoppedByUser: true,
            tokenSpeed: 0,
            rateLimitWait: null,
            subAgentTokens: {}
        });
    }

    handleChatSessionStart() {
        this.contentBuffer.reset();
        this.thoughtBuffer.reset();
        sessionStore.setState({ toolResultTokens: 0 });
        todoStore.setState({ items: [] });

        appStore.setState({ rateLimitWait: null, replacePending: null, subAgentTokens: {} });
    }

    /**
     * Opens or closes the rate-limit banner.
     */
    handleRateLimitWait(data) {
        const next = applyRateLimitWait(appStore.getState(), data);
        if (next) appStore.setState(next);
    }

    handleChatSessionComplete(metadata) {
        const totalTokens = metadata.TotalTokens || 0;
        const reasoningTokens = metadata.ReasoningTokens || 0;
        const contextTokens = totalTokens - reasoningTokens;

        const requestPromptTokens = metadata.RequestPromptTokens ?? metadata.PromptTokens ?? 0;
        const requestCompletionTokens = metadata.RequestCompletionTokens ?? metadata.CompletionTokens ?? 0;
        const requestCachedTokens = metadata.RequestCachedTokens ?? metadata.CachedTokens ?? 0;

        sessionStore.setState(prevState => ({
            contextTokens: contextTokens,
            toolResultTokens: 0,
            sessionPromptTokens: (prevState?.sessionPromptTokens || 0) + requestPromptTokens,
            sessionCompletionTokens: (prevState?.sessionCompletionTokens || 0) + requestCompletionTokens,
            sessionCachedTokens: (prevState?.sessionCachedTokens || 0) + requestCachedTokens
        }));

        appStore.setState({
            status: AppStatus.IDLE,
            lastAnswerTokens: contextTokens,
            cachedTokens: metadata.CachedTokens || 0,
            tokenSpeed: metadata.TokensPerSecond || 0,
            rateLimitWait: null,
            subAgentTokens: {}
        });

        this.onProjectInstructionsChanged.emit();

        // IDLE above finished the answer; the input stays closed, because the host rejects a prompt sent during the summary.
        if (metadata.SummaryFollows) {
            appStore.setState({ status: AppStatus.COMPACTING });
        }
    }

    handleChatSessionError(errorMessage) {
        this.contentBuffer.reset();
        this.thoughtBuffer.reset();

        const refusedReplacement = appStore.getState().replacePending;

        appStore.setState({
            status: AppStatus.ERROR,
            error: errorMessage,
            stoppedByUser: false,
            tokenSpeed: 0,
            rateLimitWait: null,
            replacePending: null,
            subAgentTokens: {}
        });

        if (refusedReplacement) {
            this.onReplaceRefused.emit(refusedReplacement, errorMessage);
        }
    }

    /** The chat on screen was not started in the open solution: the prompt was not sent, so the chat must be replaced. */
    handleChatOfAnotherSolution(errorMessage) {
        this.contentBuffer.reset();
        this.thoughtBuffer.reset();

        appStore.setState({
            status: AppStatus.ERROR,
            error: errorMessage,
            stoppedByUser: false,
            tokenSpeed: 0,
            rateLimitWait: null,
            replacePending: null,
            subAgentTokens: {}
        });

        this.onChatOfAnotherSolution.emit(errorMessage);
    }

    /** A tool call started; a SubAgent call is registered, so its live token events have an entry to update. */
    handleStreamToolCall(toolCall) {
        const callId = toolCall.CallId || "";
        const isSubAgent = !!subAgentNameFromMessage(toolCall.Message);

        appStore.setState(prevState => {
            const next = {
                status: AppStatus.EXECUTING,
                toolCallId: callId,
                toolName: toolCall.FunctionName || "",
                toolMessage: toolCall.Message
            };

            if (isSubAgent && callId) {
                next.subAgentTokens = {
                    ...(prevState.subAgentTokens || {}),
                    [callId]: { tokens: 0, speed: 0 }
                };
            }

            return next;
        });
    }

    /** A tool call waits for the user's approval: the chat shows a card next to the call. */
    handleStreamToolApproval(approval) {
        this.onToolApproval.emit(approval);
    }

    /** The code a tool call runs (a C# script): the chat shows it under the status line of the call. */
    handleStreamToolCode(toolCall) {
        this.onToolCode.emit(toolCall);
    }

    /** Live token usage of a running SubAgent; ignored once its call ended, so a late event cannot revive it. */
    handleStreamToolTokens(toolCall) {
        const callId = toolCall.CallId || "";
        if (!callId || !appStore.getState().subAgentTokens?.[callId]) return;

        const tokens = Number(toolCall.Tokens) || 0;
        const speed = Number(toolCall.TokensPerSecond) || 0;

        appStore.setState(prevState => {
            const current = prevState.subAgentTokens || {};
            if (!current[callId]) return {};

            return {
                subAgentTokens: {
                    ...current,
                    [callId]: { tokens: tokens, speed: speed }
                }
            };
        });
    }

    handleStreamToolStep(toolCall) {
        appStore.setState({
            status: AppStatus.STEPPING,
            toolCallId: toolCall.CallId,
            toolName: toolCall.FunctionName || "",
            toolStep: Number.isFinite(toolCall.Step) ? toolCall.Step : null,
            toolMessage: toolCall.Message
        });
    }

    handleStreamToolEnd(toolCall) {
        appStore.setState(prevState => {
            const next = {
                status: AppStatus.RESPONDING,
                toolCallId: toolCall.CallId,
                toolWithError: toolCall.IsError,
                toolMessage: toolCall.Message
            };

            const current = prevState.subAgentTokens || {};
            if (current[toolCall.CallId]) {
                const { [toolCall.CallId]: _ended, ...rest } = current;
                next.subAgentTokens = rest;
            }

            return next;
        });

        if (toolCall.FunctionName === TodoToolName && Array.isArray(toolCall.UiData)) {
            todoStore.setState({ items: toolCall.UiData });
        }
    }

    /** Clears the SubAgent token usage at a new round, so no number of a finished call survives. */
    _clearSubAgentTokens() {
        if (Object.keys(appStore.getState().subAgentTokens || {}).length === 0) return;
        appStore.setState({ subAgentTokens: {} });
    }

    handleStreamToolGroupStart(group) {
        this._setToolGroup(group, group.Completed);
    }

    handleStreamToolGroupProgress(group) {
        this._setToolGroup(group, group.Completed);
    }

    handleStreamToolGroupEnd(group) {
        this._setToolGroup(group, group.Total);
    }

    _setToolGroup(group, completed) {
        const total = group.Total || 0;
        appStore.setState({
            toolGroupId: group.GroupId || "",
            toolGroupTotal: total,
            toolGroupCompleted: typeof completed === 'number' ? completed : total
        });
    }

    handleSnapshotFilesChanged(message) {
        changesStore.setState({
            loading: false,
            loaded: true,
            error: null,
            changedFiles: message.ChangedFiles || [],
            visible: (message.ChangedFiles && message.ChangedFiles.length > 0)
        });
    }

    /** A solution was opened or closed: the page decides with the host whether the chat on screen stays. */
    handleSolutionChanged(data) {
        this.onSolutionChanged.emit(!!(data && data.Opened));
    }

    /** The solution changed, so the project instruction file may be another one. */
    handleProjectInstructionsChanged() {
        this.onProjectInstructionsChanged.emit();
    }
}

const bridgeMessageHandler = new BridgeMessageHandler();
export { bridgeMessageHandler };