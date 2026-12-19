using LMLocal.Core.Exceptions;
using LMLocal.Core.Models;

namespace LMLocal.Infrastructure.LlmApi.Protocols
{
    /// <summary>Format-free outcome of one answer: why it ended, what it cost and what went wrong.</summary>
    internal sealed class ProtocolOutcome
    {
        /// <summary>Stop reason in the shared vocabulary: "stop", "length", "tool_calls", "content_filter" or "error".</summary>
        public string FinishReason { get; set; }

        /// <summary>Token usage of the answer, or null when it carried none.</summary>
        public TokenUsageMetadata Usage { get; set; }

        /// <summary>Error text of a failed or unexpectedly ended answer; null otherwise.</summary>
        public string ErrorMessage { get; set; }

        /// <summary>Provider error type, when given.</summary>
        public string ErrorType { get; set; }

        /// <summary>Provider error code, when given.</summary>
        public string ErrorCode { get; set; }

        /// <summary>True when the answer ended with an error.</summary>
        public bool IsError => !string.IsNullOrEmpty(ErrorMessage);

        /// <summary>Failure of a complete answer as the exception the compaction path already understands: provider code and text.</summary>
        public ApiException ToException()
        {
            return new ApiException(new ApiErrorInfo
            {
                Message = ErrorMessage,
                RawCode = ErrorCode,
                Type = ErrorType
            });
        }
    }
}
