using System;
using System.Collections.Generic;
using System.Linq;
using LMLocal.Application.ChatSession.Messages;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Snapshot;

namespace LMLocal.Infrastructure.WebView
{
    /// <summary>The only place that decides the JSON shape the front end receives for a session message.</summary>
    internal static class WebView2SessionMessageMapper
    {
        /// <summary>Builds the WebView2 message, carrying the kind and every field over as is.</summary>
        public static WebView2ScriptMessage ToWebView2(SessionMessage message)
        {
            if (message == null)
                return null;

            if (message is SessionStreamMessage stream)
            {
                return new WebView2ScriptMessageWithCount
                {
                    Type = MapType(stream.Type),
                    Payload = stream.Payload,
                    Count = stream.Count,
                    TokensPerSecond = stream.TokensPerSecond
                };
            }

            if (message is SessionToolCallMessage toolCall)
            {
                return new WebView2ToolCallMessage
                {
                    Type = MapType(toolCall.Type),
                    Payload = toolCall.Payload,
                    FunctionName = toolCall.FunctionName,
                    CallId = toolCall.CallId,
                    ArgumentsJson = toolCall.ArgumentsJson,
                    Message = toolCall.Message,
                    IsError = toolCall.IsError,
                    Step = toolCall.Step,
                    UiData = toolCall.UiData,
                    Code = toolCall.Code
                };
            }

            if (message is SessionToolApprovalMessage toolApproval)
            {
                return new WebView2ToolApprovalMessage
                {
                    Type = MapType(toolApproval.Type),
                    Payload = toolApproval.Payload,
                    CallId = toolApproval.CallId,
                    ServerName = toolApproval.ServerName,
                    ToolName = toolApproval.ToolName,
                    ArgumentsJson = toolApproval.ArgumentsJson,
                    Code = toolApproval.Code,
                    CodeNote = toolApproval.CodeNote,
                    ExactCallOnly = toolApproval.ExactCallOnly
                };
            }

            if (message is SessionToolGroupMessage toolGroup)
            {
                return new WebView2ToolGroupMessage
                {
                    Type = MapType(toolGroup.Type),
                    Payload = toolGroup.Payload,
                    GroupId = toolGroup.GroupId,
                    CallIds = toolGroup.CallIds,
                    Total = toolGroup.Total,
                    Completed = toolGroup.Completed
                };
            }

            if (message is SessionToolTokensMessage toolTokens)
            {
                return new WebView2ToolTokensMessage
                {
                    Type = MapType(toolTokens.Type),
                    Payload = toolTokens.Payload,
                    CallId = toolTokens.CallId,
                    AgentName = toolTokens.AgentName,
                    Tokens = toolTokens.Tokens,
                    TokensPerSecond = toolTokens.TokensPerSecond
                };
            }

            if (message is SessionSnapshotMessage snapshot)
            {
                return new WebView2SnapshotMessage
                {
                    Type = MapType(snapshot.Type),
                    Payload = snapshot.Payload,
                    ChangedFiles = MapChangedFiles(snapshot.ChangedFiles)
                };
            }

            if (message is SessionCompleteMessage complete)
            {
                return new WebView2SessionCompleteMessage
                {
                    Type = MapType(complete.Type),
                    Payload = complete.Payload,
                    FinishReason = complete.FinishReason,
                    TotalTokens = complete.TotalTokens,
                    PromptTokens = complete.PromptTokens,
                    CompletionTokens = complete.CompletionTokens,
                    RequestPromptTokens = complete.RequestPromptTokens,
                    RequestCompletionTokens = complete.RequestCompletionTokens,
                    RequestCachedTokens = complete.RequestCachedTokens,
                    ReasoningTokens = complete.ReasoningTokens,
                    CachedTokens = complete.CachedTokens,
                    TokensPerSecond = complete.TokensPerSecond,
                    SummaryFollows = complete.SummaryFollows
                };
            }

            if (message is SessionIteratingMessage iterating)
            {
                return new WebView2ChatSessionIteratingMessage
                {
                    Type = MapType(iterating.Type),
                    Payload = iterating.Payload,
                    RoundNumber = iterating.RoundNumber,
                    ToolCount = iterating.ToolCount,
                    IsFinalRound = iterating.IsFinalRound,
                    EstimatedToolResultTokens = iterating.EstimatedToolResultTokens
                };
            }

            if (message is SessionRateLimitWaitMessage rateLimitWait)
            {
                return new WebView2RateLimitWaitMessage
                {
                    Type = MapType(rateLimitWait.Type),
                    Payload = rateLimitWait.Payload,
                    WaitId = rateLimitWait.WaitId,
                    Attempt = rateLimitWait.Attempt,
                    MaxAttempts = rateLimitWait.MaxAttempts,
                    DelaySeconds = rateLimitWait.DelaySeconds,
                    Source = rateLimitWait.Source,
                    Phase = rateLimitWait.Phase
                };
            }

            if (message is SessionCompactionEndMessage compactionEnd)
            {
                return new WebView2CompactionEndMessage
                {
                    Type = MapType(compactionEnd.Type),
                    Payload = compactionEnd.Payload,
                    Continues = compactionEnd.Continues,
                    TotalTokens = compactionEnd.TotalTokens,
                    ReasoningTokens = compactionEnd.ReasoningTokens,
                    CachedTokens = compactionEnd.CachedTokens,
                    DurationMs = compactionEnd.DurationMs
                };
            }

            return new WebView2ScriptMessage
            {
                Type = MapType(message.Type),
                Payload = message.Payload
            };
        }

        private static List<SnapshotFileChange> MapChangedFiles(List<SessionFileChange> changedFiles)
        {
            if (changedFiles == null)
                return null;

            return changedFiles
                .Select(f => new SnapshotFileChange { RelativePath = f.RelativePath, Status = f.Status })
                .ToList();
        }

        /// <summary>Wire kind of a session message; a member without a case throws instead of reaching the front end with a wrong type.</summary>
        private static WebView2MessageType MapType(SessionMessageType type)
        {
            switch (type)
            {
                case SessionMessageType.StreamThought:
                    return WebView2MessageType.StreamThought;
                case SessionMessageType.StreamContent:
                    return WebView2MessageType.StreamContent;
                case SessionMessageType.StreamEnd:
                    return WebView2MessageType.StreamEnd;
                case SessionMessageType.CompactionStart:
                    return WebView2MessageType.CompactionStart;
                case SessionMessageType.CompactionEnd:
                    return WebView2MessageType.CompactionEnd;
                case SessionMessageType.StreamToolCall:
                    return WebView2MessageType.StreamToolCall;
                case SessionMessageType.StreamToolApproval:
                    return WebView2MessageType.StreamToolApproval;
                case SessionMessageType.StreamToolCode:
                    return WebView2MessageType.StreamToolCode;
                case SessionMessageType.StreamToolStep:
                    return WebView2MessageType.StreamToolStep;
                case SessionMessageType.StreamToolEnd:
                    return WebView2MessageType.StreamToolEnd;
                case SessionMessageType.StreamToolGroupStart:
                    return WebView2MessageType.StreamToolGroupStart;
                case SessionMessageType.StreamToolGroupProgress:
                    return WebView2MessageType.StreamToolGroupProgress;
                case SessionMessageType.StreamToolGroupEnd:
                    return WebView2MessageType.StreamToolGroupEnd;
                case SessionMessageType.ChatSessionStart:
                    return WebView2MessageType.ChatSessionStart;
                case SessionMessageType.ChatSessionComplete:
                    return WebView2MessageType.ChatSessionComplete;
                case SessionMessageType.ChatSessionError:
                    return WebView2MessageType.ChatSessionError;
                case SessionMessageType.ChatSessionCancelled:
                    return WebView2MessageType.ChatSessionCancelled;
                case SessionMessageType.ChatSessionIterating:
                    return WebView2MessageType.ChatSessionIterating;
                case SessionMessageType.SnapshotFilesChanged:
                    return WebView2MessageType.SnapshotFilesChanged;
                case SessionMessageType.RateLimitWait:
                    return WebView2MessageType.RateLimitWait;
                case SessionMessageType.StreamToolTokens:
                    return WebView2MessageType.StreamToolTokens;
                case SessionMessageType.ProjectInstructionsChanged:
                    return WebView2MessageType.ProjectInstructionsChanged;
                case SessionMessageType.SolutionChanged:
                    return WebView2MessageType.SolutionChanged;
                case SessionMessageType.ChatOfAnotherSolution:
                    return WebView2MessageType.ChatOfAnotherSolution;
                default:
                    throw new ArgumentOutOfRangeException(
                        nameof(type), type, "No WebView2 message type for this session message type.");
            }
        }
    }
}
