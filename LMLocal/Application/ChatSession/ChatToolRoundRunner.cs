using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Application.SubAgents;
using LMLocal.Application.Tool;
using LMLocal.Application.Usage;
using LMLocal.Core.Common;
using LMLocal.Core.Models;
using LMLocal.Application.ChatSession.Messages;
using LMLocal.Application.Abstractions.Ports;

namespace LMLocal.Application.ChatSession
{
    /// <summary>
    /// Runs the tool calls of one round of the main chat: emits StreamToolCall and StreamToolEnd per call, runs the
    /// parallel-eligible SubAgent calls as one group, and sends the snapshot of the changed files afterwards.
    /// </summary>
    internal sealed class ChatToolRoundRunner
    {
        /// <summary>Fallback of a tool that names no timeout of its own.</summary>
        private const int ToolExecutionTimeoutMs = 30000;

        /// <summary>What the model is told, and what the card shows, when the user refuses a call.</summary>
        private const string DeniedMessage = "User denied the tool call.";

        private readonly IToolExecutionManager _toolManager;
        private readonly IToolRoundSnapshots _snapshots;
        private readonly ISubAgentsParallelPolicy _parallelPolicy;
        private readonly ISubAgentsParallelRunner _parallelRunner;
        private readonly IToolApprovalService _approvalService;
        private readonly IToolPreflight _preflight;

        public ChatToolRoundRunner(
            IToolExecutionManager toolManager,
            IToolRoundSnapshots snapshots,
            ISubAgentsParallelPolicy parallelPolicy,
            ISubAgentsParallelRunner parallelRunner,
            IToolApprovalService approvalService,
            IToolPreflight preflight = null)
        {
            _toolManager = toolManager ?? throw new ArgumentNullException(nameof(toolManager));
            _snapshots = snapshots ?? throw new ArgumentNullException(nameof(snapshots));
            _parallelPolicy = parallelPolicy ?? throw new ArgumentNullException(nameof(parallelPolicy));
            _parallelRunner = parallelRunner ?? throw new ArgumentNullException(nameof(parallelRunner));
            _approvalService = approvalService ?? throw new ArgumentNullException(nameof(approvalService));
            _preflight = preflight;
        }

        /// <summary>
        /// Executes <paramref name="calls"/> and returns their results in the same order, so the model gets the answer to
        /// every call it asked for. A round without calls runs nothing and returns nothing.
        /// </summary>
        public async Task<IReadOnlyList<ToolResultMessage>> RunAsync(
            IReadOnlyList<ToolCallRecord> calls,
            UsageCallContext usageContext,
            Func<SessionMessage, Task> onMessage,
            CancellationToken ct)
        {
            var results = new List<ToolResultMessage>(calls?.Count ?? 0);
            if (calls == null || calls.Count == 0)
                return results;

            await _snapshots.BeginBatchAsync(usageContext?.RequestId, ct).ConfigureAwait(false);
            try
            {
                var parallelIdx = new List<int>();
                var sequentialIdx = new List<int>();

                for (int i = 0; i < calls.Count; i++)
                {
                    var call = calls[i];
                    if (call != null && _parallelPolicy.IsParallelEnabled(call.FunctionName))
                        parallelIdx.Add(i);
                    else
                        sequentialIdx.Add(i);
                }

                var ordered = new ToolResultMessage[calls.Count];

                if (parallelIdx.Count > 1)
                {
                    var parallelCalls = new List<ToolCallRecord>(parallelIdx.Count);
                    foreach (var i in parallelIdx)
                        parallelCalls.Add(calls[i]);

                    var groupMaxParallel = parallelCalls
                        .Select(c => _parallelPolicy.ResolveMaxParallel(c.FunctionName))
                        .DefaultIfEmpty(SubAgentsConfig.DefaultMaxParallel)
                        .Min();
                    if (groupMaxParallel < 1)
                        groupMaxParallel = SubAgentsConfig.DefaultMaxParallel;

                    InternalLogger.Info($"ChatToolRoundRunner: Running {parallelCalls.Count} SubAgents in parallel (max {groupMaxParallel} concurrently).");

                    string groupId = Guid.NewGuid().ToString("N");
                    var groupCallIds = parallelCalls.Select(c => c.CallId).ToList();
                    int groupTotal = parallelCalls.Count;
                    int groupCompleted = 0;

                    await onMessage(new SessionToolGroupMessage
                    {
                        Type = SessionMessageType.StreamToolGroupStart,
                        GroupId = groupId,
                        CallIds = groupCallIds,
                        Total = groupTotal,
                        Completed = 0
                    }).ConfigureAwait(false);

                    var groupResult = await _parallelRunner.RunAsync(
                        parallelCalls,
                        async (call, callCt) =>
                        {
                            var callResult = await RunToolCallAsync(call, onMessage, callCt, usageContext).ConfigureAwait(false);

                            int completed = Interlocked.Increment(ref groupCompleted);
                            await onMessage(new SessionToolGroupMessage
                            {
                                Type = SessionMessageType.StreamToolGroupProgress,
                                GroupId = groupId,
                                CallIds = groupCallIds,
                                Total = groupTotal,
                                Completed = completed
                            }).ConfigureAwait(false);

                            return callResult;
                        },
                        groupMaxParallel,
                        ct).ConfigureAwait(false);

                    await onMessage(new SessionToolGroupMessage
                    {
                        Type = SessionMessageType.StreamToolGroupEnd,
                        GroupId = groupId,
                        CallIds = groupCallIds,
                        Total = groupTotal,
                        Completed = groupTotal
                    }).ConfigureAwait(false);

                    for (int j = 0; j < parallelCalls.Count; j++)
                    {
                        ordered[parallelIdx[j]] = groupResult.Results[j].ToMessage(parallelCalls[j]);
                    }
                }
                else if (parallelIdx.Count == 1)
                {
                    // A single agent has nothing to overlap with; run it inline.
                    ct.ThrowIfCancellationRequested();
                    var call = calls[parallelIdx[0]];
                    var result = await RunToolCallAsync(call, onMessage, ct, usageContext).ConfigureAwait(false);
                    ordered[parallelIdx[0]] = result.ToMessage(call);
                }

                foreach (var i in sequentialIdx)
                {
                    ct.ThrowIfCancellationRequested();
                    var call = calls[i];
                    var result = await RunToolCallAsync(call, onMessage, ct, usageContext).ConfigureAwait(false);
                    ordered[i] = result.ToMessage(call);
                }

                foreach (var result in ordered)
                {
                    if (result != null)
                        results.Add(result);
                }
            }
            finally
            {
                try
                {
                    await _snapshots.EndBatchAsync(CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception batchEx)
                {
                    InternalLogger.Error("ChatToolRoundRunner: snapshot batch cleanup failed", batchEx);
                }
            }

            await SendSnapshotUpdateAsync(onMessage).ConfigureAwait(false);

            return results;
        }

        /// <summary>
        /// Runs one tool call: emits StreamToolCall, executes with a per-call timeout while forwarding progress steps, then emits StreamToolEnd.
        /// </summary>
        private async Task<ToolExecutionResult> RunToolCallAsync(
            ToolCallRecord toolCall,
            Func<SessionMessage, Task> onMessage,
            CancellationToken ct,
            UsageCallContext usageContext)
        {
            var processingMessage = _toolManager.GetProcessingMessage(toolCall);

            var uiCallId = "ui_" + Guid.NewGuid().ToString("N");

            await onMessage(new SessionToolCallMessage
            {
                Type = SessionMessageType.StreamToolCall,
                FunctionName = toolCall.FunctionName,
                CallId = uiCallId,
                ArgumentsJson = toolCall.ArgumentsJson,
                Message = processingMessage
            }).ConfigureAwait(false);

            ToolExecutionResult toolResult;

            // A call that cannot run (a script that does not compile) goes back to the model before anyone is asked.
            ToolPreflightResult preflight = _preflight == null
                ? null
                : await _preflight.CheckAsync(toolCall.FunctionName, toolCall.ArgumentsJson, ct).ConfigureAwait(false);

            if (preflight?.Code != null)
            {
                await onMessage(new SessionToolCallMessage
                {
                    Type = SessionMessageType.StreamToolCode,
                    FunctionName = toolCall.FunctionName,
                    CallId = uiCallId,
                    Code = preflight.Code
                }).ConfigureAwait(false);
            }

            if (preflight != null && preflight.IsRejected)
            {
                toolResult = new ToolExecutionResult
                {
                    ToolId = toolCall.CallId,
                    ToolName = toolCall.FunctionName,
                    Result = preflight.RejectedResult,
                    CompletionMessage = preflight.RejectedMessage
                };
            }
            // The approval wait sits before the timeout starts, so a user who takes a minute to answer does not eat the
            // time the tool itself is allowed to run.
            else if (await RequestApprovalAsync(uiCallId, toolCall, preflight, onMessage, ct).ConfigureAwait(false))
            {
                toolResult = await ExecuteApprovedToolAsync(ApplyApprovedArguments(toolCall, preflight), uiCallId, onMessage, ct, usageContext).ConfigureAwait(false);
            }
            else
            {
                toolResult = new ToolExecutionResult
                {
                    ToolId = toolCall.CallId,
                    ToolName = toolCall.FunctionName,
                    Error = DeniedMessage,
                    UserMessage = DeniedMessage
                };
            }

            ct.ThrowIfCancellationRequested();

            await onMessage(new SessionToolCallMessage
            {
                Type = SessionMessageType.StreamToolEnd,
                FunctionName = toolCall.FunctionName,
                CallId = uiCallId,
                Message = string.IsNullOrEmpty(toolResult.Error) ? toolResult.CompletionMessage : toolResult.UserMessage,
                IsError = !string.IsNullOrEmpty(toolResult.Error),
                UiData = toolResult.UiData
            }).ConfigureAwait(false);

            return toolResult;
        }

        private Task<bool> RequestApprovalAsync(string uiCallId, ToolCallRecord toolCall, ToolPreflightResult preflight, Func<SessionMessage, Task> onMessage, CancellationToken ct)
        {
            return preflight == null
                ? _approvalService.RequestAsync(uiCallId, toolCall.FunctionName, toolCall.ArgumentsJson, onMessage, ct)
                : _approvalService.RequestAsync(uiCallId, toolCall.FunctionName, toolCall.ArgumentsJson, preflight, onMessage, ct);
        }

        /// <summary>The call as the card showed it; the recorded call keeps the arguments the model sent.</summary>
        private static ToolCallRecord ApplyApprovedArguments(ToolCallRecord toolCall, ToolPreflightResult preflight)
        {
            if (preflight?.ApprovedArgumentsJson == null)
                return toolCall;

            return new ToolCallRecord
            {
                Index = toolCall.Index,
                CallId = toolCall.CallId,
                FunctionName = toolCall.FunctionName,
                ArgumentsJson = preflight.ApprovedArgumentsJson,
                IsInvalid = toolCall.IsInvalid,
                ExtraContentJson = toolCall.ExtraContentJson
            };
        }

        /// <summary>
        /// Runs an approved call with its own timeout while forwarding its progress steps, and turns a timeout into the
        /// error of the result.
        /// </summary>
        private async Task<ToolExecutionResult> ExecuteApprovedToolAsync(
            ToolCallRecord toolCall,
            string uiCallId,
            Func<SessionMessage, Task> onMessage,
            CancellationToken ct,
            UsageCallContext usageContext)
        {
            using (var toolCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                var toolTimeout = _toolManager.GetToolTimeout(toolCall.FunctionName) ?? TimeSpan.FromMilliseconds(ToolExecutionTimeoutMs);
                toolCts.CancelAfter(toolTimeout);

                var stepProgress = new ToolActivityForwarder(uiCallId, onMessage);
                var toolResult = await _toolManager.ExecuteToolAsync(toolCall, toolCts.Token, stepProgress, null, usageContext).ConfigureAwait(false);

                if (toolCts.IsCancellationRequested && !ct.IsCancellationRequested && !toolResult.IsSuccess)
                {
                    string timeoutText = $"timed out after {(int)toolTimeout.TotalSeconds} s.";
                    toolResult.Error = $"Tool '{toolCall.FunctionName}' {timeoutText}";
                    toolResult.Result = null;
                    toolResult.UserMessage = $"Tool {_toolManager.GetToolLabel(toolCall.FunctionName)} {timeoutText}";
                }

                return toolResult;
            }
        }

        private async Task SendSnapshotUpdateAsync(Func<SessionMessage, Task> onMessage)
        {
            try
            {
                var changedFiles = await _snapshots.GetChangedFilesAsync().ConfigureAwait(false);

                var message = new SessionSnapshotMessage
                {
                    ChangedFiles = changedFiles?.ToList() ?? new List<SessionFileChange>(),
                };

                await onMessage(message).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                InternalLogger.Error("ChatToolRoundRunner: the snapshot update failed", ex);
            }
        }
    }
}
