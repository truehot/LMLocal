using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Application.ChatSession;
using LMLocal.Core.Common;
using LMLocal.Core.Models;

namespace LMLocal.Application.Chat
{
    /// <summary>
    /// Application-level use cases that manipulate the current chat history/session:
    /// resetting the history and summarizing+compacting it.
    /// </summary>
    internal interface IChatHistoryService
    {
        /// <summary>
        /// True when the chat on screen stays when a solution is opened: it belongs to the open solution, or it was started without one and the user has written in it or chosen it.
        /// </summary>
        bool KeepsChatInOpenSolution();

        /// <summary>
        /// Resets the current chat history using the given action ("none", "last-prompt", "last-exchange"); a session that is still finishing is waited for, and false means the history was not reset.
        /// </summary>
        Task<bool> ResetHistoryAsync(string action);

        /// <summary>
        /// Summarizes the current history via the given model and replaces it with a compact summary pair; an unsuccessful outcome (cancelled, empty or failed) leaves the history as it was.
        /// </summary>
        Task<SummarizeOutcome> SummarizeAndCompactAsync(string modelId);

        /// <summary>Cancels the running manual summarization; does nothing when none is running.</summary>
        void CancelSummarize();
    }

    /// <summary>
    /// Outcome of the manual Summarize: whether the summary replaced the history, and the tokens and the time it cost.
    /// </summary>
    internal sealed class SummarizeOutcome
    {
        private static readonly SummarizeOutcome FailedInstance = new SummarizeOutcome(false, null, 0);

        public SummarizeOutcome(bool success, TokenUsageMetadata usage, long durationMs)
        {
            Success = success;
            Usage = usage;
            DurationMs = durationMs;
        }

        /// <summary>Outcome of a summary that did not replace the history.</summary>
        public static SummarizeOutcome Failed
        {
            get { return FailedInstance; }
        }

        /// <summary>True when the history in memory was replaced by the summary.</summary>
        public bool Success { get; }

        /// <summary>Tokens of the summary with the total filled from prompt and completion when the provider reported none; null when the summary has no usage.</summary>
        public TokenUsageMetadata Usage { get; }

        /// <summary>Time from the start of the first attempt to the end of the last one, in milliseconds.</summary>
        public long DurationMs { get; }
    }

    internal class ChatHistoryService : IChatHistoryService
    {
        private readonly IChatHistoryManager _chatHistoryManager;
        private readonly IHistoryCompactor _historyCompactor;
        private readonly ISessionManager _sessionManager;
        private readonly object _summarizeLock = new object();
        private CancellationTokenSource _summarizeCts;

        public ChatHistoryService(
            IChatHistoryManager chatHistoryManager,
            IHistoryCompactor historyCompactor,
            ISessionManager sessionManager)
        {
            _chatHistoryManager = chatHistoryManager ?? throw new ArgumentNullException(nameof(chatHistoryManager));
            _historyCompactor = historyCompactor ?? throw new ArgumentNullException(nameof(historyCompactor));
            _sessionManager = sessionManager ?? throw new ArgumentNullException(nameof(sessionManager));
        }

        /// <summary>
        /// True when the chat on screen stays when a solution is opened.
        /// </summary>
        public bool KeepsChatInOpenSolution()
        {
            return _chatHistoryManager.KeepsChatInOpenSolution();
        }

        /// <summary>
        /// Resets the chat history with the specified action.
        /// </summary>
        public async Task<bool> ResetHistoryAsync(string action)
        {
            try
            {
                if (_sessionManager.IsSessionRunning && !await _sessionManager.WaitForSessionEndAsync().ConfigureAwait(false))
                {
                    InternalLogger.Info("ResetHistoryAsync: Cannot reset while session is running");
                    return false;
                }

                switch (action)
                {
                    case "last-prompt":
                        await _chatHistoryManager.MoveLastExchangeToNewSessionAsync().ConfigureAwait(false);
                        InternalLogger.Info("ResetHistoryAsync: Moved last exchange to new session");
                        break;
                    case "last-exchange":
                        await _chatHistoryManager.ConsolidateLastExchangeAsync().ConfigureAwait(false);
                        InternalLogger.Info("ResetHistoryAsync: Consolidated last exchange");
                        break;
                    default:
                        _chatHistoryManager.Clear();
                        InternalLogger.Info("ResetHistoryAsync: History cleared successfully");
                        break;
                }

                return true;
            }
            catch (Exception ex)
            {
                InternalLogger.Error("ResetHistoryAsync failed", ex);
                return false;
            }
        }

        /// <summary>
        /// Summarizes the current chat history via LLM, then replaces it with a compact user instruction + summary assistant pair; the history is kept when the summary is cancelled, empty or failed.
        /// </summary>
        public async Task<SummarizeOutcome> SummarizeAndCompactAsync(string modelId)
        {
            CancellationTokenSource cts = null;

            try
            {
                if (_sessionManager.IsSessionRunning)
                {
                    InternalLogger.Info("SummarizeAndCompactAsync: Cannot run while session is active");
                    return SummarizeOutcome.Failed;
                }

                if (string.IsNullOrWhiteSpace(modelId))
                {
                    InternalLogger.Info("SummarizeAndCompactAsync: No active model");
                    return SummarizeOutcome.Failed;
                }

                var snapshot = _chatHistoryManager.GetHistoryCopy();
                if (snapshot.Count == 0)
                {
                    _chatHistoryManager.Clear();
                    return new SummarizeOutcome(true, null, 0);
                }

                cts = new CancellationTokenSource();
                lock (_summarizeLock)
                {
                    _summarizeCts = cts;
                }

                var summary = await _historyCompactor.SummarizeAsync(snapshot, modelId, cts.Token).ConfigureAwait(false);

                if (cts.IsCancellationRequested)
                {
                    InternalLogger.Info("SummarizeAndCompactAsync: Cancelled, history unchanged");
                    return SummarizeOutcome.Failed;
                }

                if (summary == null || string.IsNullOrWhiteSpace(summary.Text))
                {
                    InternalLogger.Warn("SummarizeAndCompactAsync: Empty summary, history unchanged");
                    return SummarizeOutcome.Failed;
                }

                DateTime now = DateTime.UtcNow;
                var summaryMessages = new List<ChatMessage>
                {
                    new ChatMessage("user", ChatMessagePlaceholders.SummaryRequest) { Timestamp = now },
                    new ChatMessage("assistant", summary.Text) { Timestamp = now, ModelId = modelId }
                };

                await _chatHistoryManager.ClearAndSaveMessagesAsync(summaryMessages).ConfigureAwait(false);
                InternalLogger.Info("SummarizeAndCompactAsync: History summarized and compacted");
                return new SummarizeOutcome(true, summary.Usage, summary.DurationMs);
            }
            catch (OperationCanceledException)
            {
                InternalLogger.Info("SummarizeAndCompactAsync: Cancelled, history unchanged");
                return SummarizeOutcome.Failed;
            }
            catch (Exception ex)
            {
                InternalLogger.Error("SummarizeAndCompactAsync failed, history unchanged", ex);
                return SummarizeOutcome.Failed;
            }
            finally
            {
                if (cts != null)
                {
                    lock (_summarizeLock)
                    {
                        if (_summarizeCts == cts)
                            _summarizeCts = null;
                    }

                    cts.Dispose();
                }
            }
        }

        /// <summary>Cancels the running manual summarization; does nothing when none is running.</summary>
        public void CancelSummarize()
        {
            CancellationTokenSource cts;
            lock (_summarizeLock)
            {
                cts = _summarizeCts;
            }

            if (cts == null)
                return;

            try
            {
                cts.Cancel();
            }
            catch (ObjectDisposedException)
            {
                InternalLogger.Info("CancelSummarize: the summarization already finished");
            }
        }
    }
}
