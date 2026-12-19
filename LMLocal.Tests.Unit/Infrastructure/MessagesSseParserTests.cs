using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Application.ChatSessionStream;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.LlmApi.Protocols;
using LMLocal.Infrastructure.LlmApi.Protocols.AnthropicMessages;
using LMLocal.Infrastructure.Streaming;
using Moq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure
{
    /// <summary>What the Anthropic Messages event stream parser hands to the stream processor for every event type.</summary>
    [TestFixture]
    public class MessagesSseParserTests
    {
        private const string Source = "messages|https://api.anthropic.com|7|claude-sonnet-5-5|fingerprint";

        private static List<StreamChunk> Feed(MessagesSseParser parser, params string[] events)
        {
            var chunks = new List<StreamChunk>();
            foreach (var line in events)
                chunks.AddRange(parser.ExtractDeltas("data: " + line));
            return chunks;
        }

        private static string TextOf(IEnumerable<StreamChunk> chunks, ChunkKind kind)
        {
            return string.Concat(chunks.OfType<TextStreamChunk>().Where(c => c.Kind == kind).Select(c => c.Text));
        }

        [Test]
        public void RequiresCompletion_IsTrue()
        {
            Assert.That(new MessagesSseParser(Source).RequiresCompletion, Is.True);
        }

        [TestCase("")]
        [TestCase("event: ping")]
        [TestCase("data: [DONE]")]
        [TestCase("data: { broken")]
        [TestCase("data: {\"type\":\"ping\"}")]
        [TestCase("data: {\"type\":\"some_new_event\",\"x\":1}")]
        public void ExtractDeltas_LineWithoutUsefulEvent_GivesNothing(string line)
        {
            Assert.That(new MessagesSseParser(Source).ExtractDeltas(line), Is.Empty);
        }

        [Test]
        public void ExtractDeltas_TextAndThinkingDeltas_GiveContentAndReasoning()
        {
            var parser = new MessagesSseParser(Source);

            var chunks = Feed(parser,
                "{\"type\":\"content_block_delta\",\"index\":0,\"delta\":{\"type\":\"thinking_delta\",\"thinking\":\"Think\"}}",
                "{\"type\":\"content_block_delta\",\"index\":1,\"delta\":{\"type\":\"text_delta\",\"text\":\"Hel\"}}",
                "{\"type\":\"content_block_delta\",\"index\":1,\"delta\":{\"type\":\"text_delta\",\"text\":\"lo\"}}");

            Assert.That(TextOf(chunks, ChunkKind.Content), Is.EqualTo("Hello"));
            Assert.That(TextOf(chunks, ChunkKind.Reasoning), Is.EqualTo("Think"));
        }

        [Test]
        public void ExtractDeltas_SecondTextBlock_IsSeparatedByABlankLine()
        {
            var chunks = Feed(new MessagesSseParser(Source),
                "{\"type\":\"content_block_delta\",\"index\":0,\"delta\":{\"type\":\"text_delta\",\"text\":\"one\"}}",
                "{\"type\":\"content_block_delta\",\"index\":1,\"delta\":{\"type\":\"text_delta\",\"text\":\"two\"}}");

            Assert.That(TextOf(chunks, ChunkKind.Content), Is.EqualTo("one\n\ntwo"));
        }

        [Test]
        public void ExtractDeltas_SecondThinkingBlock_IsSeparatedByABlankLine()
        {
            var chunks = Feed(new MessagesSseParser(Source),
                "{\"type\":\"content_block_delta\",\"index\":0,\"delta\":{\"type\":\"thinking_delta\",\"thinking\":\"one\"}}",
                "{\"type\":\"content_block_delta\",\"index\":1,\"delta\":{\"type\":\"thinking_delta\",\"thinking\":\"two\"}}");

            Assert.That(TextOf(chunks, ChunkKind.Reasoning), Is.EqualTo("one\n\ntwo"));
        }

        [Test]
        public void ExtractDeltas_TwoParallelCalls_GiveMetadataArgumentsFinalArgumentsAndToolCallFinish()
        {
            var parser = new MessagesSseParser(Source);

            var chunks = Feed(parser,
                "{\"type\":\"content_block_start\",\"index\":0,\"content_block\":{\"type\":\"tool_use\",\"id\":\"toolu_a\",\"name\":\"read_file_lines\",\"input\":{}}}",
                "{\"type\":\"content_block_delta\",\"index\":0,\"delta\":{\"type\":\"input_json_delta\",\"partial_json\":\"{\\\"path\\\":\"}}",
                "{\"type\":\"content_block_delta\",\"index\":0,\"delta\":{\"type\":\"input_json_delta\",\"partial_json\":\"\\\"a.cs\\\"}\"}}",
                "{\"type\":\"content_block_start\",\"index\":1,\"content_block\":{\"type\":\"tool_use\",\"id\":\"toolu_b\",\"name\":\"find_files\",\"input\":{}}}",
                "{\"type\":\"content_block_delta\",\"index\":1,\"delta\":{\"type\":\"input_json_delta\",\"partial_json\":\"{\\\"pattern\\\":\\\"*.cs\\\"}\"}}",
                "{\"type\":\"content_block_stop\",\"index\":0}",
                "{\"type\":\"content_block_stop\",\"index\":1}",
                "{\"type\":\"message_start\",\"message\":{\"usage\":{\"input_tokens\":100,\"cache_read_input_tokens\":20,\"cache_creation_input_tokens\":10}}}",
                "{\"type\":\"message_delta\",\"delta\":{\"stop_reason\":\"tool_use\"},\"usage\":{\"output_tokens\":30}}",
                "{\"type\":\"message_stop\"}");

            var metadata = chunks.OfType<ToolCallMetadataChunk>().Where(c => c.FinalArguments == null).ToList();
            Assert.That(metadata.Count, Is.EqualTo(2));
            Assert.That(metadata[0].Index, Is.EqualTo(0));
            Assert.That(metadata[0].CallId, Is.EqualTo("toolu_a"));
            Assert.That(metadata[0].FunctionName, Is.EqualTo("read_file_lines"));
            Assert.That(metadata[1].Index, Is.EqualTo(1));
            Assert.That(metadata[1].CallId, Is.EqualTo("toolu_b"));

            string argumentsA = string.Concat(chunks
                .OfType<TextStreamChunk>()
                .Where(c => c.Kind == ChunkKind.ToolCallArguments && c.ToolCallIndex == 0)
                .Select(c => c.Text));
            Assert.That(argumentsA, Is.EqualTo("{\"path\":\"a.cs\"}"));

            var finals = chunks.OfType<ToolCallMetadataChunk>().Where(c => c.FinalArguments != null).ToList();
            Assert.That(finals.Count, Is.EqualTo(2));
            Assert.That(finals[0].FinalArguments, Is.EqualTo("{\"path\":\"a.cs\"}"));
            Assert.That(finals[1].FinalArguments, Is.EqualTo("{\"pattern\":\"*.cs\"}"));

            var completion = chunks.OfType<CompletionStreamChunk>().Single();
            Assert.That(completion.FinishReason, Is.EqualTo("tool_calls"));
            Assert.That(completion.PromptTokens, Is.EqualTo(130), "input is uncached input plus cache read plus cache write");
            Assert.That(completion.CachedTokens, Is.EqualTo(20));
            Assert.That(completion.CompletionTokens, Is.EqualTo(30));

            var blocks = JArray.Parse(completion.ProviderState.ItemsJson);
            Assert.That(blocks.Select(b => b["id"].Value<string>()), Is.EqualTo(new[] { "toolu_a", "toolu_b" }));
            Assert.That(blocks[0]["input"]["path"].Value<string>(), Is.EqualTo("a.cs"));
            Assert.That(blocks[1]["input"]["pattern"].Value<string>(), Is.EqualTo("*.cs"));
        }

        [Test]
        public void ExtractDeltas_CallWithoutArguments_FinishesWithEmptyObject()
        {
            var chunks = Feed(new MessagesSseParser(Source),
                "{\"type\":\"content_block_start\",\"index\":0,\"content_block\":{\"type\":\"tool_use\",\"id\":\"toolu_x\",\"name\":\"list_directory\",\"input\":{}}}",
                "{\"type\":\"content_block_stop\",\"index\":0}",
                "{\"type\":\"message_delta\",\"delta\":{\"stop_reason\":\"tool_use\"}}",
                "{\"type\":\"message_stop\"}");

            var final = chunks.OfType<ToolCallMetadataChunk>().Single(c => c.FinalArguments != null);
            Assert.That(final.FinalArguments, Is.EqualTo("{}"));

            var completion = chunks.OfType<CompletionStreamChunk>().Single();
            Assert.That(completion.FinishReason, Is.EqualTo("tool_calls"));
            var block = JArray.Parse(completion.ProviderState.ItemsJson).Single();
            Assert.That(((JObject)block["input"]).Count, Is.EqualTo(0));
        }

        [Test]
        public void ExtractDeltas_BrokenArguments_ArePassedAsTheyCame()
        {
            var chunks = Feed(new MessagesSseParser(Source),
                "{\"type\":\"content_block_start\",\"index\":0,\"content_block\":{\"type\":\"tool_use\",\"id\":\"toolu_x\",\"name\":\"read_file_lines\",\"input\":{}}}",
                "{\"type\":\"content_block_delta\",\"index\":0,\"delta\":{\"type\":\"input_json_delta\",\"partial_json\":\"{\\\"path\\\":\"}}",
                "{\"type\":\"content_block_stop\",\"index\":0}",
                "{\"type\":\"message_delta\",\"delta\":{\"stop_reason\":\"tool_use\"}}",
                "{\"type\":\"message_stop\"}");

            var final = chunks.OfType<ToolCallMetadataChunk>().Single(c => c.FinalArguments != null);
            Assert.That(final.FinalArguments, Is.EqualTo("{\"path\":"));

            var block = JArray.Parse(chunks.OfType<CompletionStreamChunk>().Single().ProviderState.ItemsJson).Single();
            Assert.That(((JObject)block["input"]).Count, Is.EqualTo(0));
        }

        [Test]
        public void ExtractDeltas_MessageStartAndSeveralMessageDeltas_KeepTheLatestCumulativeUsage()
        {
            var chunks = Feed(new MessagesSseParser(Source),
                "{\"type\":\"message_start\",\"message\":{\"usage\":{\"input_tokens\":10,\"cache_read_input_tokens\":5,\"cache_creation_input_tokens\":2,\"output_tokens\":1}}}",
                "{\"type\":\"message_delta\",\"usage\":{\"output_tokens\":5}}",
                "{\"type\":\"message_delta\",\"delta\":{\"stop_reason\":\"end_turn\"},\"usage\":{\"output_tokens\":12,\"output_tokens_details\":{\"thinking_tokens\":7}}}",
                "{\"type\":\"message_stop\"}");

            var completion = chunks.OfType<CompletionStreamChunk>().Single();

            Assert.That(completion.FinishReason, Is.EqualTo("stop"));
            Assert.That(completion.PromptTokens, Is.EqualTo(17));
            Assert.That(completion.CachedTokens, Is.EqualTo(5));
            Assert.That(completion.CompletionTokens, Is.EqualTo(12));
            Assert.That(completion.ReasoningTokens, Is.EqualTo(7));
            Assert.That(completion.TotalTokens, Is.EqualTo(29));
        }

        [Test]
        public void ExtractDeltas_RedactedAndEmptyThinking_AreSavedInOrderWithoutReasoningText()
        {
            var chunks = Feed(new MessagesSseParser(Source),
                "{\"type\":\"content_block_start\",\"index\":0,\"content_block\":{\"type\":\"thinking\",\"thinking\":\"\"}}",
                "{\"type\":\"content_block_delta\",\"index\":0,\"delta\":{\"type\":\"signature_delta\",\"signature\":\"sig-1\"}}",
                "{\"type\":\"content_block_stop\",\"index\":0}",
                "{\"type\":\"content_block_start\",\"index\":1,\"content_block\":{\"type\":\"redacted_thinking\",\"data\":\"enc-1\"}}",
                "{\"type\":\"content_block_stop\",\"index\":1}",
                "{\"type\":\"message_delta\",\"delta\":{\"stop_reason\":\"end_turn\"}}",
                "{\"type\":\"message_stop\"}");

            Assert.That(TextOf(chunks, ChunkKind.Reasoning), Is.Empty);

            var completion = chunks.OfType<CompletionStreamChunk>().Single();
            var blocks = JArray.Parse(completion.ProviderState.ItemsJson);
            Assert.That(blocks.Count, Is.EqualTo(2));
            Assert.That(blocks[0]["type"].Value<string>(), Is.EqualTo("thinking"));
            Assert.That(blocks[0]["thinking"].Value<string>(), Is.EqualTo(string.Empty));
            Assert.That(blocks[0]["signature"].Value<string>(), Is.EqualTo("sig-1"));
            Assert.That(blocks[1]["type"].Value<string>(), Is.EqualTo("redacted_thinking"));
            Assert.That(blocks[1]["data"].Value<string>(), Is.EqualTo("enc-1"));
        }

        [Test]
        public void ExtractDeltas_ErrorEvent_GivesErrorFromTheNestedErrorObject()
        {
            var chunks = Feed(new MessagesSseParser(Source), "{\"type\":\"error\",\"error\":{\"type\":\"overloaded_error\",\"message\":\"Overloaded\"}}");

            var error = chunks.OfType<ErrorStreamChunk>().Single();
            Assert.That(error.Message, Is.EqualTo("Overloaded"));
            Assert.That(error.ErrorType, Is.EqualTo("overloaded_error"));
            Assert.That(chunks.OfType<CompletionStreamChunk>(), Is.Empty);
        }

        [Test]
        public void ExtractDeltas_ModelContextWindowExceeded_IsAnErrorWithTheOverflowCode()
        {
            var chunks = Feed(new MessagesSseParser(Source),
                "{\"type\":\"message_delta\",\"delta\":{\"stop_reason\":\"model_context_window_exceeded\"}}",
                "{\"type\":\"message_stop\"}");

            var error = chunks.OfType<ErrorStreamChunk>().Single();
            Assert.That(error.ErrorCode, Is.EqualTo("context_length_exceeded"));
            Assert.That(chunks.OfType<CompletionStreamChunk>(), Is.Empty);

            var result = new StreamCompletionResult
            {
                ErrorMessage = error.Message,
                ErrorCode = error.ErrorCode,
                ErrorType = error.ErrorType,
                StopReason = StreamStopReason.Error
            };

            Assert.That(ContextOverflowDetector.IsContextOverflow(result), Is.True, "recognized as overflow without a known context size");
        }

        [Test]
        public void ExtractDeltas_UnfinishedCallWithSuccessfulStop_IsAnError()
        {
            var chunks = Feed(new MessagesSseParser(Source),
                "{\"type\":\"content_block_start\",\"index\":0,\"content_block\":{\"type\":\"tool_use\",\"id\":\"toolu_a\",\"name\":\"find_files\",\"input\":{}}}",
                "{\"type\":\"message_delta\",\"delta\":{\"stop_reason\":\"end_turn\"}}",
                "{\"type\":\"message_stop\"}");

            Assert.That(chunks.OfType<ErrorStreamChunk>().Single().Message, Is.EqualTo("The response ended before a tool call was finished."));
            Assert.That(chunks.OfType<CompletionStreamChunk>(), Is.Empty);
        }

        [Test]
        public void ExtractDeltas_MessageStop_SendsOnlyOneCompletion()
        {
            var parser = new MessagesSseParser(Source);

            var chunks = Feed(parser,
                "{\"type\":\"message_delta\",\"delta\":{\"stop_reason\":\"end_turn\"}}",
                "{\"type\":\"message_stop\"}",
                "{\"type\":\"message_stop\"}");

            Assert.That(chunks.OfType<CompletionStreamChunk>().Count(), Is.EqualTo(1));
        }

        [Test]
        public async Task StreamWithoutMessageStop_IsAnError()
        {
            var settings = new Mock<ISettingsManager>();
            settings.Setup(s => s.Current).Returns(new AppSettings { StreamInactivityTimeoutSeconds = 0 });
            var processor = new StreamProcessor(new TokenSpeedCalculator(10), settings.Object);
            string stream = "data: {\"type\":\"content_block_delta\",\"index\":0,\"delta\":{\"type\":\"text_delta\",\"text\":\"hi\"}}\n";

            using (var memory = new MemoryStream(Encoding.UTF8.GetBytes(stream)))
            {
                var result = await processor.ProcessStreamAsync(memory, new MessagesSseParser(Source), CancellationToken.None, null, 1).ConfigureAwait(false);

                Assert.That(result.ErrorMessage, Is.EqualTo("The response stream ended before the model finished."));
                Assert.That(result.StopReason, Is.EqualTo(StreamStopReason.Error));
            }
        }
    }
}
