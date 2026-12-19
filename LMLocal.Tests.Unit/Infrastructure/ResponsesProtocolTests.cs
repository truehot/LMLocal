using LMLocal.Core.Exceptions;
using LMLocal.Infrastructure.LlmApi.Protocols.OpenAiResponses;
using LMLocal.Infrastructure.LlmApi.Provider;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure
{
    /// <summary>A complete Responses API answer mapped to the format-free result, and the protocol facts of the provider.</summary>
    [TestFixture]
    public class ResponsesProtocolTests
    {
        [Test]
        public void GetEndpoint_GivesResponsesPath()
        {
            Assert.That(new ResponsesProtocol().GetEndpoint(ModelProvider.OpenAiResponses), Is.EqualTo("/v1/responses"));
        }

        [Test]
        public void ParseCompletion_FullResponse_MapsTextFinishReasonAndUsage()
        {
            const string json = @"{
                ""id"": ""resp_1"", ""status"": ""completed"",
                ""output"": [
                    { ""type"": ""reasoning"", ""id"": ""rs_1"", ""encrypted_content"": ""enc"" },
                    { ""type"": ""message"", ""id"": ""msg_1"", ""role"": ""assistant"", ""phase"": ""final_answer"",
                      ""content"": [ { ""type"": ""output_text"", ""text"": ""part one "" }, { ""type"": ""output_text"", ""text"": ""part two"" } ] },
                    { ""type"": ""message"", ""id"": ""msg_2"", ""role"": ""assistant"", ""phase"": ""final_answer"",
                      ""content"": [ { ""type"": ""output_text"", ""text"": ""second message"" } ] }
                ],
                ""usage"": {
                    ""input_tokens"": 900, ""output_tokens"": 90, ""total_tokens"": 990,
                    ""input_tokens_details"": { ""cached_tokens"": 640 },
                    ""output_tokens_details"": { ""reasoning_tokens"": 32 }
                }
            }";

            var result = new ResponsesProtocol().ParseCompletion(json);

            Assert.That(result.Text, Is.EqualTo("part one part two\nsecond message"));
            Assert.That(result.FinishReason, Is.EqualTo("stop"));
            Assert.That(result.Usage.PromptTokens, Is.EqualTo(900));
            Assert.That(result.Usage.CompletionTokens, Is.EqualTo(90));
            Assert.That(result.Usage.TotalTokens, Is.EqualTo(990));
            Assert.That(result.Usage.CachedTokens, Is.EqualTo(640));
            Assert.That(result.Usage.ReasoningTokens, Is.EqualTo(32));
        }

        [Test]
        public void ParseCompletion_ToolCallInOutput_GivesToolCallsFinishReason()
        {
            const string json = @"{ ""status"": ""completed"", ""output"": [ { ""type"": ""function_call"", ""call_id"": ""call_a"", ""name"": ""find_files"", ""arguments"": ""{}"" } ] }";

            var result = new ResponsesProtocol().ParseCompletion(json);

            Assert.That(result.FinishReason, Is.EqualTo("tool_calls"));
            Assert.That(result.Text, Is.Null);
        }

        [Test]
        public void ParseCompletion_Truncated_GivesLength()
        {
            const string json = @"{ ""status"": ""incomplete"", ""incomplete_details"": { ""reason"": ""max_output_tokens"" }, ""output"": [ { ""type"": ""message"", ""content"": [ { ""type"": ""output_text"", ""text"": ""cut off"" } ] } ], ""usage"": { ""total_tokens"": 7 } }";

            var result = new ResponsesProtocol().ParseCompletion(json);

            Assert.That(result.Text, Is.EqualTo("cut off"));
            Assert.That(result.FinishReason, Is.EqualTo("length"));
            Assert.That(result.Usage.TotalTokens, Is.EqualTo(7));
        }

        [Test]
        public void ParseCompletion_Failed_ThrowsWithCodeAndText()
        {
            const string json = @"{ ""status"": ""failed"", ""error"": { ""code"": ""context_length_exceeded"", ""message"": ""The input is too long"", ""type"": ""invalid_request_error"" } }";

            var ex = Assert.Throws<ApiException>(() => new ResponsesProtocol().ParseCompletion(json));

            Assert.That(ex.ErrorInfo.Message, Is.EqualTo("The input is too long"));
            Assert.That(ex.ErrorInfo.RawCode, Is.EqualTo("context_length_exceeded"));
            Assert.That(ex.ErrorInfo.Type, Is.EqualTo("invalid_request_error"));
        }

        [Test]
        public void ParseCompletion_DateText_StaysUnchanged()
        {
            const string json = @"{ ""status"": ""completed"", ""output"": [ { ""type"": ""message"", ""content"": [ { ""type"": ""output_text"", ""text"": ""2026-12-18T10:00:00Z"" } ] } ] }";

            Assert.That(new ResponsesProtocol().ParseCompletion(json).Text, Is.EqualTo("2026-12-18T10:00:00Z"));
        }

        [Test]
        public void ParseCompletion_BrokenOrEmptyJson_ReturnsNull()
        {
            Assert.That(new ResponsesProtocol().ParseCompletion("[]"), Is.Null);
            Assert.That(new ResponsesProtocol().ParseCompletion("{ \"output\": [ {"), Is.Null);
            Assert.That(new ResponsesProtocol().ParseCompletion(null), Is.Null);
            Assert.That(new ResponsesProtocol().ParseCompletion("  "), Is.Null);
        }
    }
}
