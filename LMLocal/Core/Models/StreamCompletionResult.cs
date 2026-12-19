using System.Collections.Generic;

namespace LMLocal.Core.Models
{
    /// <summary>
    /// Complete result of a stream processing operation.
    /// Contains all metadata accumulated during streaming (not the content itself, which was already streamed via callbacks).
    /// </summary>
    internal class StreamCompletionResult
    {
        /// <summary>
        /// The complete generated response text (content only, excluding reasoning).
        /// </summary>
        public string ContentResponse { get; set; }

        /// <summary>
        /// True when the round was cut off and its partial answer was written to the history.
        /// </summary>
        public bool PartialAnswerCommitted { get; set; }

        /// <summary>
        /// The complete reasoning text of the response (reasoning_content / reasoning deltas), or null when there was none.
        /// </summary>
        public string Reasoning { get; set; }

        /// <summary>Original provider answer of this round, or null when the protocol sent none.</summary>
        public ProviderState ProviderState { get; set; }

        /// <summary>
        /// Total size in characters of the reasoning_content echoed back with this request, or 0 when nothing was echoed.
        /// </summary>
        public int ReasoningEchoChars { get; set; }

        /// <summary>
        /// Reason the model stopped generating.
        /// Values: "stop" (natural completion), "length" (max tokens), "tool_calls" (tools invoked), "content_filter" (safety).
        /// Null if stream ended without explicit completion reason.
        /// </summary>
        public string FinishReason { get; set; }

        /// <summary>
        /// Token usage statistics for this generation request.
        /// Contains prompt tokens, completion tokens, total tokens, and reasoning tokens if applicable.
        /// </summary>
        public TokenUsageMetadata TokenUsage { get; set; }

        /// <summary>
        /// Server-side fingerprint of the model configuration.
        /// Useful for detecting backend changes that might affect determinism during testing.
        /// Null if not provided by the server.
        /// </summary>
        public string SystemFingerprint { get; set; }

        /// <summary>
        /// Approximate generation speed of this round in tokens per second: the average of the windowed readings taken
        /// during the stream (deltas or estimated tokens). 0 when no positive reading was taken.
        /// </summary>
        public double TokensPerSecond { get; set; }

        /// <summary>
        /// Tool calls detected and collected during generation.
        /// Contains metadata (function name, call ID, index) and accumulated arguments for each tool call.
        /// Empty list if no tool calls were made.
        /// </summary>
        public IReadOnlyList<ToolCallRecord> ToolCalls { get; set; }

        /// <summary>
        /// Why reading the stream stopped.
        /// </summary>
        public StreamStopReason StopReason { get; set; }

        /// <summary>
        /// Indicates whether stream was cancelled by user (via StopExecution).
        /// If true, generation was interrupted and result may be incomplete.
        /// </summary>
        public bool WasCancelled => StopReason == StreamStopReason.Cancelled;

        /// <summary>
        /// Error message if stream processing encountered an error.
        /// Null if processing completed successfully or was cancelled without error.
        /// </summary>
        public string ErrorMessage { get; set; }

        /// <summary>
        /// Error type from the server (e.g. "invalid_request_error", "server_error").
        /// Null if no server-side error occurred.
        /// </summary>
        public string ErrorType { get; set; }

        /// <summary>
        /// Error code from the server (e.g. "model_not_found", "rate_limit_exceeded").
        /// Null if no server-side error occurred.
        /// </summary>
        public string ErrorCode { get; set; }

        /// <summary>
        /// HTTP status code of the failed request (e.g. 400, 413), when the failure came from a non-success response.
        /// Null for stream-internal (SSE) errors and successful completions.
        /// </summary>
        public int? HttpStatusCode { get; set; }
    }
    /// <summary>
    /// Why the stream processor stopped reading the response stream.
    /// </summary>
    internal enum StreamStopReason
    {
        /// <summary>The stream ended on its own.</summary>
        Completed,

        /// <summary>The user cancelled the generation.</summary>
        Cancelled,

        /// <summary>A server error, a read timeout or another failure; see ErrorMessage.</summary>
        Error,

        /// <summary>Reading was stopped because a tool call was broken while it streamed.</summary>
        ToolCallAborted
    }

    /// <summary>
    /// Token usage breakdown for a single generation request.
    /// </summary>
    internal class TokenUsageMetadata
    {
        /// <summary>
        /// Total tokens used: prompt tokens + completion tokens.
        /// Null if not provided by the server.
        /// </summary>
        public int? TotalTokens { get; set; }

        /// <summary>
        /// Number of tokens in the input prompt.
        /// Null if not provided by the server.
        /// </summary>
        public int? PromptTokens { get; set; }

        /// <summary>
        /// Number of tokens generated in the completion.
        /// Null if not provided by the server.
        /// </summary>
        public int? CompletionTokens { get; set; }

        /// <summary>
        /// Number of tokens spent on model reasoning.
        /// Only populated for reasoning-capable models (e.g., o1-like models).
        /// Null if model doesn't support extended reasoning or no reasoning was used.
        /// </summary>
        public int? ReasoningTokens { get; set; }

        /// <summary>
        /// Number of prompt tokens served from the provider's cache (cache hit).
        /// Null if not provided by the server.
        /// </summary>
        public int? CachedTokens { get; set; }
    }

    /// <summary>
    /// Represents a single tool call invocation extracted from the stream.
    /// Tool call metadata arrives at the start of tool invocation, arguments stream as JSON fragments.
    /// </summary>
    internal class ToolCallRecord
    {
        /// <summary>
        /// Zero-based index for parallel tool calls.
        /// When multiple tools are invoked in one generation, each gets a unique index.
        /// </summary>
        public int Index { get; set; }

        /// <summary>
        /// Unique identifier for this tool call invocation (e.g., "call_abc123").
        /// Used to correlate tool results back to this specific invocation.
        /// </summary>
        public string CallId { get; set; }

        /// <summary>
        /// Function name to invoke (e.g., "search_in_files", "get_code_context").
        /// Determines which tool handler processes this invocation.
        /// </summary>
        public string FunctionName { get; set; }

        /// <summary>
        /// Complete JSON-formatted arguments for this tool call.
        /// Accumulated from streaming JSON fragments during generation.
        /// For invalid/truncated calls this is sanitized to "{}".
        /// </summary>
        public string ArgumentsJson { get; set; }

        /// <summary>
        /// True when the accumulated arguments were not valid JSON and were sanitized to "{}".
        /// </summary>
        public bool IsInvalid { get; set; }

        /// <summary>
        /// Opaque per-call payload (Gemini extra_content) captured from the stream, as a raw JSON string. 
        /// </summary>
        public string ExtraContentJson { get; set; }
    }
}
