using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Application.ChatSessionStream;
using LMLocal.Application.Usage;
using LMLocal.Core.Common;
using LMLocal.Core.Exceptions;
using LMLocal.Core.Models;
using LMLocal.Core.Models.Usage;
using LMLocal.Infrastructure.LlmApi;
using LMLocal.Infrastructure.ModelsConfig;


namespace LMLocal.Application.Chat
{
    /// <summary>
    /// Outcome of a forced compaction performed in the middle of a session.
    /// </summary>
    internal enum CompactionOutcome
    {
        /// <summary>History was replaced; the retry is worth sending.</summary>
        Success,

        /// <summary>Nothing could be compacted; the retry must not be sent.</summary>
        NothingChanged,

        /// <summary>Compaction is not possible (gate disabled, empty summary, summarizer failure).</summary>
        Failed,

        /// <summary>Cancelled by the user.</summary>
        Cancelled
    }

    /// <summary>
    /// Work prepared for the summary that follows an answer: what is summarized, what stays verbatim, and the budget both were checked against.
    /// </summary>
    internal sealed class AfterAnswerCompaction
    {
        public AfterAnswerCompaction(
            string modelId, Guid? sessionId, IReadOnlyList<ChatMessage> toSummarize, IReadOnlyList<ChatMessage> remainder, ContextBudget budget, int expectedSize)
        {
            ModelId = modelId;
            SessionId = sessionId;
            ToSummarize = toSummarize;
            Remainder = remainder;
            Budget = budget;
            ExpectedSize = expectedSize;
        }

        /// <summary>Model the summary is requested on.</summary>
        public string ModelId { get; }

        /// <summary>Session the plan was prepared for; the summary is never applied to another one.</summary>
        public Guid? SessionId { get; }

        /// <summary>Messages that go into the summary, in chronological order.</summary>
        public IReadOnlyList<ChatMessage> ToSummarize { get; }

        /// <summary>Messages kept verbatim after the summary.</summary>
        public IReadOnlyList<ChatMessage> Remainder { get; }

        /// <summary>Budget of the window the remainder and the summary were fitted into.</summary>
        public ContextBudget Budget { get; }

        /// <summary>Size the history had when the plan was prepared.</summary>
        public int ExpectedSize { get; }
    }

    /// <summary>
    /// Responsible for compacting (summarizing) conversation history.
    /// </summary>
    internal interface IHistoryCompactor
    {
        /// <summary>
        /// Prepares the compaction that follows an answer: prunes old tool results in memory, and when the history still is over the threshold returns the plan of the summary call, or null when no summary is needed.
        /// </summary>
        Task<AfterAnswerCompaction> PrepareAfterAnswerAsync(string modelId, CancellationToken ct);

        /// <summary>
        /// Runs the summary of a prepared plan, replaces the history and writes it as a new session; returns the applied summary, or null when a failure kept the previous history.
        /// </summary>
        Task<SummaryResult> CompactAfterAnswerAsync(AfterAnswerCompaction plan, CancellationToken ct);

        /// <summary>
        /// True when history compaction is enabled in settings.
        /// </summary>
        bool IsCompactionEnabled();

        /// <summary>
        /// Context window of the active model when it is known (provider error or active model), otherwise null.
        /// </summary>
        int? GetKnownContext();

        /// <summary>
        /// Compacts history after a provider reported a context overflow, so the request can be retried.
        /// </summary>
        Task<(CompactionOutcome Outcome, IReadOnlyList<ChatMessage> Messages)> CompactForcedAsync(string modelId, int attempt, CancellationToken ct);

        /// <summary>
        /// Summarizes the given history into a brief text, keeping only user/assistant roles; null when there is no summary.
        /// </summary>
        Task<SummaryResult> SummarizeAsync(IReadOnlyList<ChatMessage> history, string modelId, CancellationToken ct);
    }

    /// <summary>
    /// A summary that was produced, with the tokens and the time it cost; null instead of this object means that there is no summary.
    /// </summary>
    internal sealed class SummaryResult
    {
        public SummaryResult(string text, TokenUsageMetadata usage, long durationMs)
        {
            Text = text;
            Usage = usage;
            DurationMs = durationMs;
        }

        /// <summary>Text of the summary.</summary>
        public string Text { get; }

        /// <summary>Tokens of the successful attempt, with the total filled from prompt and completion when the provider reported none; null when the response carried no usage.</summary>
        public TokenUsageMetadata Usage { get; }

        /// <summary>Time from the start of the first attempt to the end of the last one, in milliseconds.</summary>
        public long DurationMs { get; }
    }

    internal class HistoryCompactor : IHistoryCompactor
    {
        /// <summary>Share of the messages that is at least summarized; the sizes of the window live in <see cref="ContextBudget"/>.</summary>
        private const double CompactionThresholdRatio = 0.8;

        /// <summary>
        /// Newest rounds of the current tool cycle that are never compressed below stage A on the first attempt.
        /// </summary>
        private const int KeepRecentRounds = 3;

        /// <summary>Longest summary requested from the model, in words.</summary>
        private const int MaxSummaryWords = 1500;

        /// <summary>Tokens the output budget grants per requested summary word.</summary>
        private const int TokensPerSummaryWord = 3;

        /// <summary>
        /// System prompt used for every history summarization (both automatic compaction and manual summarize).
        /// </summary>
        private const string SummarySystemPrompt =
            "Summarize this conversation briefly so I can continue it in a new session.\r\n\r\nPreserve key decisions, the main goal, current state, next step, unresolved questions, and important failed approaches.\r\n\r\nCopy all code blocks completely intact, preserving their exact content and formatting. Preserve exact error messages, file paths, commands, and identifiers.\r\n\r\nOutput only the summary; do not continue the conversation.";

        /// <summary>
        /// System prompt for a forced summary inside the same session; unlike <see cref="SummarySystemPrompt"/> it must not copy code blocks, otherwise the summary can be as large as its input.
        /// </summary>
        private const string ForcedSummarySystemPromptTemplate =
            "You compress a fragment of a longer conversation that continues in this same session.\r\n" +
            "The fragment below is everything you receive; it is not the whole conversation.\r\n\r\n" +
            "Preserve:\r\n" +
            "- the main goal and essential context;\r\n" +
            "- key decisions and why they were made;\r\n" +
            "- current state and progress, including which files were already created or modified;\r\n" +
            "- failed approaches and why they failed;\r\n" +
            "- the exact next step and unresolved questions.\r\n\r\n" +
            "Rules:\r\n" +
            "- Preserve exact error messages, file paths, commands, and identifiers verbatim.\r\n" +
            "- Do not reproduce large code blocks. Refer to code by file path and symbol name.\r\n" +
            "- Do not invent information. If the next step is not stated, write: \"next step: not stated\".\r\n" +
            "- Keep the summary concise: at most ~{0} words.\r\n" +
            "- Write the summary in the same language as the conversation.\r\n\r\n" +
            "Output only the summary; do not continue the conversation.";

        /// <summary>
        /// User message that carries the forced summary in the compacted history.
        /// </summary>
        private const string ForcedSummaryUserPlaceholder = ChatMessagePlaceholders.ForcedSummaryUser;

        /// <summary>
        /// Opens the summary of the work already done on the current prompt.
        /// </summary>
        private const string ProgressPrefix = "Progress so far: ";

        /// <summary>Reasoning effort a summary call sends when the model profile sets one and no provider policy overrides it; LM Studio maps it to reasoning "off".</summary>
        private const string DefaultSummaryReasoningEffort = "none";

        /// <summary>
        /// Longest time the end-of-session summary may take, including its retry; tests may shorten it.
        /// </summary>
        internal TimeSpan SummaryTimeout { get; set; } = TimeSpan.FromSeconds(120);

        /// <summary>
        /// Prompt of the forced summarizer, exposed so the budget can subtract its real size from the summary input.
        /// </summary>
        internal static string ForcedSummaryPromptForBudget
        {
            get { return FormatForcedSummaryPrompt(MaxSummaryWords * TokensPerSummaryWord); }
        }

        private readonly IChatHistoryManager _history;
        private readonly IOpenApiAdapter _openApiAdapter;
        private readonly ISettingsManager _settingsManager;
        private readonly IActiveModelContext _activeModelContext;
        private readonly IContextCalibration _calibration;
        private readonly IModelsConfigManager _modelsConfigManager;
        private readonly IUsageRecorder _usageRecorder;
        private readonly IProviderPolicy _providerPolicy;
        private Guid? _failedSummarySessionId;
        private string _failedSummaryModelId;
        private bool _summaryFailureRecorded;

        public HistoryCompactor(
            IChatHistoryManager history,
            IOpenApiAdapter openApiAdapter,
            ISettingsManager settingsManager,
            IActiveModelContext activeModelContext,
            IContextCalibration calibration = null,
            IModelsConfigManager modelsConfigManager = null,
            IUsageRecorder usageRecorder = null,
            IProviderPolicy providerPolicy = null)
        {
            _history = history ?? throw new ArgumentNullException(nameof(history));
            _openApiAdapter = openApiAdapter ?? throw new ArgumentNullException(nameof(openApiAdapter));
            _settingsManager = settingsManager ?? throw new ArgumentNullException(nameof(settingsManager));
            _activeModelContext = activeModelContext ?? throw new ArgumentNullException(nameof(activeModelContext));
            _calibration = calibration ?? new ContextCalibration();
            _modelsConfigManager = modelsConfigManager;
            _usageRecorder = usageRecorder;
            _providerPolicy = providerPolicy;
        }

        /// <summary>
        /// Context window of the active model when it is known (provider error or active model), otherwise null.
        /// </summary>
        public int? GetKnownContext()
        {
            int? fromError = _calibration?.ErrorContextLength;
            if (fromError.HasValue && fromError.Value > 0)
                return fromError;

            int fromActiveModel = _activeModelContext?.MaxContextLength ?? 0;

            return fromActiveModel > 0 ? fromActiveModel : (int?)null;
        }

        /// <summary>
        /// Prepares the compaction that follows an answer: prunes old tool results in memory, and when the history still is over the threshold returns the plan of the summary call, or null when no summary is needed.
        /// </summary>
        public async Task<AfterAnswerCompaction> PrepareAfterAnswerAsync(string modelId, CancellationToken ct)
        {
            try
            {
                if (!IsCompactionEnabled())
                    return null;

                if (!GetKnownContext().HasValue)
                    return null;

                ct.ThrowIfCancellationRequested();

                Guid? sessionId = _history.CurrentSessionId;
                var snapshot = _history.GetHistoryCopy();
                if (snapshot == null || snapshot.Count == 0)
                    return null;

                var budget = await GetBudgetAsync(modelId, ct).ConfigureAwait(false);

                if (budget.HistoryThreshold <= 0)
                {
                    InternalLogger.Info($"After-answer compaction: the fixed overhead leaves no history threshold in the {budget.ContextLength}-token window; skipping.");
                    return null;
                }

                if (!IsOverThreshold(EnvelopeEstimator.Estimate(snapshot, null), budget))
                    return null;

                int lightTarget = budget.HistoryTarget;

                var pruned = ToolHistoryPruner.Prune(
                    snapshot,
                    new PruneOptions(),
                    EnvelopeEstimator.EstimateMessage,
                    lightTarget,
                    budget.Real);

                var working = pruned.Messages;

                if (pruned.PrunedCount > 0)
                {
                    if (_history.CurrentSessionId != sessionId || !_history.ReplaceHistoryInMemory(working, snapshot.Count))
                    {
                        InternalLogger.Info("After-answer compaction: the history changed during pruning, skipping.");
                        return null;
                    }

                    if (!IsOverThreshold(EnvelopeEstimator.Estimate(working, null), budget))
                    {
                        InternalLogger.Info($"After-answer compaction: pruned {pruned.PrunedCount} message(s); the history is now below the threshold.");
                        return null;
                    }
                }

                if (budget.HistoryThreshold < ContextBudget.MinHistoryThreshold)
                {
                    InternalLogger.Info($"After-answer compaction: the history threshold {budget.HistoryThreshold} is below {ContextBudget.MinHistoryThreshold} tokens; no summary after the answer.");
                    return null;
                }

                if (IsSummaryBlocked(modelId))
                {
                    InternalLogger.Info("After-answer compaction: the summary already failed in this session and model; skipping.");
                    return null;
                }

                if (budget.SummaryOutput < ContextBudget.MinSummaryOutput)
                {
                    InternalLogger.Info($"After-answer compaction: summary budget {budget.SummaryOutput} is too small; skipping.");
                    return null;
                }

                int summaryRoom = budget.SummaryOutput + budget.Real(EnvelopeEstimator.Estimate(SummaryPair(string.Empty), null));
                int remainderTarget = Math.Min(
                    budget.HistoryTarget,
                    Math.Min(budget.HistoryLimit - summaryRoom, budget.HistoryThreshold - summaryRoom - 1));
                if (remainderTarget < 0)
                {
                    InternalLogger.Info("After-answer compaction: no room left for the remainder next to the summary; skipping.");
                    return null;
                }

                var suffixTokens = new int[working.Count + 1];
                for (int i = working.Count - 1; i >= 0; i--)
                    suffixTokens[i] = suffixTokens[i + 1] + EnvelopeEstimator.EstimateMessage(working[i]);

                int minIndex = (int)(working.Count * CompactionThresholdRatio);
                int cut = ConversationSegmenter.FindSummaryCut(
                    working,
                    minIndex,
                    index => budget.Real(suffixTokens[index]) <= remainderTarget);

                if (cut <= 0)
                {
                    InternalLogger.Info("After-answer compaction: no user boundary leaves a remainder that fits; skipping.");
                    return null;
                }

                var toSummarize = new List<ChatMessage>(cut);
                for (int i = 0; i < cut; i++)
                    toSummarize.Add(working[i]);

                var remainder = new List<ChatMessage>(working.Count - cut);
                for (int i = cut; i < working.Count; i++)
                    remainder.Add(working[i]);

                return new AfterAnswerCompaction(modelId, sessionId, toSummarize, remainder, budget, snapshot.Count);
            }
            catch (OperationCanceledException)
            {
                InternalLogger.Info("After-answer compaction preparation cancelled.");
                return null;
            }
            catch (Exception ex)
            {
                InternalLogger.Error("After-answer compaction preparation failed", ex);
                return null;
            }
        }

        /// <summary>
        /// Runs the summary of a prepared plan, replaces the history and writes it as a new session; returns the applied summary, or null when a failure kept the previous history.
        /// </summary>
        public async Task<SummaryResult> CompactAfterAnswerAsync(AfterAnswerCompaction plan, CancellationToken ct)
        {
            if (plan == null)
                return null;

            try
            {
                SummaryResult result;

                using (var timeoutCts = new CancellationTokenSource(SummaryTimeout))
                using (var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token))
                {
                    result = await SummarizeBoundedAsync(
                            plan.ToSummarize, plan.ModelId, plan.Budget, linkedCts.Token, ct, timeoutCts.Token)
                        .ConfigureAwait(false);
                }

                string summary = result?.Text;

                if (string.IsNullOrWhiteSpace(summary))
                {
                    InternalLogger.Warn("After-answer compaction produced no usable summary; keeping the previous history.");
                    MarkSummaryFailed(plan);
                    return null;
                }

                summary = summary.Trim();

                int remainderTokens = EnvelopeEstimator.Estimate(plan.Remainder, null);
                int before = EnvelopeEstimator.Estimate(plan.ToSummarize, null) + remainderTokens;
                int after = EnvelopeEstimator.Estimate(SummaryPair(summary), null) + remainderTokens;

                if (after >= before || IsOverThreshold(after, plan.Budget) || plan.Budget.Real(after) > plan.Budget.HistoryLimit)
                {
                    InternalLogger.Warn("After-answer compaction: the history with the summary still does not fit the budget; keeping the previous history.");
                    MarkSummaryFailed(plan);
                    return null;
                }

                if (_history.CurrentSessionId != plan.SessionId)
                {
                    InternalLogger.Info("After-answer compaction: another session was opened during the summary, skipping replacement.");
                    return null;
                }

                if (!await _history.ReplaceHistoryAndPersistAsync(summary, plan.Remainder, plan.ExpectedSize, plan.ModelId).ConfigureAwait(false))
                {
                    InternalLogger.Warn("After-answer compaction: history size changed during the summary, skipping replacement.");
                    MarkSummaryFailed(plan);
                    return null;
                }

                _summaryFailureRecorded = false;
                _failedSummarySessionId = null;
                _failedSummaryModelId = null;
                return result;
            }
            catch (OperationCanceledException)
            {
                InternalLogger.Info("After-answer compaction cancelled.");
                MarkSummaryFailed(plan);
                return null;
            }
            catch (Exception ex)
            {
                InternalLogger.Error("After-answer compaction failed", ex);
                MarkSummaryFailed(plan);
                return null;
            }
        }

        /// <summary>
        /// True when the history reached the compaction threshold: the threshold share of the window with the fixed overhead taken out.
        /// </summary>
        private static bool IsOverThreshold(int estimatedHistoryTokens, ContextBudget budget)
        {
            return budget.Real(estimatedHistoryTokens) >= budget.HistoryThreshold;
        }

        /// <summary>
        /// True when a summary already failed in this session and model, so no further summary is attempted.
        /// </summary>
        private bool IsSummaryBlocked(string modelId)
        {
            return _summaryFailureRecorded
                && _failedSummarySessionId == _history.CurrentSessionId
                && string.Equals(_failedSummaryModelId, modelId, StringComparison.Ordinal);
        }

        /// <summary>
        /// Remembers the session and model whose summary failed; a new session or another model allows summaries again.
        /// </summary>
        private void MarkSummaryFailed(AfterAnswerCompaction plan)
        {
            _summaryFailureRecorded = true;
            _failedSummarySessionId = plan.SessionId;
            _failedSummaryModelId = plan.ModelId;
        }

        /// <summary>
        /// The two messages that carry an after-answer summary in the history, to measure what it costs.
        /// </summary>
        private static ChatMessage[] SummaryPair(string summary)
        {
            return new[]
            {
                new ChatMessage("user", ChatMessagePlaceholders.SummaryRequest),
                new ChatMessage("assistant", summary)
            };
        }


        public async Task<SummaryResult> SummarizeAsync(IReadOnlyList<ChatMessage> history, string modelId, CancellationToken ct)
        {
            if (history == null || history.Count == 0)
                return null;

            try
            {
                var summary = await SummarizeCoreAsync(history, modelId, SummarySystemPrompt, ct).ConfigureAwait(false);

                if (summary != null)
                    return summary;

                InternalLogger.Warn("SummarizeAsync: produced empty summary.");
                return null;
            }
            catch (OperationCanceledException)
            {
                InternalLogger.Info("SummarizeAsync cancelled.");
                return null;
            }
            catch (Exception ex)
            {
                InternalLogger.Error("SummarizeAsync failed", ex);
                return null;
            }
        }

        /// <summary>
        /// True when history compaction is enabled in settings.
        /// </summary>
        public bool IsCompactionEnabled()
        {
            return _settingsManager?.Current?.EnableHistoryCompaction ?? false;
        }

        /// <summary>
        /// Compacts history after a provider reported a context overflow.
        /// </summary>
        public async Task<(CompactionOutcome Outcome, IReadOnlyList<ChatMessage> Messages)> CompactForcedAsync(string modelId, int attempt, CancellationToken ct)
        {
            if (!IsCompactionEnabled())
                return (CompactionOutcome.Failed, null);

            try
            {
                ct.ThrowIfCancellationRequested();

                var snapshot = _history.GetHistoryCopy();
                if (snapshot == null || snapshot.Count == 0)
                    return (CompactionOutcome.NothingChanged, null);

                int lastUser = ConversationSegmenter.FindLastUser(snapshot);
                if (lastUser < 0)
                    return (CompactionOutcome.Failed, null);

                var budget = await GetBudgetAsync(modelId, ct).ConfigureAwait(false);
                int historyLimit = budget.HistoryLimit;
                int keepRecentRounds = attempt == 0 ? KeepRecentRounds : 1;

                var pruned = ToolHistoryPruner.Prune(
                    snapshot,
                    new PruneOptions(),
                    EnvelopeEstimator.EstimateMessage,
                    historyLimit,
                    budget.Real);

                var compactedSource = pruned.Messages;
                var rounds = ConversationSegmenter.GetCurrentCycleRounds(compactedSource, lastUser);

                bool hasPast = lastUser > 0;

                int minKeepRounds = rounds.Count == 0 ? 0 : 1;
                int maxKeepRounds = Math.Min(keepRecentRounds, rounds.Count);

                if (CollectCompressible(compactedSource, lastUser, ProtectedStart(rounds, minKeepRounds, compactedSource.Count), hasPast).Count == 0)
                {
                    if (pruned.Fits && pruned.PrunedCount > 0)
                    {
                        InternalLogger.Info($"CompactForcedAsync: nothing to summarize; pruned {pruned.PrunedCount} message(s), fits the budget.");
                        return (CompactionOutcome.Success, compactedSource);
                    }

                    InternalLogger.Info("CompactForcedAsync: nothing to summarize and pruning changed nothing.");
                    return (CompactionOutcome.NothingChanged, null);
                }

                var protectedStarts = new List<int>();

                if (CanKeepUnfinishedAnswer(compactedSource, rounds, lastUser, budget))
                    protectedStarts.Add(lastUser + 1);

                for (int keepRounds = maxKeepRounds; keepRounds >= minKeepRounds; keepRounds--)
                    protectedStarts.Add(ProtectedStart(rounds, keepRounds, compactedSource.Count));

                foreach (int protectedStart in protectedStarts)
                {
                    var compressible = CollectCompressible(compactedSource, lastUser, protectedStart, hasPast);
                    if (compressible.Count == 0)
                        continue;

                    InternalLogger.Info(
                        $"CompactForcedAsync: summarizing {compressible.Count} message(s), {compactedSource.Count - protectedStart} after the prompt kept verbatim.");

                    var summary = await SummarizeBoundedAsync(compressible, modelId, budget, ct).ConfigureAwait(false);

                    if (string.IsNullOrWhiteSpace(summary?.Text))
                    {
                        InternalLogger.Warn("CompactForcedAsync produced empty summary.");
                        return (CompactionOutcome.Failed, null);
                    }

                    var candidate = BuildCompactedResult(
                        compactedSource, lastUser, protectedStart, hasPast, summary.Text.Trim(), modelId);

                    if (candidate != null && budget.Real(EnvelopeEstimator.Estimate(candidate, null)) <= historyLimit)
                        return (CompactionOutcome.Success, candidate);
                }

                var truncated = new List<ChatMessage> { compactedSource[lastUser] };

                if (rounds.Count > 0)
                    truncated.AddRange(compactedSource.Skip(rounds[rounds.Count - 1].Start));

                if (truncated.Count > 1 && budget.Real(EnvelopeEstimator.Estimate(truncated, null)) > historyLimit)
                    truncated = new List<ChatMessage> { compactedSource[lastUser] };

                if (truncated.Count < compactedSource.Count)
                {
                    InternalLogger.Warn(
                        $"CompactForcedAsync: truncated history from {compactedSource.Count} to {truncated.Count} message(s); the current tool cycle was dropped.");
                    return (CompactionOutcome.Success, truncated);
                }

                return (CompactionOutcome.NothingChanged, null);
            }
            catch (OperationCanceledException)
            {
                InternalLogger.Info("CompactForcedAsync cancelled.");
                return (CompactionOutcome.Cancelled, null);
            }
            catch (Exception ex)
            {
                InternalLogger.Error("CompactForcedAsync failed", ex);
                return (CompactionOutcome.Failed, null);
            }
        }

        /// <summary>
        /// True when an answer that was being continued, without tool calls, fits verbatim next to a summary of the past, so the model resumes exactly where it stopped.
        /// </summary>
        private static bool CanKeepUnfinishedAnswer(
            IReadOnlyList<ChatMessage> messages, IReadOnlyList<ConversationRound> rounds, int lastUser, ContextBudget budget)
        {
            if (rounds.Count > 0 || lastUser <= 0 || lastUser + 1 >= messages.Count)
                return false;

            int kept = EnvelopeEstimator.Estimate(messages.Skip(lastUser).ToList(), null)
                + EnvelopeEstimator.EstimateMessage(new ChatMessage("user", ForcedSummaryUserPlaceholder))
                + EnvelopeEstimator.EstimateMessage(new ChatMessage("assistant", string.Empty));

            return budget.Real(kept) + budget.SummaryOutput <= budget.HistoryLimit;
        }

        /// <summary>
        /// First message of the protected window: the newest <paramref name="keepRounds"/> rounds, or a position past the
        /// end of the list when no round is protected, which leaves the whole past as the summary input.
        /// </summary>
        private static int ProtectedStart(IReadOnlyList<ConversationRound> rounds, int keepRounds, int fallbackCount)
        {
            if (keepRounds <= 0 || rounds == null || rounds.Count == 0)
                return fallbackCount;

            return rounds[rounds.Count - keepRounds].Start;
        }

        /// <summary>
        /// Collects the messages that go into the summary: the past before the prompt, plus the rounds of the current cycle that are older than the protected window.
        /// </summary>
        private static List<ChatMessage> CollectCompressible(
            IReadOnlyList<ChatMessage> messages, int lastUser, int protectedStart, bool hasPast)
        {
            var compressible = new List<ChatMessage>();

            if (hasPast)
            {
                for (int i = 0; i < lastUser; i++)
                    compressible.Add(messages[i]);
            }

            for (int i = lastUser + 1; i < protectedStart && i < messages.Count; i++)
                compressible.Add(messages[i]);

            return compressible;
        }

        /// <summary>
        /// Builds the compacted history; a separate summary message carries the model that wrote the summary, a summary inside a tool-call message leaves that message's model alone.
        /// </summary>
        private static List<ChatMessage> BuildCompactedResult(
            IReadOnlyList<ChatMessage> messages, int lastUser, int protectedStart, bool hasPast, string summary, string summaryModelId)
        {
            var keep = new List<ChatMessage>();
            for (int i = protectedStart; i < messages.Count; i++)
                keep.Add(messages[i]);

            // Nothing after the prompt is kept, so the summary goes behind the prompt: in front of it the model would answer from the start again.
            if (keep.Count == 0 && lastUser + 1 < messages.Count)
            {
                return new List<ChatMessage>
                {
                    messages[lastUser],
                    new ChatMessage("assistant", ProgressPrefix + summary)
                    {
                        ModelId = summaryModelId,
                        Timestamp = DateTime.UtcNow
                    }
                };
            }

            if (hasPast)
            {
                DateTime now = DateTime.UtcNow;
                var withPast = new List<ChatMessage>(keep.Count + 3)
                {
                    new ChatMessage("user", ForcedSummaryUserPlaceholder) { Timestamp = now },
                    new ChatMessage("assistant", summary) { Timestamp = now, ModelId = summaryModelId },
                    messages[lastUser]
                };
                withPast.AddRange(keep);
                return withPast;
            }

            int firstAssistant = -1;
            for (int i = 0; i < keep.Count; i++)
            {
                if (keep[i]?.Role == "assistant" && ConversationSegmenter.HasToolCalls(keep[i]))
                {
                    firstAssistant = i;
                    break;
                }
            }

            if (firstAssistant < 0)
                return null;

            var withoutPast = new List<ChatMessage>(keep.Count + 1) { messages[lastUser] };

            for (int i = 0; i < keep.Count; i++)
                withoutPast.Add(i == firstAssistant ? WithProgressSummary(keep[i], summary) : keep[i]);

            return withoutPast;
        }

        /// <summary>
        /// Returns a copy of the message whose content carries the cycle progress in front of whatever text it already had.
        /// </summary>
        private static ChatMessage WithProgressSummary(ChatMessage message, string summary)
        {
            string progress = ProgressPrefix + summary;
            string existing = ContentTextExtractor.ExtractTextContent(message.Content);

            string combined = string.IsNullOrWhiteSpace(existing)
                ? progress
                : progress + "\n\n" + existing.Trim();

            return message.CopyWith(combined, message.ToolCalls);
        }

        /// <summary>
        /// Builds the sizes of this compaction.
        /// </summary>
        private async Task<ContextBudget> GetBudgetAsync(string modelId, CancellationToken ct)
        {
            int? maxOutputTokens = await GetProfileMaxTokensAsync(modelId, ct).ConfigureAwait(false);

            return ContextBudget.Create(
                _calibration,
                _calibration.ErrorContextLength,
                _activeModelContext?.MaxContextLength,
                ContextBudget.FallbackContextLength,
                maxOutputTokens,
                _calibration.FixedOverhead);
        }

        /// <summary>
        /// Output reserve of the model profile of the currently selected provider, or null when there is no profile.
        /// </summary>
        private async Task<int?> GetProfileMaxTokensAsync(string modelId, CancellationToken ct)
        {
            if (_modelsConfigManager == null)
                return null;

            try
            {
                var config = await _modelsConfigManager.GetAsync(ct).ConfigureAwait(false);
                var current = _settingsManager?.Current;

                return ModelProfileLookup.Find(config, modelId, current?.Provider, current?.ProviderId)?.MaxTokens;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                InternalLogger.Error("HistoryCompactor: model profile lookup failed", ex);
                return null;
            }
        }

        /// <summary>
        /// Reasoning effort for a summary call: the effort the provider policy asks for ("low" for the Responses API, "none"
        /// otherwise) when the model profile sets one, so the provider is known to accept the parameter; null otherwise.
        /// </summary>
        private async Task<string> GetSummaryReasoningAsync(string modelId, CancellationToken ct)
        {
            if (_modelsConfigManager == null)
                return null;

            try
            {
                var config = await _modelsConfigManager.GetAsync(ct).ConfigureAwait(false);
                var current = _settingsManager?.Current;
                var profile = ModelProfileLookup.Find(config, modelId, current?.Provider, current?.ProviderId);

                return string.IsNullOrWhiteSpace(profile?.ReasoningEffort)
                    ? null
                    : _providerPolicy?.GetSummaryReasoningEffort(current?.Provider) ?? DefaultSummaryReasoningEffort;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                InternalLogger.Error("HistoryCompactor: model profile lookup failed", ex);
                return null;
            }
        }

        /// <summary>
        /// Builds the forced summary prompt with the word limit the output budget can hold.
        /// </summary>
        private static string FormatForcedSummaryPrompt(int maxTokens)
        {
            int maxWords = Math.Min(MaxSummaryWords, Math.Max(1, maxTokens / TokensPerSummaryWord));

            return string.Format(CultureInfo.InvariantCulture, ForcedSummarySystemPromptTemplate, maxWords);
        }

        /// <summary>
        /// Summarization core of the manual Summarize: the result becomes a Chat History card, so its prompt and format stay as they are.
        /// </summary>
        private Task<SummaryResult> SummarizeCoreAsync(IReadOnlyList<ChatMessage> toSummarize, string modelId, string systemPrompt, CancellationToken ct)
        {
            return SendSummaryAsync(FormatForSummary(toSummarize), modelId, systemPrompt, null, null, false, ct);
        }

        /// <summary>
        /// Sends one summarization request and returns its summary with the tokens and the time of this attempt; null when there is no usable summary.
        /// </summary>
        private async Task<SummaryResult> SendSummaryAsync(
            string formattedInput, string modelId, string systemPrompt, int? maxTokens, string reasoning, bool rejectTruncated,
            CancellationToken ct,
            CancellationToken userToken = default(CancellationToken),
            CancellationToken timeoutToken = default(CancellationToken))
        {
            UsageCallContext usageContext = ResolveUsageContext();
            var summaryRequest = new List<ChatMessage>
            {
                new ChatMessage("system", systemPrompt),
                new ChatMessage("user", formattedInput)
            };

            var modelContext = new ModelContext(modelId: modelId, temperature: 0.3, maxOutputTokens: maxTokens, reasoning: reasoning);
            var messageContext = new MessageContext(summaryRequest);

            DateTime startedUtc = DateTime.UtcNow;
            var stopwatch = Stopwatch.StartNew();
            ChatCompletionResult response;

            try
            {
                response = await _openApiAdapter.SendChatAsync(messageContext, modelContext, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                stopwatch.Stop();

                UsageOutcome outcome = timeoutToken.CanBeCanceled && timeoutToken.IsCancellationRequested && !userToken.IsCancellationRequested
                    ? UsageOutcome.Timeout
                    : UsageOutcome.Cancelled;

                await RecordUsageAsync(
                        usageContext, null, modelId, startedUtc, stopwatch.ElapsedMilliseconds,
                        outcome, null)
                    .ConfigureAwait(false);

                throw;
            }
            catch (ApiException ex)
            {
                stopwatch.Stop();
                await RecordUsageAsync(
                        usageContext, null, modelId, startedUtc, stopwatch.ElapsedMilliseconds,
                        UsageOutcome.Error, ex.Message)
                    .ConfigureAwait(false);

                _calibration.RecordOverflowError(
                    ex.ErrorInfo?.PromptTokens,
                    ex.ErrorInfo?.ContextLength,
                    EnvelopeEstimator.Estimate(summaryRequest, null));

                throw;
            }

            stopwatch.Stop();

            // A refusal is never a summary; a cut-off one is still accepted for the manual Summarize.
            bool unusable = UsageOutcomeMapper.IsIncompleteFinish(response?.FinishReason) && (rejectTruncated || !IsLengthStop(response));
            if (unusable)
                InternalLogger.Warn($"HistoryCompactor: the summary ended with '{response.FinishReason}'; discarded.");

            await RecordUsageAsync(
                    usageContext, response, modelId, startedUtc, stopwatch.ElapsedMilliseconds,
                    unusable ? UsageOutcome.Incomplete : UsageOutcome.Ok, null)
                .ConfigureAwait(false);

            ct.ThrowIfCancellationRequested();

            string text = response?.Text?.Trim();
            if (unusable || string.IsNullOrEmpty(text))
                return null;

            return new SummaryResult(text, NormalizeUsage(response.Usage), stopwatch.ElapsedMilliseconds);
        }

        /// <summary>Usage of the response with the total filled from prompt and completion when the provider reported none; null when no token count is known.</summary>
        private static TokenUsageMetadata NormalizeUsage(TokenUsageMetadata usage)
        {
            if (usage == null)
                return null;

            int? total = usage.TotalTokens;
            if (!total.HasValue && usage.PromptTokens.HasValue && usage.CompletionTokens.HasValue)
                total = usage.PromptTokens.Value + usage.CompletionTokens.Value;

            if (!total.HasValue)
                return null;

            return new TokenUsageMetadata
            {
                TotalTokens = total,
                PromptTokens = usage.PromptTokens,
                CompletionTokens = usage.CompletionTokens,
                ReasoningTokens = usage.ReasoningTokens,
                CachedTokens = usage.CachedTokens
            };
        }

        /// <summary>
        /// True when the response reported the length stop.
        /// </summary>
        private static bool IsLengthStop(ChatCompletionResult response)
        {
            return response != null && string.Equals(response.FinishReason?.Trim(), "length", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Request the compaction belongs to.
        /// </summary>
        private UsageCallContext ResolveUsageContext()
        {
            UsageCallContext scope = UsageRequestScope.Current;

            if (scope != null)
                return scope;

            return UsageCallContext.ForChat(UsageIds.SessionId(_history?.CurrentSessionId), null);
        }

        /// <summary>
        /// Writes the usage of one compaction call, and only when the model was actually asked.
        /// </summary>
        private async Task RecordUsageAsync(
            UsageCallContext usageContext,
            ChatCompletionResult response,
            string modelId,
            DateTime startedUtc,
            long durationMs,
            UsageOutcome outcome,
            string error)
        {
            if (_usageRecorder == null || usageContext == null || string.IsNullOrWhiteSpace(usageContext.SessionId))
                return;

            try
            {
                var usage = response?.Usage;
                var settings = _settingsManager?.Current;

                var record = new UsageRecord
                {
                    Timestamp = startedUtc,
                    SessionId = usageContext.SessionId,
                    RequestId = usageContext.RequestId,
                    Source = UsageSource.Compaction,
                    Origin = usageContext.EffectiveOrigin,
                    Provider = settings?.Provider,
                    BaseUrl = settings?.LmStudioBaseUrl,
                    Model = modelId,
                    Rounds = 1,
                    DurationMs = durationMs,
                    ContextMax = GetKnownContext(),
                    Prompt = usage != null ? usage.PromptTokens : (int?)null,
                    Completion = usage != null ? usage.CompletionTokens : (int?)null,
                    Cached = usage?.CachedTokens,
                    Reasoning = usage?.ReasoningTokens,
                    ContextPeak = usage != null ? usage.PromptTokens : (int?)null,
                    Outcome = outcome,
                    Error = UsageOutcomeMapper.FirstLine(error)
                };

                await _usageRecorder.AppendAsync(record, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                InternalLogger.Warn("HistoryCompactor: failed to record the compaction usage", ex);
            }
        }

        /// <summary>
        /// Summarizes the given fragment with bounded input, output and time: one retry with half the budget when the call did not fit the window; the duration covers both attempts.
        /// </summary>
        private async Task<SummaryResult> SummarizeBoundedAsync(
            IReadOnlyList<ChatMessage> toSummarize, string modelId, ContextBudget budget, CancellationToken ct,
            CancellationToken userToken = default(CancellationToken),
            CancellationToken timeoutToken = default(CancellationToken))
        {
            var (inputLimit, maxTokens) = GetSummaryBudget(budget);
            string input = SummaryInputFormatter.Format(toSummarize, inputLimit);

            if (string.IsNullOrWhiteSpace(input))
            {
                InternalLogger.Warn("HistoryCompactor: nothing to send to the summary; the model is not asked.");
                return null;
            }

            string reasoning = await GetSummaryReasoningAsync(modelId, ct).ConfigureAwait(false);
            var stopwatch = Stopwatch.StartNew();

            try
            {
                var result = await SendSummaryAsync(
                    input,
                    modelId,
                    FormatForcedSummaryPrompt(maxTokens),
                    maxTokens,
                    reasoning,
                    true,
                    ct,
                    userToken,
                    timeoutToken)
                    .ConfigureAwait(false);

                return WithDuration(result, stopwatch.ElapsedMilliseconds);
            }
            catch (ApiException ex) when (ContextOverflowDetector.IsContextOverflowError(ex))
            {
                int halfLimit = inputLimit / 2;
                int halfTokens = Math.Max(ContextBudget.MinSummaryOutput, maxTokens / 2);

                if (halfLimit < 1 || halfLimit >= inputLimit || maxTokens < ContextBudget.MinSummaryOutput)
                    return null;

                string halfInput = SummaryInputFormatter.Format(toSummarize, halfLimit);
                if (string.IsNullOrWhiteSpace(halfInput))
                    return null;

                InternalLogger.Warn(
                    $"HistoryCompactor: the summary call did not fit the window; retrying with {halfLimit} input and {halfTokens} output tokens.");

                var retried = await SendSummaryAsync(
                    halfInput,
                    modelId,
                    FormatForcedSummaryPrompt(halfTokens),
                    halfTokens,
                    reasoning,
                    true,
                    ct,
                    userToken,
                    timeoutToken)
                    .ConfigureAwait(false);

                return WithDuration(retried, stopwatch.ElapsedMilliseconds);
            }
        }

        /// <summary>The same summary with the time from the start of the first attempt to the end of the last one; null stays null.</summary>
        private static SummaryResult WithDuration(SummaryResult result, long durationMs)
        {
            return result == null ? null : new SummaryResult(result.Text, result.Usage, durationMs);
        }

        /// <summary>
        /// Split of the summary budget, expressed in the estimator's own scale because the formatter works on raw estimates and the coefficient is applied to the limit instead.
        /// </summary>
        private (int InputLimit, int MaxTokens) GetSummaryBudget(ContextBudget budget)
        {
            int rawLimit = budget.Factor > 0
                ? (int)(budget.SummaryInputLimit / budget.Factor)
                : budget.SummaryInputLimit;

            return (Math.Max(1, rawLimit), budget.SummaryOutput);
        }


        private static string FormatForSummary(IReadOnlyList<ChatMessage> messages)
        {
            var sb = new StringBuilder();
            foreach (var msg in messages)
            {
                if (msg.Role == "tool")
                    continue;
                if (msg.Role == "assistant" && (msg.ToolCalls != null || msg.Content == null))
                    continue;


                sb.AppendLine($"{msg.Role}: {ContentTextExtractor.ExtractTextContent(msg.Content)}");
                sb.AppendLine();
            }
            return sb.ToString();
        }
    }
}
