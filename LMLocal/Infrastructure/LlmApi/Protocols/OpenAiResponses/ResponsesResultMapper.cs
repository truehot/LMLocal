using System;
using LMLocal.Core.Models;
using Newtonsoft.Json.Linq;

namespace LMLocal.Infrastructure.LlmApi.Protocols.OpenAiResponses
{
    /// <summary>Reads the response object of a completed, incomplete or failed answer: stop reason, usage and error.</summary>
    internal static class ResponsesResultMapper
    {
        /// <summary>Status of a finished answer.</summary>
        public const string CompletedStatus = "completed";

        /// <summary>Status of an answer cut off before its end.</summary>
        public const string IncompleteStatus = "incomplete";

        /// <summary>Status of an answer that ended with an error.</summary>
        public const string FailedStatus = "failed";

        private const string StopReason = "stop";
        private const string ToolCallsReason = "tool_calls";
        private const string LengthReason = "length";
        private const string ContentFilterReason = "content_filter";
        private const string ErrorReason = "error";
        private const string GenericError = "The provider reported an error without a description.";

        /// <summary>Maps a response object; the stream passes the status of its terminal event and whether it saw a function call, because the object may lack both.</summary>
        public static ProtocolOutcome Map(JObject response, string eventStatus = null, bool sawToolCalls = false)
        {
            var outcome = new ProtocolOutcome
            {
                Usage = ReadUsage(response)
            };

            string status = eventStatus ?? response?["status"]?.ToString();

            if (string.Equals(status, FailedStatus, StringComparison.OrdinalIgnoreCase) || response?["error"] is JObject)
            {
                ReadError(response?["error"] as JObject, outcome);
                outcome.FinishReason = ErrorReason;
                return outcome;
            }

            if (string.Equals(status, IncompleteStatus, StringComparison.OrdinalIgnoreCase) || response?["incomplete_details"] is JObject)
            {
                ReadIncomplete(response?["incomplete_details"] as JObject, outcome);
                return outcome;
            }

            outcome.FinishReason = sawToolCalls || HasFunctionCall(response?["output"] as JArray) ? ToolCallsReason : StopReason;
            return outcome;
        }

        /// <summary>Reads the token counts of the answer; null when the object carries no usage.</summary>
        public static TokenUsageMetadata ReadUsage(JObject response)
        {
            var usage = response?["usage"] as JObject;
            if (usage == null)
                return null;

            return new TokenUsageMetadata
            {
                TotalTokens = ProtocolJson.ReadInt(usage["total_tokens"]),
                PromptTokens = ProtocolJson.ReadInt(usage["input_tokens"]),
                CompletionTokens = ProtocolJson.ReadInt(usage["output_tokens"]),
                ReasoningTokens = ProtocolJson.ReadInt((usage["output_tokens_details"] as JObject)?["reasoning_tokens"]),
                CachedTokens = ProtocolJson.ReadInt((usage["input_tokens_details"] as JObject)?["cached_tokens"])
            };
        }

        private static void ReadError(JObject error, ProtocolOutcome outcome)
        {
            outcome.ErrorMessage = error?["message"]?.ToString();
            outcome.ErrorType = error?["type"]?.ToString();
            outcome.ErrorCode = error?["code"]?.ToString();

            if (string.IsNullOrWhiteSpace(outcome.ErrorMessage))
                outcome.ErrorMessage = GenericError;
        }

        private static void ReadIncomplete(JObject details, ProtocolOutcome outcome)
        {
            string reason = details?["reason"]?.ToString();

            if (string.Equals(reason, "max_output_tokens", StringComparison.OrdinalIgnoreCase))
            {
                outcome.FinishReason = LengthReason;
                return;
            }

            if (string.Equals(reason, "content_filter", StringComparison.OrdinalIgnoreCase))
            {
                outcome.FinishReason = ContentFilterReason;
                return;
            }

            outcome.FinishReason = ErrorReason;
            outcome.ErrorMessage = string.IsNullOrWhiteSpace(reason)
                ? "The response was incomplete."
                : "The response was incomplete: " + reason + ".";
            outcome.ErrorCode = reason;
        }

        private static bool HasFunctionCall(JArray output)
        {
            if (output == null)
                return false;

            foreach (var token in output)
            {
                if (token is JObject item && string.Equals(item["type"]?.ToString(), "function_call", StringComparison.Ordinal))
                    return true;
            }

            return false;
        }
    }
}
