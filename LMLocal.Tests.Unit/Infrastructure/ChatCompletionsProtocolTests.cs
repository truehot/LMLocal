using LMLocal.Infrastructure.LlmApi.Protocols.ChatCompletions;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure
{
    /// <summary>Parsing of a complete Chat Completions response into the format-free result.</summary>
    [TestFixture]
    public class ChatCompletionsProtocolTests
    {
        [Test]
        public void ParseCompletion_FullResponse_MapsTextFinishReasonAndUsage()
        {
            const string json = @"{
                ""choices"": [{ ""index"": 0, ""finish_reason"": ""length"", ""message"": { ""role"": ""assistant"", ""content"": ""cut off"" } }],
                ""usage"": {
                    ""prompt_tokens"": 900, ""completion_tokens"": 90, ""total_tokens"": 990,
                    ""prompt_tokens_details"": { ""cached_tokens"": 640 },
                    ""completion_tokens_details"": { ""reasoning_tokens"": 32 }
                }
            }";

            var result = new ChatCompletionsProtocol().ParseCompletion(json);

            Assert.That(result.Text, Is.EqualTo("cut off"));
            Assert.That(result.FinishReason, Is.EqualTo("length"));
            Assert.That(result.Usage.PromptTokens, Is.EqualTo(900));
            Assert.That(result.Usage.CompletionTokens, Is.EqualTo(90));
            Assert.That(result.Usage.TotalTokens, Is.EqualTo(990));
            Assert.That(result.Usage.CachedTokens, Is.EqualTo(640));
            Assert.That(result.Usage.ReasoningTokens, Is.EqualTo(32));
        }

        [Test]
        public void ParseCompletion_UsageWithoutDetails_LeavesCachedAndReasoningNull()
        {
            const string json = @"{ ""choices"": [], ""usage"": { ""prompt_tokens"": 5, ""completion_tokens"": 1, ""total_tokens"": 6 } }";

            var result = new ChatCompletionsProtocol().ParseCompletion(json);

            Assert.That(result.Usage.PromptTokens, Is.EqualTo(5));
            Assert.That(result.Usage.CachedTokens, Is.Null);
            Assert.That(result.Usage.ReasoningTokens, Is.Null);
        }

        [Test]
        public void ParseCompletion_NoChoicesAndNoUsage_GivesEmptyResult()
        {
            var result = new ChatCompletionsProtocol().ParseCompletion("{}");

            Assert.That(result, Is.Not.Null);
            Assert.That(result.Text, Is.Null);
            Assert.That(result.FinishReason, Is.Null);
            Assert.That(result.Usage, Is.Null);
        }

        [Test]
        public void ParseCompletion_BrokenJson_ReturnsNull()
        {
            Assert.That(new ChatCompletionsProtocol().ParseCompletion("{ \"choices\": [ {"), Is.Null);
        }
    }
}
