namespace LMLocal.Application.Chat
{
    /// <summary>Outcome of dropping the last exchange from the history.</summary>
    internal enum TruncateLastExchangeOutcome
    {
        /// <summary>The history was replaced, or can be when it was only checked; the prompt can be answered again.</summary>
        Replaced,

        /// <summary>There is no user message, or it is a service message the model cannot be asked again.</summary>
        NothingToReplace,

        /// <summary>The last user message is not the prompt the UI was showing; nothing was changed.</summary>
        OutOfSync
    }

    /// <summary>Outcome of dropping the last exchange and the request the dropped exchange belonged to.</summary>
    internal sealed class TruncateLastExchangeResult
    {
        /// <summary>What happened to the history.</summary>
        public TruncateLastExchangeOutcome Outcome { get; }

        /// <summary>Id of the request that produced the replaced answer; null when the user message carries none (a chat of an earlier version).</summary>
        public string ReplacedRequestId { get; }

        public TruncateLastExchangeResult(TruncateLastExchangeOutcome outcome, string replacedRequestId = null)
        {
            Outcome = outcome;
            ReplacedRequestId = replacedRequestId;
        }
    }
}
