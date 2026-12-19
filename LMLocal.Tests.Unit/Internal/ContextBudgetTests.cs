using System.Collections.Generic;
using LMLocal.Application.Chat;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.LlmApi;
using NUnit.Framework;

namespace LMLocal.Tests.Unit
{
    /// <summary>
    /// Covers: where the window comes from, how the estimator is calibrated, and that the fixed overhead is not subtracted twice.
    /// </summary>
    [TestFixture]
    public class ContextBudgetTests
    {
        private static ContextBudget Create(
            ContextCalibration calibration = null,
            int? errorContext = null,
            int? profileContext = null,
            int fallbackContext = 16384,
            int? maxOutputTokens = null,
            int fixedOverhead = 0)
        {
            return ContextBudget.Create(calibration, errorContext, profileContext, fallbackContext, maxOutputTokens, fixedOverhead);
        }

        [Test]
        public void Factor_FromSuccessfulRound_IsPromptTokensOverEstimate()
        {
            var calibration = new ContextCalibration();

            calibration.RecordSuccessfulRound(promptTokens: 900, envelopeEstimate: 600);

            Assert.That(calibration.Factor, Is.EqualTo(1.5).Within(0.001));
        }

        [Test]
        public void Factor_IsClampedToTheCredibleRange()
        {
            var calibration = new ContextCalibration();

            calibration.RecordSuccessfulRound(promptTokens: 10, envelopeEstimate: 1000);
            Assert.That(calibration.Factor, Is.EqualTo(ContextCalibration.MinFactor));

            calibration.RecordSuccessfulRound(promptTokens: 100000, envelopeEstimate: 10);
            Assert.That(calibration.Factor, Is.EqualTo(ContextCalibration.MaxFactor));
        }

        [Test]
        public void Factor_IgnoresUnusableMeasurements()
        {
            var calibration = new ContextCalibration();

            calibration.RecordSuccessfulRound(promptTokens: null, envelopeEstimate: 500);
            calibration.RecordSuccessfulRound(promptTokens: 500, envelopeEstimate: 0);
            calibration.RecordSuccessfulRound(promptTokens: 0, envelopeEstimate: 500);

            Assert.That(calibration.Factor, Is.EqualTo(1.0));
        }

        [Test]
        public void Factor_IsDroppedWhenTheModelChanges()
        {
            var calibration = new ContextCalibration();
            calibration.ResetForModel("model-a");
            calibration.RecordSuccessfulRound(promptTokens: 900, envelopeEstimate: 600);

            calibration.ResetForModel("model-a");
            Assert.That(calibration.Factor, Is.EqualTo(1.5).Within(0.001), "the same model keeps its coefficient");

            calibration.ResetForModel("model-b");
            Assert.That(calibration.Factor, Is.EqualTo(1.0), "a different tokenizer must not inherit the coefficient");
        }

        [Test]
        public void Window_FromTheProviderErrorWinsOverTheProfile()
        {
            var budget = Create(errorContext: 10000, profileContext: 32768);

            Assert.That(budget.ContextLength, Is.EqualTo(10000),
                "llama.cpp reports the real window; the profile is frequently larger than what is actually served");
        }

        [Test]
        public void Window_FallsBackToTheProfileThenToTheLastKnownValue()
        {
            Assert.That(Create(profileContext: 8192).ContextLength, Is.EqualTo(8192));
            Assert.That(Create(fallbackContext: 4096).ContextLength, Is.EqualTo(4096));
        }

        [Test]
        public void OutputReserve_DefaultsToFifteenPercentOfTheWindow()
        {
            var budget = Create(profileContext: 10000);

            Assert.That(budget.OutputReserve, Is.EqualTo(1500));
        }

        [Test]
        public void OutputReserve_UsesMaxOutputTokensWhenKnown()
        {
            var budget = Create(profileContext: 10000, maxOutputTokens: 2048);

            Assert.That(budget.OutputReserve, Is.EqualTo(2048));
        }

        [Test]
        public void Margin_IsLargerWhileUncalibrated()
        {
            var uncalibrated = Create(profileContext: 10000);

            var calibration = new ContextCalibration();
            calibration.RecordSuccessfulRound(900, 900); // k = 1.0 is still "measured", but let us use a real ratio
            calibration.RecordSuccessfulRound(800, 700); // k ≈ 1.14

            var calibrated = Create(calibration, profileContext: 10000);

            Assert.That(uncalibrated.Margin, Is.GreaterThan(calibrated.Margin),
                "without a coefficient the estimator cannot be trusted, so the margin must be wider");
        }

        [Test]
        public void HistoryLimit_SubtractsTheFixedOverhead()
        {
            var budget = Create(profileContext: 10000, maxOutputTokens: 1000, fixedOverhead: 800);

            Assert.That(budget.EnvelopeLimit, Is.EqualTo(10000 - 1000 - budget.Margin));
            Assert.That(budget.HistoryLimit, Is.EqualTo(budget.EnvelopeLimit - 800));
        }

        [Test]
        public void Real_AppliesTheCalibrationCoefficient()
        {
            var calibration = new ContextCalibration();
            calibration.RecordSuccessfulRound(promptTokens: 1200, envelopeEstimate: 800); // k = 1.5

            var budget = Create(calibration, profileContext: 10000);

            Assert.That(budget.Real(100), Is.EqualTo(150));
        }

        [TestCase(0, 2457)]
        [TestCase(5000, 1617)]
        [TestCase(9000, 617)]
        [TestCase(10600, ContextBudget.MinSummaryOutput)]
        public void SummaryOutput_IsAShareOfWhatTheFixedOverheadLeaves(int fixedOverhead, int expected)
        {
            var budget = Create(profileContext: 16384, fixedOverhead: fixedOverhead);

            Assert.That(budget.SummaryOutput, Is.EqualTo(expected));
        }

        [Test]
        public void SummaryInput_LeavesRoomForTheAnswerAndThePrompt()
        {
            var budget = Create(profileContext: 10000);

            Assert.That(budget.SummaryOutput, Is.GreaterThan(0));
            Assert.That(budget.SummaryInputLimit, Is.GreaterThan(0));
            Assert.That(budget.SummaryOutput + budget.SummaryInputLimit, Is.LessThan(budget.ContextLength),
                "the summary envelope must fit the window with room for the margin");
        }

        [Test]
        public void RecordOverflowError_KeepsTheWindowHint()
        {
            var calibration = new ContextCalibration();

            calibration.RecordOverflowError(promptTokens: 9000, contextLength: 8192);

            Assert.That(calibration.ErrorContextLength, Is.EqualTo(8192));
        }

        [Test]
        public void ApiErrorParser_ReadsLlamaCppSizeHints()
        {
            const string body = "{\"error\":{\"message\":\"exceeds the available context size\","
                                + "\"type\":\"exceed_context_size_error\",\"n_prompt_tokens\":9000,\"n_ctx\":8192}}";

            var info = ApiErrorParser.ParseErrorBody(body);

            Assert.That(info.PromptTokens, Is.EqualTo(9000));
            Assert.That(info.ContextLength, Is.EqualTo(8192));
        }

        [Test]
        public void ApiErrorParser_ReadsSizeHintsFromTheRootOfTheBody()
        {
            const string body = "{\"message\":\"prompt is too long\",\"n_prompt_tokens\":\"5000\",\"n_ctx\":\"4096\"}";

            var info = ApiErrorParser.ParseErrorBody(body);

            Assert.That(info.PromptTokens, Is.EqualTo(5000));
            Assert.That(info.ContextLength, Is.EqualTo(4096));
        }

        [Test]
        public void ApiErrorParser_LeavesHintsNullWhenAbsent()
        {
            var info = ApiErrorParser.ParseErrorBody("{\"error\":{\"message\":\"Invalid API key\"}}");

            Assert.That(info.PromptTokens, Is.Null);
            Assert.That(info.ContextLength, Is.Null);
        }

        [Test]
        public void EnvelopeEstimator_CountsSystemPromptMessagesAndToolDefinitions()
        {
            var messages = new List<ChatMessage>
            {
                new ChatMessage("system", "you are a helpful assistant"),
                new ChatMessage("user", "hello")
            };

            var tools = new List<ToolDefinition>
            {
                new ToolDefinition
                {
                    Name = "read_file_lines",
                    Description = "Reads lines from a file",
                    Parameters = new ToolParameters
                    {
                        Type = "object",
                        Properties = new Dictionary<string, ToolDetails>
                        {
                            { "file_path", new ToolDetails { Type = "string", Description = "Path" } }
                        }
                    }
                }
            };

            int withoutTools = EnvelopeEstimator.Estimate(messages, null);
            int withTools = EnvelopeEstimator.Estimate(messages, tools);

            Assert.That(withoutTools, Is.GreaterThan(0));
            Assert.That(withTools, Is.GreaterThan(withoutTools),
                "tool definitions travel with every request and are not part of the history");
        }

        [Test]
        public void EnvelopeEstimator_CountsToolCallNameAndArgumentsAndSkipsNullEntries()
        {
            const string arguments = "{\"file_path\":\"src/a.cs\",\"start_line\":1}";
            var withoutCalls = new List<ChatMessage> { new ChatMessage("assistant", "reading") };
            var withCalls = new List<ChatMessage>
            {
                new ChatMessage("assistant", "reading")
                {
                    ToolCalls = new List<ChatToolCall>
                    {
                        null,
                        new ChatToolCall { Id = "call_1", Name = "read_file_lines", Arguments = arguments, ExtraContentJson = "{\"google\":{}}" }
                    }
                }
            };

            int expected = EnvelopeEstimator.Estimate(withoutCalls, null)
                + EnvelopeEstimator.EstimateText("read_file_lines")
                + EnvelopeEstimator.EstimateText(arguments);

            Assert.That(EnvelopeEstimator.Estimate(withCalls, null), Is.EqualTo(expected));
        }

        [Test]
        public void HistoryLimit_SubtractsTheRealFixedOverhead()
        {
            var calibration = new ContextCalibration();
            calibration.RecordSuccessfulRound(promptTokens: 1200, envelopeEstimate: 800); // k = 1.5

            var budget = Create(calibration, profileContext: 10000, maxOutputTokens: 1000, fixedOverhead: 800);

            Assert.That(budget.HistoryLimit, Is.EqualTo(budget.EnvelopeLimit - 1200),
                "the overhead is an estimate, so it has to be converted before it leaves the real window");
        }

        [Test]
        public void SummaryEnvelope_FitsTheWindowInTheProvidersTokens()
        {
            var calibration = new ContextCalibration();
            calibration.RecordSuccessfulRound(promptTokens: 1800, envelopeEstimate: 600); // k = 3.0, the worst case

            var budget = Create(calibration, profileContext: 10000);

            Assert.That(budget.SummaryInputLimit + budget.SummaryOutput + budget.Margin,
                Is.LessThanOrEqualTo(budget.ContextLength),
                "the summary prompt is subtracted in real tokens, so a large coefficient cannot push the call over the window");
        }

        [Test]
        public void RecordOverflowError_DerivesTheCoefficientFromTheRejectedRequest()
        {
            var calibration = new ContextCalibration();

            calibration.RecordOverflowError(promptTokens: 900, contextLength: 8192, envelopeEstimate: 600);

            Assert.That(calibration.Factor, Is.EqualTo(1.5).Within(0.001),
                "the first overflow of a session must not be judged with k = 1: the provider just measured the envelope");
            Assert.That(calibration.ErrorContextLength, Is.EqualTo(8192));
        }

        [Test]
        public void RecordOverflowError_WithoutAnEnvelopeLeavesTheCoefficientAlone()
        {
            var calibration = new ContextCalibration();

            calibration.RecordOverflowError(promptTokens: 900, contextLength: 8192);

            Assert.That(calibration.Factor, Is.EqualTo(1.0));
            Assert.That(calibration.ErrorContextLength, Is.EqualTo(8192), "the window hint is kept for diagnostics either way");
        }

        [TestCase(10000, 10000)]
        [TestCase(10000, 20000)]
        public void OutputReserve_FallsBackToDefaultShare_WhenMaxOutputDoesNotFit(int window, int maxOutputTokens)
        {
            var budget = Create(profileContext: window, maxOutputTokens: maxOutputTokens);

            Assert.That(budget.OutputReserve, Is.EqualTo((int)(window * ContextBudget.DefaultOutputReserveShare)));
            Assert.That(budget.HistoryLimit, Is.GreaterThan(1));
            Assert.That(budget.SummaryOutput, Is.GreaterThan(1));
        }

        [Test]
        public void LengthStops_PromptGrewAndSumBarelyChanged_RevealTheLargerSum()
        {
            var calibration = new ContextCalibration();

            calibration.RecordLengthStop(6000, 2000, null);
            calibration.RecordLengthStop(6500, 1600, null);

            Assert.That(calibration.ErrorContextLength, Is.EqualTo(8100));
        }

        [Test]
        public void LengthStops_SameCompletion_RevealNoWindow()
        {
            var calibration = new ContextCalibration();

            calibration.RecordLengthStop(6000, 1000, 1000);
            calibration.RecordLengthStop(6500, 1000, 1000);

            Assert.That(calibration.ErrorContextLength, Is.Null);
        }

        [Test]
        public void LengthStops_CompletionAtTheOutputCap_RevealNoWindow()
        {
            var calibration = new ContextCalibration();

            calibration.RecordLengthStop(6000, 1000, null);
            calibration.RecordLengthStop(6500, 950, 1000);

            Assert.That(calibration.ErrorContextLength, Is.Null);
        }

        [Test]
        public void LengthStops_SumChangedMuchMoreThanThePromptGrowth_RevealNoWindow()
        {
            var calibration = new ContextCalibration();

            calibration.RecordLengthStop(6000, 2000, null);
            calibration.RecordLengthStop(6500, 500, null);

            Assert.That(calibration.ErrorContextLength, Is.Null);
        }

        [Test]
        public void LengthStops_SeparatedByAnOrdinaryRound_RevealNoWindow()
        {
            var calibration = new ContextCalibration();

            calibration.RecordLengthStop(6000, 2000, null);
            calibration.RecordSuccessfulRound(6300, 1000);
            calibration.RecordLengthStop(6600, 1500, null);

            Assert.That(calibration.ErrorContextLength, Is.Null);
        }

        [Test]
        public void LengthStops_WithoutUsage_RevealNoWindow()
        {
            var calibration = new ContextCalibration();

            calibration.RecordLengthStop(6000, 2000, null);
            calibration.RecordLengthStop(null, null, null);

            Assert.That(calibration.ErrorContextLength, Is.Null);
        }

        [Test]
        public void LengthStops_ForAnotherModelOrProvider_RevealNoWindow()
        {
            var calibration = new ContextCalibration();
            calibration.ResetForModel("model-a", "lmstudio", null);
            calibration.RecordLengthStop(6000, 2000, null);
            calibration.ResetForModel("model-b", "lmstudio", null);
            calibration.RecordLengthStop(6500, 1500, null);
            Assert.That(calibration.ErrorContextLength, Is.Null);

            calibration.ResetForModel("model-b", "openai", null);
            calibration.RecordLengthStop(6000, 2000, null);
            calibration.ResetForModel("model-b", "openai", 7);
            calibration.RecordLengthStop(6500, 1500, null);
            Assert.That(calibration.ErrorContextLength, Is.Null);
        }

        [Test]
        public void LengthStops_DoNotOverwriteWindowFromProviderError()
        {
            var calibration = new ContextCalibration();
            calibration.RecordOverflowError(null, 8192);

            calibration.RecordLengthStop(6000, 2000, null);
            calibration.RecordLengthStop(6500, 1500, null);

            Assert.That(calibration.ErrorContextLength, Is.EqualTo(8192));
        }

        [Test]
        public void LengthStop_CalibratesTheEstimatorLikeAnyAcceptedRound()
        {
            var calibration = new ContextCalibration();

            calibration.RecordLengthStop(900, 100, null, envelopeEstimate: 600);

            Assert.That(calibration.Factor, Is.EqualTo(1.5).Within(0.001),
                "the recovery starts right after this round and sizes the history with the coefficient");
        }

        [Test]
        public void LengthStop_PromptLargerThanTheKnownWindow_ForgetsTheWindow()
        {
            var calibration = new ContextCalibration();
            calibration.RecordOverflowError(null, 8192);

            calibration.RecordLengthStop(9000, 500, null);

            Assert.That(calibration.ErrorContextLength, Is.Null);
        }

        [Test]
        public void SuccessfulRound_LargerThanTheKnownWindow_ForgetsTheWindow()
        {
            var calibration = new ContextCalibration();
            calibration.RecordOverflowError(null, 8192);

            calibration.RecordSuccessfulRound(9000, 1000);

            Assert.That(calibration.ErrorContextLength, Is.Null);
        }

        [Test]
        public void HistoryThreshold_WithoutOverhead_IsEightyPercentOfTheWindow()
        {
            var budget = Create(profileContext: 10000, maxOutputTokens: 1000);

            Assert.That(budget.HistoryThreshold, Is.EqualTo(8000));
            Assert.That(budget.HistoryTarget, Is.EqualTo(6000), "75% of the 80% threshold is the former 60% of the window");
        }

        [Test]
        public void HistoryThreshold_SubtractsTheRealFixedOverhead()
        {
            var calibration = new ContextCalibration();
            calibration.RecordSuccessfulRound(promptTokens: 1200, envelopeEstimate: 800); // k = 1.5

            var budget = Create(calibration, profileContext: 10000, maxOutputTokens: 1000, fixedOverhead: 800);

            Assert.That(budget.HistoryThreshold, Is.EqualTo(8000 - 1200),
                "the overhead is an estimate, so it is converted before it leaves the window");
            Assert.That(budget.HistoryTarget, Is.LessThan((int)(8000 * 0.75)),
                "the target is counted from the same place as the threshold, not from the window");
            Assert.That(budget.HistoryTarget, Is.LessThanOrEqualTo(budget.HistoryLimit));
        }

        [Test]
        public void HistoryTarget_LargeMaxTokens_IsTheHistoryLimit()
        {
            var budget = Create(profileContext: 10000, maxOutputTokens: 7000);

            Assert.That(budget.HistoryTarget, Is.EqualTo(budget.HistoryLimit),
                "with a large output reserve the history limit is below the target share of the threshold");
            Assert.That(budget.HistoryTarget, Is.LessThan(budget.HistoryThreshold));
        }

        [Test]
        public void HistoryTarget_SmallMaxTokens_StaysBelowTheThreshold()
        {
            var budget = Create(profileContext: 10000, maxOutputTokens: 300);

            Assert.That(budget.HistoryLimit, Is.GreaterThan(budget.HistoryThreshold), "a small output reserve leaves the history more room than the threshold");
            Assert.That(budget.HistoryTarget, Is.EqualTo(6000), "the target follows the threshold, not the larger history limit");
        }
    }
}
