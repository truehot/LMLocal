using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Application.Chat;
using LMLocal.Core.Common;
using LMLocal.Core.Models;

namespace LMLocal.Application.ChatSession
{
    /// <summary>
    /// Replaces the last exchange for Regenerate and Edit, before the first round of the new answer.
    /// </summary>
    internal sealed class LastExchangeReplacer
    {
        private const int MaxFileErrorsShown = 3;

        private readonly IChatHistoryManager _history;
        private readonly IToolRoundSnapshots _snapshots;

        public LastExchangeReplacer(IChatHistoryManager history, IToolRoundSnapshots snapshots)
        {
            _history = history ?? throw new ArgumentNullException(nameof(history));
            _snapshots = snapshots ?? throw new ArgumentNullException(nameof(snapshots));
        }

        /// <summary>
        /// Discards the file changes of the last answer and then takes the exchange out of the history: when a file cannot be restored the exchange is still there and can be replaced again.
        /// Returns null when the answer can start, also for a request that replaces nothing, and otherwise the reason it cannot.
        /// </summary>
        public async Task<string> ReplaceAsync(GenerateStreamContext context, string newRequestId, CancellationToken ct)
        {
            if (string.IsNullOrEmpty(context.ReplaceLast))
                return null;

            if (!ReplaceLastModes.TryGetKeepUserMessage(context.ReplaceLast, out bool keepUserMessage))
            {
                InternalLogger.Warn($"LastExchangeReplacer: Unknown replaceLast '{context.ReplaceLast}' ignored.");
                return null;
            }

            var exchange = _history.CheckLastExchange(context.ReplaceLastPrompt);
            if (exchange.Outcome != TruncateLastExchangeOutcome.Replaced)
                return DescribeRefusal(exchange.Outcome);

            try
            {
                await _snapshots.DiscardReplacedRequestAsync(exchange.ReplacedRequestId, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ct.IsCancellationRequested)
            {
                InternalLogger.Info($"LastExchangeReplacer: Stopped while the file changes of the replaced answer were discarded ({ex.Message}).");
                return "Stopped. The previous response stays, some of its file changes may already be discarded.";
            }
            catch (Exception ex)
            {
                InternalLogger.Error("LastExchangeReplacer: cannot discard the file changes of the replaced answer", ex);
                return "The file changes of the replaced response could not be discarded: " + DescribeFileErrors(ex) + " The new response is not started.";
            }

            var replacement = await _history
                .TruncateLastExchangeAsync(keepUserMessage, context.ReplaceLastPrompt, newRequestId)
                .ConfigureAwait(false);

            if (replacement.Outcome != TruncateLastExchangeOutcome.Replaced)
                return DescribeRefusal(replacement.Outcome);

            InternalLogger.Info($"LastExchangeReplacer: Replaced the last exchange (replaceLast={context.ReplaceLast}) before the first round.");
            return null;
        }

        private static string DescribeRefusal(TruncateLastExchangeOutcome outcome)
        {
            InternalLogger.Info($"LastExchangeReplacer: The last exchange was not replaced ({outcome}).");

            return outcome == TruncateLastExchangeOutcome.OutOfSync
                ? "The chat is out of sync with the history. Nothing was changed."
                : "The last prompt cannot be asked again. Nothing was changed.";
        }

        /// <summary>Names the files that could not be restored, at most <see cref="MaxFileErrorsShown"/> of them.</summary>
        private static string DescribeFileErrors(Exception ex)
        {
            if (!(ex is AggregateException aggregate) || aggregate.InnerExceptions.Count == 0)
                return ex.Message;

            string text = string.Join(" ", aggregate.InnerExceptions.Take(MaxFileErrorsShown).Select(e => e.Message));
            int more = aggregate.InnerExceptions.Count - MaxFileErrorsShown;

            return more > 0 ? text + $" And {more} more." : text;
        }
    }
}
