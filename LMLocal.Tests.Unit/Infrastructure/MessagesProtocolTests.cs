using System.Collections.Generic;
using System.Linq;
using LMLocal.Application.ChatSessionStream;
using LMLocal.Core.Exceptions;
using LMLocal.Infrastructure.LlmApi.Protocols;
using LMLocal.Infrastructure.LlmApi.Protocols.AnthropicMessages;
using LMLocal.Infrastructure.LlmApi.Provider;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure
{
    /// <summary>A complete Anthropic Messages answer mapped to the format-free result, the stop reason table, usage and the protocol facts.</summary>
    [TestFixture]
    public class MessagesProtocolTests
    {
        [Test]
        public void ProtocolFacts_EndpointSourceHeaderAndParser()
        {
            var protocol = new MessagesProtocol();

            Assert.That(protocol.GetEndpoint(ModelProvider.AnthropicMessages), Is.EqualTo("/v1/messages"));
            Assert.That(protocol.StateSourceName, Is.EqualTo(StateSource.Messages));
            Assert.That(protocol.RequestHeaders.Single().Key, Is.EqualTo("anthropic-version"));
            Assert.That(protocol.RequestHeaders.Single().Value, Is.EqualTo("2026-10-21"));
            Assert.That(protocol.CreateSseParser(new ChatCall { StateSource = "source" }), Is.InstanceOf<MessagesSseParser>());
        }

        [Test]
        public void ParseCompletion_FullResponse_MapsTextFinishReasonAndUsage()
        {
            const string json = @"{
                ""id"": ""msg_1"", ""type"": ""message"", ""role"": ""assistant"", ""stop_reason"": ""end_turn"",
                ""content"": [
                    { ""type"": ""thinking"", ""thinking"": """", ""signature"": ""sig"" },
                    { ""type"": ""text"", ""text"": ""part one"" },
                    { ""type"": ""text"", ""text"": ""part two"" }
                ],
                ""usage"": {
                    ""input_tokens"": 100, ""cache_read_input_tokens"": 40, ""cache_creation_input_tokens"": 10,
                    ""output_tokens"": 20, ""output_tokens_details"": { ""thinking_tokens"": 7 }
                }
            }";

            var result = new MessagesProtocol().ParseCompletion(json);

            Assert.That(result.Text, Is.EqualTo("part one\n\npart two"));
            Assert.That(result.FinishReason, Is.EqualTo("stop"));
            Assert.That(result.Usage.PromptTokens, Is.EqualTo(150), "input is uncached input plus cache read plus cache write");
            Assert.That(result.Usage.CompletionTokens, Is.EqualTo(20));
            Assert.That(result.Usage.TotalTokens, Is.EqualTo(170));
            Assert.That(result.Usage.CachedTokens, Is.EqualTo(40));
            Assert.That(result.Usage.ReasoningTokens, Is.EqualTo(7));
        }

        [Test]
        public void ParseCompletion_ToolUseContent_GivesToolCallsFinishReasonAndNoText()
        {
            const string json = @"{ ""stop_reason"": ""tool_use"", ""content"": [ { ""type"": ""tool_use"", ""id"": ""toolu_a"", ""name"": ""find_files"", ""input"": {} } ] }";

            var result = new MessagesProtocol().ParseCompletion(json);

            Assert.That(result.FinishReason, Is.EqualTo("tool_calls"));
            Assert.That(result.Text, Is.Null);
        }

        [Test]
        public void ParseCompletion_Truncated_GivesLengthAndKeepsText()
        {
            const string json = @"{ ""stop_reason"": ""max_tokens"", ""content"": [ { ""type"": ""text"", ""text"": ""cut off"" } ], ""usage"": { ""output_tokens"": 5 } }";

            var result = new MessagesProtocol().ParseCompletion(json);

            Assert.That(result.Text, Is.EqualTo("cut off"));
            Assert.That(result.FinishReason, Is.EqualTo("length"));
            Assert.That(result.Usage.CompletionTokens, Is.EqualTo(5));
        }

        [Test]
        public void ParseCompletion_ContextWindowExceeded_ThrowsOverflowCodeThatCompactionKnows()
        {
            const string json = @"{ ""stop_reason"": ""model_context_window_exceeded"", ""content"": [] }";

            var ex = Assert.Throws<ApiException>(() => new MessagesProtocol().ParseCompletion(json));

            Assert.That(ex.ErrorInfo.RawCode, Is.EqualTo("context_length_exceeded"));
            Assert.That(ContextOverflowDetector.IsContextOverflowError(ex), Is.True, "recognized without a known context size");
        }

        [Test]
        public void ParseCompletion_Refusal_GivesContentFilter()
        {
            const string json = @"{ ""stop_reason"": ""refusal"", ""stop_details"": { ""category"": ""cyber"", ""explanation"": ""Not allowed."" }, ""content"": [ { ""type"": ""text"", ""text"": ""I cannot."" } ] }";

            var result = new MessagesProtocol().ParseCompletion(json);

            Assert.That(result.FinishReason, Is.EqualTo("content_filter"));
            Assert.That(result.Text, Is.EqualTo("I cannot."));
        }

        [Test]
        public void ParseCompletion_UnknownStopReason_ThrowsErrorNamedByIt()
        {
            const string json = @"{ ""stop_reason"": ""pause_turn"", ""content"": [] }";

            var ex = Assert.Throws<ApiException>(() => new MessagesProtocol().ParseCompletion(json));

            Assert.That(ex.ErrorInfo.RawCode, Is.EqualTo("pause_turn"));
            Assert.That(ex.ErrorInfo.Message, Does.Contain("pause_turn"));
        }

        [Test]
        public void ParseCompletion_DateText_StaysUnchanged()
        {
            const string json = @"{ ""stop_reason"": ""end_turn"", ""content"": [ { ""type"": ""text"", ""text"": ""2026-12-18T10:00:00Z"" } ] }";

            Assert.That(new MessagesProtocol().ParseCompletion(json).Text, Is.EqualTo("2026-12-18T10:00:00Z"));
        }

        [Test]
        public void ParseCompletion_BrokenOrEmptyJson_ReturnsNull()
        {
            foreach (var json in new[] { "[]", "{ \"content\": [ {", null, "  " })
                Assert.That(new MessagesProtocol().ParseCompletion(json), Is.Null, json);
        }

        [TestCase("end_turn", "stop", null)]
        [TestCase("stop_sequence", "stop", null)]
        [TestCase("tool_use", "tool_calls", null)]
        [TestCase("max_tokens", "length", null)]
        [TestCase("refusal", "content_filter", null)]
        [TestCase("model_context_window_exceeded", "error", "context_length_exceeded")]
        [TestCase("pause_turn", "error", "pause_turn")]
        public void ResultMapper_StopReasonTable_MapsEveryReason(string stopReason, string expectedFinish, string expectedErrorCode)
        {
            var outcome = MessagesResultMapper.Map(new JObject { ["stop_reason"] = stopReason });

            Assert.Multiple(() =>
            {
                Assert.That(outcome.FinishReason, Is.EqualTo(expectedFinish), stopReason);

                if (expectedErrorCode == null)
                {
                    Assert.That(outcome.IsError, Is.False, stopReason);
                }
                else
                {
                    Assert.That(outcome.IsError, Is.True, stopReason);
                    Assert.That(outcome.ErrorCode, Is.EqualTo(expectedErrorCode), stopReason);
                }
            });
        }
    }
}
