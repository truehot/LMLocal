using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Application.Chat;
using LMLocal.Core.Models;


namespace LMLocal.Application.ChatSessionStream
{
    /// <summary>
    /// Manages streaming generation of chat responses from the provider.
    /// </summary>
    internal interface IChatStreamService
    {
        /// <summary>
        /// Generates a response from the provider, with optional tool execution results for follow-up rounds.
        /// </summary>
        Task GenerateStreamAsync(
            GenerateStreamContext context,
            List<ToolResultMessage> toolResults,
            Func<TextStreamChunk, TokenGenerationStats, Task> onChunk,
            Func<StreamCompletionResult, Task> onComplete,
            CancellationToken cancellationToken);

        /// <summary>
        /// Same as the overload without <paramref name="onRateLimitWait"/>, but reports rate-limit waits through it.
        /// </summary>
        Task GenerateStreamAsync(
            GenerateStreamContext context,
            List<ToolResultMessage> toolResults,
            Func<TextStreamChunk, TokenGenerationStats, Task> onChunk,
            Func<StreamCompletionResult, Task> onComplete,
            Func<RateLimitWaitInfo, Task> onRateLimitWait,
            CancellationToken cancellationToken);
    }

    internal class ChatStreamService : IChatStreamService
    {
        private readonly IStreamingRoundService _roundService;
        private readonly IChatHistoryManager _history;
        private readonly IContextCalibration _calibration;
        private readonly ISettingsManager _settingsManager;
        private readonly SemaphoreSlim _requestLock = new SemaphoreSlim(1, 1);

        public ChatStreamService(
            IStreamingRoundService roundService,
            IChatHistoryManager history,
            IContextCalibration calibration,
            ISettingsManager settingsManager)
        {
            _roundService = roundService ?? throw new ArgumentNullException(nameof(roundService));
            _history = history ?? throw new ArgumentNullException(nameof(history));
            _calibration = calibration ?? throw new ArgumentNullException(nameof(calibration));
            _settingsManager = settingsManager;
        }

        public Task GenerateStreamAsync(
            GenerateStreamContext context,
            List<ToolResultMessage> toolResults,
            Func<TextStreamChunk, TokenGenerationStats, Task> onChunk,
            Func<StreamCompletionResult, Task> onComplete,
            CancellationToken cancellationToken)
        {
            return GenerateStreamAsync(context, toolResults, onChunk, onComplete, null, cancellationToken);
        }

        public async Task GenerateStreamAsync(
            GenerateStreamContext context,
            List<ToolResultMessage> toolResults,
            Func<TextStreamChunk, TokenGenerationStats, Task> onChunk,
            Func<StreamCompletionResult, Task> onComplete,
            Func<RateLimitWaitInfo, Task> onRateLimitWait,
            CancellationToken cancellationToken)
        {

            await _requestLock.WaitAsync(cancellationToken).ConfigureAwait(false);

            try
            {
                var currentSettings = _settingsManager?.Current;
                _calibration.ResetForModel(context.ModelId, currentSettings?.Provider, currentSettings?.ProviderId);

                var request = new StreamRoundRequest
                {
                    History = _history,
                    RequestId = context.RequestId,
                    IsToolRound = toolResults?.Count > 0,
                    IsContextOverflowRetry = context.IsContextOverflowRetry,
                    ToolResults = toolResults,
                    Prompt = context.Prompt,
                    DisplayText = context.DisplayText,
                    SkillName = context.SkillName,
                    ActiveDocumentContent = context.ActiveDocumentContent,
                    Images = context.Images,
                    SystemPrompt = context.AdditionalPrompt,
                    ModelId = context.ModelId,
                    Temperature = context.Temperature,
                    OnChunk = onChunk,
                    OnRateLimitWait = onRateLimitWait,
                    Calibration = _calibration
                };

                var roundResult = await _roundService.RunAsync(request, cancellationToken).ConfigureAwait(false);

                if (onComplete != null)
                {
                    await onComplete(roundResult.Stream).ConfigureAwait(false);
                }
            }
            finally
            {
                _requestLock.Release();
            }
        }
    }
}
