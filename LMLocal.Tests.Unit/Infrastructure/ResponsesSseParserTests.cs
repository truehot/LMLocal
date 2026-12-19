using System.Collections.Generic;
using System.Linq;
using LMLocal.Application.ChatSessionStream;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.LlmApi.Protocols.OpenAiResponses;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure
{
    /// <summary>What the Responses event stream parser hands to the stream processor for every event type.</summary>
    [TestFixture]
    public class ResponsesSseParserTests
    {
        private const string Source = "responses|https://api.openai.com|7|gpt-6-luna";

        private const string AddedCallA = "{\"type\":\"response.output_item.added\",\"output_index\":2,\"item\":{\"id\":\"fc_1\",\"type\":\"function_call\",\"call_id\":\"call_a\",\"name\":\"read_file_lines\",\"arguments\":\"\"}}";
        private const string AddedCallB = "{\"type\":\"response.output_item.added\",\"output_index\":3,\"item\":{\"id\":\"fc_2\",\"type\":\"function_call\",\"call_id\":\"call_b\",\"name\":\"find_files\",\"arguments\":\"\"}}";
        private const string DoneCallA = "{\"type\":\"response.output_item.done\",\"output_index\":2,\"item\":{\"id\":\"fc_1\",\"type\":\"function_call\",\"call_id\":\"call_a\",\"name\":\"read_file_lines\",\"arguments\":\"{\\\"path\\\":\\\"a.cs\\\"}\"}}";
        private const string DoneCallB = "{\"type\":\"response.output_item.done\",\"output_index\":3,\"item\":{\"id\":\"fc_2\",\"type\":\"function_call\",\"call_id\":\"call_b\",\"name\":\"find_files\",\"arguments\":\"{\\\"pattern\\\":\\\"*.cs\\\"}\"}}";
        private const string CompletedWithoutCalls = "{\"type\":\"response.completed\",\"response\":{\"id\":\"resp_1\",\"status\":\"completed\",\"output\":[],\"usage\":{\"input_tokens\":100,\"output_tokens\":20,\"total_tokens\":120,\"input_tokens_details\":{\"cached_tokens\":40},\"output_tokens_details\":{\"reasoning_tokens\":5}}}}";

        private static List<StreamChunk> Feed(ResponsesSseParser parser, params string[] events)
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
            Assert.That(new ResponsesSseParser(Source).RequiresCompletion, Is.True);
        }

        [TestCase("")]
        [TestCase("event: response.completed")]
        [TestCase("data: [DONE]")]
        [TestCase("data: { broken")]
        [TestCase("data: {\"type\":\"response.output_text.done\",\"text\":\"x\"}")]
        public void ExtractDeltas_LineWithoutUsefulEvent_GivesNothing(string line)
        {
            Assert.That(new ResponsesSseParser(Source).ExtractDeltas(line), Is.Empty);
        }

        [Test]
        public void ExtractDeltas_TextAndRefusalDeltas_GiveContent()
        {
            var parser = new ResponsesSseParser(Source);

            var chunks = Feed(parser,
                "{\"type\":\"response.output_text.delta\",\"delta\":\"Hel\"}",
                "{\"type\":\"response.output_text.delta\",\"delta\":\"lo\"}",
                "{\"type\":\"response.refusal.delta\",\"delta\":\" no\"}");

            Assert.That(TextOf(chunks, ChunkKind.Content), Is.EqualTo("Hello no"));
        }

        [Test]
        public void ExtractDeltas_ReasoningSummaryParts_AreSeparatedByABlankLine()
        {
            var parser = new ResponsesSseParser(Source);

            var chunks = Feed(parser,
                "{\"type\":\"response.reasoning_summary_text.delta\",\"summary_index\":0,\"delta\":\"one\"}",
                "{\"type\":\"response.reasoning_summary_text.delta\",\"summary_index\":0,\"delta\":\" two\"}",
                "{\"type\":\"response.reasoning_summary_text.delta\",\"summary_index\":1,\"delta\":\"three\"}");

            Assert.That(TextOf(chunks, ChunkKind.Reasoning), Is.EqualTo("one two\n\nthree"));
        }

        [Test]
        public void ExtractDeltas_TwoParallelCalls_GiveMetadataArgumentsAndToolCallFinish()
        {
            var parser = new ResponsesSseParser(Source);

            var chunks = Feed(parser,
                AddedCallA,
                "{\"type\":\"response.function_call_arguments.delta\",\"output_index\":2,\"delta\":\"{\\\"path\\\":\"}",
                "{\"type\":\"response.function_call_arguments.delta\",\"output_index\":2,\"delta\":\"\\\"a.cs\\\"}\"}",
                AddedCallB,
                "{\"type\":\"response.function_call_arguments.delta\",\"output_index\":3,\"delta\":\"{\\\"pattern\\\":\\\"*.cs\\\"}\"}",
                DoneCallA,
                DoneCallB,
                CompletedWithoutCalls);

            var metadata = chunks.OfType<ToolCallMetadataChunk>().Where(c => c.FinalArguments == null).ToList();
            Assert.That(metadata.Count, Is.EqualTo(2));
            Assert.That(metadata[0].Index, Is.EqualTo(2));
            Assert.That(metadata[0].CallId, Is.EqualTo("call_a"));
            Assert.That(metadata[0].FunctionName, Is.EqualTo("read_file_lines"));
            Assert.That(metadata[1].Index, Is.EqualTo(3));
            Assert.That(metadata[1].CallId, Is.EqualTo("call_b"));

            string argumentsA = string.Concat(chunks
                .OfType<TextStreamChunk>()
                .Where(c => c.Kind == ChunkKind.ToolCallArguments && c.ToolCallIndex == 2)
                .Select(c => c.Text));
            Assert.That(argumentsA, Is.EqualTo("{\"path\":\"a.cs\"}"));

            var completion = chunks.OfType<CompletionStreamChunk>().Single();
            Assert.That(completion.FinishReason, Is.EqualTo("tool_calls"));
            Assert.That(completion.TotalTokens, Is.EqualTo(120));
            Assert.That(JArray.Parse(completion.ProviderState.ItemsJson).Select(item => item["call_id"].Value<string>()), Is.EqualTo(new[] { "call_a", "call_b" }));
        }

        [Test]
        public void ExtractDeltas_Completed_EmitsOneCompletionWithUsageAndProviderState()
        {
            var parser = new ResponsesSseParser(Source);

            var chunks = Feed(parser,
                "{\"type\":\"response.output_item.done\",\"output_index\":1,\"item\":{\"type\":\"message\",\"id\":\"msg_1\",\"role\":\"assistant\",\"phase\":\"final_answer\",\"content\":[{\"type\":\"output_text\",\"text\":\"Done\"}]}}",
                "{\"type\":\"response.output_item.done\",\"output_index\":0,\"item\":{\"type\":\"reasoning\",\"id\":\"rs_1\",\"encrypted_content\":\"enc-1\",\"summary\":[]}}",
                CompletedWithoutCalls);

            var completion = chunks.OfType<CompletionStreamChunk>().Single();

            Assert.That(completion.FinishReason, Is.EqualTo("stop"));
            Assert.That(completion.TotalTokens, Is.EqualTo(120));
            Assert.That(completion.PromptTokens, Is.EqualTo(100));
            Assert.That(completion.CompletionTokens, Is.EqualTo(20));
            Assert.That(completion.CachedTokens, Is.EqualTo(40));
            Assert.That(completion.ReasoningTokens, Is.EqualTo(5));
            Assert.That(completion.ProviderState, Is.Not.Null);
            Assert.That(completion.ProviderState.Source, Is.EqualTo(Source));

            var items = JArray.Parse(completion.ProviderState.ItemsJson);
            Assert.That(items.Count, Is.EqualTo(2));
            Assert.That(items[0]["encrypted_content"].Value<string>(), Is.EqualTo("enc-1"), "items follow their output index");
            Assert.That(items[1]["phase"].Value<string>(), Is.EqualTo("final_answer"));
        }

        [Test]
        public void ExtractDeltas_CompletedWithoutDoneItems_HasNoProviderState()
        {
            var chunks = Feed(new ResponsesSseParser(Source), CompletedWithoutCalls);

            var completion = chunks.OfType<CompletionStreamChunk>().Single();

            Assert.That(completion.ProviderState, Is.Null);
            Assert.That(completion.FinishReason, Is.EqualTo("stop"));
        }

        [Test]
        public void ExtractDeltas_IncompleteMaxOutputTokens_GivesLengthAndUsage()
        {
            var parser = new ResponsesSseParser(Source);

            var chunks = Feed(parser, "{\"type\":\"response.incomplete\",\"response\":{\"status\":\"incomplete\",\"incomplete_details\":{\"reason\":\"max_output_tokens\"},\"usage\":{\"input_tokens\":10,\"output_tokens\":5,\"total_tokens\":15}}}");

            var completion = chunks.OfType<CompletionStreamChunk>().Single();
            Assert.That(completion.FinishReason, Is.EqualTo("length"));
            Assert.That(completion.TotalTokens, Is.EqualTo(15));
            Assert.That(completion.ProviderState, Is.Null);
            Assert.That(chunks.OfType<ErrorStreamChunk>(), Is.Empty);
        }

        [Test]
        public void ExtractDeltas_IncompleteContentFilter_GivesContentFilter()
        {
            var parser = new ResponsesSseParser(Source);

            var chunks = Feed(parser, "{\"type\":\"response.incomplete\",\"response\":{\"status\":\"incomplete\",\"incomplete_details\":{\"reason\":\"content_filter\"}}}");

            Assert.That(chunks.OfType<CompletionStreamChunk>().Single().FinishReason, Is.EqualTo("content_filter"));
        }

        [Test]
        public void ExtractDeltas_IncompleteOtherReason_GivesErrorNamedByTheReason()
        {
            var parser = new ResponsesSseParser(Source);

            var chunks = Feed(parser, "{\"type\":\"response.incomplete\",\"response\":{\"status\":\"incomplete\",\"incomplete_details\":{\"reason\":\"model_window_exceeded\"}}}");

            var error = chunks.OfType<ErrorStreamChunk>().Single();
            Assert.That(error.Message, Does.Contain("model_window_exceeded"));
            Assert.That(error.ErrorCode, Is.EqualTo("model_window_exceeded"));
            Assert.That(chunks.OfType<CompletionStreamChunk>(), Is.Empty);
        }

        [Test]
        public void ExtractDeltas_Failed_GivesErrorFromResponseError()
        {
            var parser = new ResponsesSseParser(Source);

            var chunks = Feed(parser, "{\"type\":\"response.failed\",\"response\":{\"status\":\"failed\",\"error\":{\"code\":\"context_length_exceeded\",\"message\":\"Too long\",\"type\":\"invalid_request_error\"}}}");

            var error = chunks.OfType<ErrorStreamChunk>().Single();
            Assert.That(error.Message, Is.EqualTo("Too long"));
            Assert.That(error.ErrorCode, Is.EqualTo("context_length_exceeded"));
            Assert.That(error.ErrorType, Is.EqualTo("invalid_request_error"));
            Assert.That(chunks.OfType<CompletionStreamChunk>(), Is.Empty);
        }

        [Test]
        public void ExtractDeltas_FailedContextLengthExceeded_IsSeenAsContextOverflow()
        {
            var parser = new ResponsesSseParser(Source);

            var chunks = Feed(parser, "{\"type\":\"response.failed\",\"response\":{\"status\":\"failed\",\"error\":{\"code\":\"context_length_exceeded\",\"message\":\"Too long\"}}}");

            var error = chunks.OfType<ErrorStreamChunk>().Single();
            var result = new StreamCompletionResult
            {
                ErrorMessage = error.Message,
                ErrorCode = error.ErrorCode,
                ErrorType = error.ErrorType,
                StopReason = StreamStopReason.Error
            };

            Assert.That(ContextOverflowDetector.IsContextOverflow(result), Is.True);
        }

        [Test]
        public void ExtractDeltas_FailedWithoutMessage_GivesGenericText()
        {
            var parser = new ResponsesSseParser(Source);

            var chunks = Feed(parser, "{\"type\":\"response.failed\",\"response\":{\"status\":\"failed\",\"error\":{}}}");

            var error = chunks.OfType<ErrorStreamChunk>().Single();
            Assert.That(error.Message, Is.Not.Null.And.Not.Empty);
        }

        [Test]
        public void ExtractDeltas_ErrorEvent_GivesErrorFromItsFields()
        {
            var parser = new ResponsesSseParser(Source);

            var chunks = Feed(parser, "{\"type\":\"error\",\"code\":\"server_error\",\"message\":\"Boom\"}");

            var error = chunks.OfType<ErrorStreamChunk>().Single();
            Assert.That(error.Message, Is.EqualTo("Boom"));
            Assert.That(error.ErrorCode, Is.EqualTo("server_error"));
        }

        [Test]
        public void ExtractDeltas_ErrorEventWithNestedError_GivesErrorFromTheObject()
        {
            var parser = new ResponsesSseParser(Source);

            var chunks = Feed(parser, "{\"type\":\"error\",\"error\":{\"type\":\"invalid_request_error\",\"code\":\"context_length_exceeded\",\"message\":\"Too long\"}}");

            var error = chunks.OfType<ErrorStreamChunk>().Single();
            Assert.That(error.Message, Is.EqualTo("Too long"));
            Assert.That(error.ErrorCode, Is.EqualTo("context_length_exceeded"));
            Assert.That(error.ErrorType, Is.EqualTo("invalid_request_error"));
        }

        [TestCase("{\"type\":\"response.failed\",\"response\":{\"error\":null}}")]
        [TestCase("{\"type\":\"response.failed\"}")]
        [TestCase("{\"type\":\"response.incomplete\",\"response\":{}}")]
        public void ExtractDeltas_UnfinishedAnswerWithoutStatus_IsAnError(string line)
        {
            var chunks = Feed(new ResponsesSseParser(Source), line);

            Assert.That(chunks.OfType<ErrorStreamChunk>().Single().Message, Is.Not.Null.And.Not.Empty);
            Assert.That(chunks.OfType<CompletionStreamChunk>(), Is.Empty);
        }

        [Test]
        public void ExtractDeltas_SecondReasoningItem_IsSeparatedByABlankLine()
        {
            var chunks = Feed(new ResponsesSseParser(Source),
                "{\"type\":\"response.reasoning_summary_text.delta\",\"output_index\":0,\"summary_index\":0,\"delta\":\"one\"}",
                "{\"type\":\"response.reasoning_summary_text.delta\",\"output_index\":2,\"summary_index\":0,\"delta\":\"two\"}",
                "{\"type\":\"response.reasoning_summary_text.delta\",\"output_index\":2,\"summary_index\":0,\"delta\":\" three\"}");

            Assert.That(TextOf(chunks, ChunkKind.Reasoning), Is.EqualTo("one\n\ntwo three"));
        }

        [Test]
        public void ExtractDeltas_SecondMessage_IsSeparatedByABlankLine()
        {
            var chunks = Feed(new ResponsesSseParser(Source),
                "{\"type\":\"response.output_text.delta\",\"output_index\":0,\"delta\":\"Let me \"}",
                "{\"type\":\"response.output_text.delta\",\"output_index\":0,\"delta\":\"look.\"}",
                "{\"type\":\"response.output_text.delta\",\"output_index\":2,\"delta\":\"Done.\"}");

            Assert.That(TextOf(chunks, ChunkKind.Content), Is.EqualTo("Let me look.\n\nDone."));
        }

        [Test]
        public void ExtractDeltas_FinishedCall_GivesItsCompleteArguments()
        {
            var chunks = Feed(new ResponsesSseParser(Source), DoneCallA);

            var call = chunks.OfType<ToolCallMetadataChunk>().Single();
            Assert.That(call.Index, Is.EqualTo(2));
            Assert.That(call.CallId, Is.EqualTo("call_a"));
            Assert.That(call.FunctionName, Is.EqualTo("read_file_lines"));
            Assert.That(call.FinalArguments, Is.EqualTo("{\"path\":\"a.cs\"}"));
        }

        [Test]
        public void ExtractDeltas_CompletedWithUnfinishedCall_IsAnError()
        {
            var chunks = Feed(new ResponsesSseParser(Source), AddedCallA, AddedCallB, DoneCallA, CompletedWithoutCalls);

            Assert.That(chunks.OfType<ErrorStreamChunk>().Single().Message, Is.EqualTo("The response ended before a tool call was finished."));
            Assert.That(chunks.OfType<CompletionStreamChunk>(), Is.Empty);
        }

        [Test]
        public void ExtractDeltas_DateText_StaysUnchanged()
        {
            const string date = "2026-12-18T10:00:00.1230Z";

            var chunks = Feed(new ResponsesSseParser(Source),
                "{\"type\":\"response.output_text.delta\",\"delta\":\"" + date + "\"}",
                "{\"type\":\"response.output_item.done\",\"output_index\":0,\"item\":{\"type\":\"message\",\"content\":[{\"type\":\"output_text\",\"text\":\"" + date + "\"}]}}",
                CompletedWithoutCalls);

            Assert.That(TextOf(chunks, ChunkKind.Content), Is.EqualTo(date));
            Assert.That(chunks.OfType<CompletionStreamChunk>().Single().ProviderState.ItemsJson, Does.Contain("\"" + date + "\""));
        }

        [Test]
        public void ExtractDeltas_DataLineWithoutSpace_IsRead()
        {
            var chunks = new ResponsesSseParser(Source).ExtractDeltas("data:{\"type\":\"response.output_text.delta\",\"delta\":\"hi\"}");

            Assert.That(TextOf(chunks, ChunkKind.Content), Is.EqualTo("hi"));
        }
    }
}
