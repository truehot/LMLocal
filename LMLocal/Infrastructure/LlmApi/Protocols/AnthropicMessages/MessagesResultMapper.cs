using System;
using LMLocal.Core.Common;
using LMLocal.Core.Models;
using Newtonsoft.Json.Linq;

namespace LMLocal.Infrastructure.LlmApi.Protocols.AnthropicMessages
{
    /// <summary>Maps the stop reason and usage of an Anthropic Messages answer to the shared vocabulary; the stream and the plain answer share it.</summary>
    internal static class MessagesResultMapper
    {
        private const string StopReason = "stop";
        private const string ToolCallsReason = "tool_calls";
        private const string LengthReason = "length";
        private const string ContentFilterReason = "content_filter";
        private const string ErrorReason = "error";
        private const string ContextLengthExceededCode = "context_length_exceeded";
        private const string ContextWindowMessage = "The request exceeded the model context window.";

        /// <summary>Maps a complete response object.</summary>
        public static ProtocolOutcome Map(JObject response)
        {
            return Map(response?["stop_reason"]?.ToString(), response?["stop_details"] as JObject, response?["usage"] as JObject);
        }

        /// <summary>Maps the values the stream collected before message_stop; a stop reason the protocol does not know becomes an error named by it.</summary>
        public static ProtocolOutcome Map(string stopReason, JObject stopDetails, JObject usage)
        {
            var outcome = new ProtocolOutcome
            {
                Usage = ReadUsage(usage)
            };

            Resolve(stopReason, stopDetails, outcome);
            return outcome;
        }

        /// <summary>Reads the token counts; the input is the uncached input plus cache read plus cache write. Null when there are none.</summary>
        private static TokenUsageMetadata ReadUsage(JObject usage)
        {
            if (usage == null)
                return null;

            int? cacheRead = ProtocolJson.ReadInt(usage["cache_read_input_tokens"]);
            int? prompt = Sum(
                ProtocolJson.ReadInt(usage["input_tokens"]),
                cacheRead,
                ProtocolJson.ReadInt(usage["cache_creation_input_tokens"]));
            int? completion = ProtocolJson.ReadInt(usage["output_tokens"]);

            if (!prompt.HasValue && !completion.HasValue)
                return null;

            return new TokenUsageMetadata
            {
                TotalTokens = Sum(prompt, completion),
                PromptTokens = prompt,
                CompletionTokens = completion,
                ReasoningTokens = ProtocolJson.ReadInt((usage["output_tokens_details"] as JObject)?["thinking_tokens"]),
                CachedTokens = cacheRead
            };
        }

        private static void Resolve(string stopReason, JObject stopDetails, ProtocolOutcome outcome)
        {
            string reason = stopReason?.Trim();

            if (string.Equals(reason, "end_turn", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(reason, "stop_sequence", StringComparison.OrdinalIgnoreCase))
            {
                outcome.FinishReason = StopReason;
                return;
            }

            if (string.Equals(reason, "tool_use", StringComparison.OrdinalIgnoreCase))
            {
                outcome.FinishReason = ToolCallsReason;
                return;
            }

            if (string.Equals(reason, "max_tokens", StringComparison.OrdinalIgnoreCase))
            {
                outcome.FinishReason = LengthReason;
                return;
            }

            if (string.Equals(reason, "model_context_window_exceeded", StringComparison.OrdinalIgnoreCase))
            {
                outcome.FinishReason = ErrorReason;
                outcome.ErrorMessage = ContextWindowMessage;
                outcome.ErrorCode = ContextLengthExceededCode;
                return;
            }

            if (string.Equals(reason, "refusal", StringComparison.OrdinalIgnoreCase))
            {
                LogRefusal(stopDetails);
                outcome.FinishReason = ContentFilterReason;
                return;
            }

            outcome.FinishReason = ErrorReason;
            outcome.ErrorCode = reason;
            outcome.ErrorMessage = string.IsNullOrWhiteSpace(reason)
                ? "The response ended without a stop reason."
                : "The response stopped: " + reason + ".";
        }

        private static void LogRefusal(JObject details)
        {
            if (details == null)
                return;

            InternalLogger.Info($"MessagesResultMapper: refusal category={details["category"]?.ToString() ?? "-"}, explanation={details["explanation"]?.ToString() ?? "-"}");
        }

        private static int? Sum(params int?[] values)
        {
            int? sum = null;

            foreach (var value in values)
            {
                if (value.HasValue)
                    sum = (sum ?? 0) + value.Value;
            }

            return sum;
        }
    }
}
