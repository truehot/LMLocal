using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Application.ChatSessionStream;
using LMLocal.Core.Models;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure
{
    /// <summary>Real rounds over the Anthropic Messages protocol: saved blocks, the prefix fingerprint, broken calls and truncated answers.</summary>
    [TestFixture]
    public class MessagesTwoRoundTests
    {
        private const string ModelId = "claude-sonnet-5-5";

        private static string Event(string json)
        {
            return "data: " + json;
        }

        private static string Stream(params string[] lines)
        {
            return string.Join("\n", lines) + "\n";
        }

        private static string Round1Stream()
        {
            return Stream(
                Event("{\"type\":\"message_start\",\"message\":{\"role\":\"assistant\",\"content\":[],\"usage\":{\"input_tokens\":100,\"cache_read_input_tokens\":20,\"cache_creation_input_tokens\":10,\"output_tokens\":1}}}"),
                Event("{\"type\":\"content_block_start\",\"index\":0,\"content_block\":{\"type\":\"thinking\",\"thinking\":\"\"}}"),
                Event("{\"type\":\"content_block_delta\",\"index\":0,\"delta\":{\"type\":\"signature_delta\",\"signature\":\"sig-1\"}}"),
                Event("{\"type\":\"content_block_stop\",\"index\":0}"),
                Event("{\"type\":\"content_block_start\",\"index\":1,\"content_block\":{\"type\":\"text\",\"text\":\"\"}}"),
                Event("{\"type\":\"content_block_delta\",\"index\":1,\"delta\":{\"type\":\"text_delta\",\"text\":\"Let me \"}}"),
                Event("{\"type\":\"content_block_delta\",\"index\":1,\"delta\":{\"type\":\"text_delta\",\"text\":\"look.\"}}"),
                Event("{\"type\":\"content_block_stop\",\"index\":1}"),
                Event("{\"type\":\"content_block_start\",\"index\":2,\"content_block\":{\"type\":\"tool_use\",\"id\":\"toolu_a\",\"name\":\"read_file_lines\",\"input\":{}}}"),
                Event("{\"type\":\"content_block_delta\",\"index\":2,\"delta\":{\"type\":\"input_json_delta\",\"partial_json\":\"{\\\"path\\\":\"}}"),
                Event("{\"type\":\"content_block_delta\",\"index\":2,\"delta\":{\"type\":\"input_json_delta\",\"partial_json\":\"\\\"a.cs\\\"}\"}}"),
                Event("{\"type\":\"content_block_stop\",\"index\":2}"),
                Event("{\"type\":\"content_block_start\",\"index\":3,\"content_block\":{\"type\":\"tool_use\",\"id\":\"toolu_b\",\"name\":\"find_files\",\"input\":{}}}"),
                Event("{\"type\":\"content_block_delta\",\"index\":3,\"delta\":{\"type\":\"input_json_delta\",\"partial_json\":\"{\\\"pattern\\\":\\\"*.cs\\\"}\"}}"),
                Event("{\"type\":\"content_block_stop\",\"index\":3}"),
                Event("{\"type\":\"message_delta\",\"delta\":{\"stop_reason\":\"tool_use\"},\"usage\":{\"output_tokens\":30}}"),
                Event("{\"type\":\"message_stop\"}"));
        }

        private static string SimpleAnswerStream(string text)
        {
            return Stream(
                Event("{\"type\":\"message_start\",\"message\":{\"role\":\"assistant\",\"content\":[],\"usage\":{\"input_tokens\":150,\"cache_read_input_tokens\":50,\"cache_creation_input_tokens\":0,\"output_tokens\":1}}}"),
                Event("{\"type\":\"content_block_start\",\"index\":0,\"content_block\":{\"type\":\"text\",\"text\":\"\"}}"),
                Event("{\"type\":\"content_block_delta\",\"index\":0,\"delta\":{\"type\":\"text_delta\",\"text\":\"" + text + "\"}}"),
                Event("{\"type\":\"content_block_stop\",\"index\":0}"),
                Event("{\"type\":\"message_delta\",\"delta\":{\"stop_reason\":\"end_turn\"},\"usage\":{\"output_tokens\":2}}"),
                Event("{\"type\":\"message_stop\"}"));
        }

        private static string ModeBStream()
        {
            return Stream(
                Event("{\"type\":\"message_start\",\"message\":{\"role\":\"assistant\",\"content\":[],\"usage\":{\"input_tokens\":120,\"output_tokens\":1}}}"),
                Event("{\"type\":\"content_block_start\",\"index\":0,\"content_block\":{\"type\":\"thinking\",\"thinking\":\"\"}}"),
                Event("{\"type\":\"content_block_delta\",\"index\":0,\"delta\":{\"type\":\"thinking_delta\",\"thinking\":\"Mode B reasoning\"}}"),
                Event("{\"type\":\"content_block_delta\",\"index\":0,\"delta\":{\"type\":\"signature_delta\",\"signature\":\"sig-B\"}}"),
                Event("{\"type\":\"content_block_stop\",\"index\":0}"),
                Event("{\"type\":\"content_block_start\",\"index\":1,\"content_block\":{\"type\":\"text\",\"text\":\"\"}}"),
                Event("{\"type\":\"content_block_delta\",\"index\":1,\"delta\":{\"type\":\"text_delta\",\"text\":\"Mode B work.\"}}"),
                Event("{\"type\":\"content_block_stop\",\"index\":1}"),
                Event("{\"type\":\"content_block_start\",\"index\":2,\"content_block\":{\"type\":\"tool_use\",\"id\":\"toolu_c\",\"name\":\"get_symbol_info\",\"input\":{}}}"),
                Event("{\"type\":\"content_block_delta\",\"index\":2,\"delta\":{\"type\":\"input_json_delta\",\"partial_json\":\"{\\\"symbol\\\":\\\"Foo\\\"}\"}}"),
                Event("{\"type\":\"content_block_stop\",\"index\":2}"),
                Event("{\"type\":\"message_delta\",\"delta\":{\"stop_reason\":\"tool_use\"},\"usage\":{\"output_tokens\":20}}"),
                Event("{\"type\":\"message_stop\"}"));
        }

        private static ProtocolRoundFixture CreateFixture(params string[] streams)
        {
            return ProtocolRoundFixture.Create("anthropicmessages", "https://api.anthropic.com", streams);
        }

        private static JArray MessagesOf(ProtocolRoundFixture fixture, int index)
        {
            return (JArray)JObject.Parse(fixture.Handler.Bodies[index])["messages"];
        }

        private static List<string> BlockTypes(JObject message)
        {
            return ((JArray)message["content"]).Select(block => block["type"]?.Value<string>()).ToList();
        }

        private static JObject AssistantMessage(JArray messages, int index)
        {
            return (JObject)messages.Where(m => m["role"]?.Value<string>() == "assistant").ElementAt(index);
        }

        private static StreamRoundRequest ToolRound(ProtocolRoundFixture fixture, string systemPrompt, params ToolResultMessage[] results)
        {
            return new StreamRoundRequest
            {
                History = fixture.History,
                IsToolRound = true,
                ToolResults = new List<ToolResultMessage>(results),
                SystemPrompt = systemPrompt,
                ModelId = ModelId
            };
        }

        private static async Task<StreamRoundResult> RunFirstRoundAsync(ProtocolRoundFixture fixture, string systemPrompt = null)
        {
            return await fixture.Service.RunAsync(new StreamRoundRequest
            {
                History = fixture.History,
                Prompt = "Look at a.cs",
                SystemPrompt = systemPrompt,
                ModelId = ModelId
            }, CancellationToken.None).ConfigureAwait(false);
        }

        private static ToolResultMessage Result(string id, string tool, string text)
        {
            return new ToolResultMessage { ToolCallId = id, ToolName = tool, Result = text };
        }

        [Test]
        public async Task TwoRounds_SecondRequestSendsSavedBlocksAndBothResultsInOneUserMessage()
        {
            var fixture = CreateFixture(Round1Stream(), SimpleAnswerStream("Done."));

            var first = await RunFirstRoundAsync(fixture);

            Assert.That(first.Outcome, Is.EqualTo(StreamRoundOutcome.ToolCalls));
            Assert.That(first.Stream.ContentResponse, Is.EqualTo("Let me look."));
            Assert.That(first.Stream.ToolCalls.Count, Is.EqualTo(2));

            var second = await fixture.Service.RunAsync(
                ToolRound(fixture, null, Result("toolu_a", "read_file_lines", "line one\nline two"), Result("toolu_b", "find_files", "a.cs\nb.cs")),
                CancellationToken.None).ConfigureAwait(false);

            Assert.That(second.Outcome, Is.EqualTo(StreamRoundOutcome.Completed));
            Assert.That(fixture.Handler.Bodies.Count, Is.EqualTo(2));

            var firstRequest = JObject.Parse(fixture.Handler.Bodies[0]);
            Assert.That(firstRequest["max_tokens"].Value<int>(), Is.EqualTo(64000));
            Assert.That(firstRequest["stream"].Value<bool>(), Is.True);
            Assert.That(firstRequest["system"][0]["text"].Value<string>(), Is.EqualTo("You are helpful."));
            Assert.That(firstRequest["system"][0]["cache_control"]["type"].Value<string>(), Is.EqualTo("ephemeral"));
            Assert.That(firstRequest["cache_control"]["type"].Value<string>(), Is.EqualTo("ephemeral"));
            Assert.That(firstRequest["messages"][0]["role"].Value<string>(), Is.EqualTo("user"));
            Assert.That(firstRequest["messages"][0]["content"][0]["text"].Value<string>(), Is.EqualTo("Look at a.cs"));

            var messages = MessagesOf(fixture, 1);
            Assert.That(messages.Count, Is.EqualTo(3), "user, saved assistant answer and one message with both tool results");

            var assistant = (JObject)messages[1];
            Assert.That(assistant["role"].Value<string>(), Is.EqualTo("assistant"));
            Assert.That(BlockTypes(assistant), Is.EqualTo(new[] { "thinking", "text", "tool_use", "tool_use" }));
            Assert.That(assistant["content"][0]["thinking"].Value<string>(), Is.EqualTo(string.Empty));
            Assert.That(assistant["content"][0]["signature"].Value<string>(), Is.EqualTo("sig-1"));
            Assert.That(assistant["content"][1]["text"].Value<string>(), Is.EqualTo("Let me look."));
            Assert.That(assistant["content"][2]["id"].Value<string>(), Is.EqualTo("toolu_a"));
            Assert.That(assistant["content"][2]["name"].Value<string>(), Is.EqualTo("read_file_lines"));
            Assert.That(assistant["content"][2]["input"]["path"].Value<string>(), Is.EqualTo("a.cs"));
            Assert.That(assistant["content"][3]["id"].Value<string>(), Is.EqualTo("toolu_b"));
            Assert.That(assistant["content"][3]["input"]["pattern"].Value<string>(), Is.EqualTo("*.cs"));
            Assert.That(assistant.ToString(), Does.Not.Contain("cache_control"), "cache marks never go back inside saved blocks");

            var user = (JObject)messages[2];
            Assert.That(user["role"].Value<string>(), Is.EqualTo("user"));
            Assert.That(BlockTypes(user), Is.EqualTo(new[] { "tool_result", "tool_result" }), "the results of one round share one user message");
            Assert.That(user["content"][0]["tool_use_id"].Value<string>(), Is.EqualTo("toolu_a"));
            Assert.That(user["content"][0]["content"].Value<string>(), Is.EqualTo("line one\nline two"));
            Assert.That(user["content"][1]["tool_use_id"].Value<string>(), Is.EqualTo("toolu_b"));
            Assert.That(user["content"][1]["content"].Value<string>(), Is.EqualTo("a.cs\nb.cs"));

            var allAssistants = messages.Where(m => m["role"]?.Value<string>() == "assistant").ToList();
            Assert.That(allAssistants.Count, Is.EqualTo(1), "no second assistant message is built next to the saved one");
            Assert.That(messages.ToString().Split(new[] { "Let me look." }, StringSplitOptions.None).Length - 1, Is.EqualTo(1), "the text lives only in the saved blocks");
            Assert.That(messages.SelectMany(m => ((JArray)m["content"]).OfType<JObject>()).Count(b => b["type"]?.Value<string>() == "tool_use"), Is.EqualTo(2), "the calls are not repeated");
        }

        [Test]
        public async Task SystemChangedBetweenRounds_ThinkingIsDroppedAndTextAndCallsRemain()
        {
            var fixture = CreateFixture(Round1Stream(), SimpleAnswerStream("Done."));

            await RunFirstRoundAsync(fixture, "Mode A");

            await fixture.Service.RunAsync(
                ToolRound(fixture, "Mode B", Result("toolu_a", "read_file_lines", "line one"), Result("toolu_b", "find_files", "a.cs")),
                CancellationToken.None).ConfigureAwait(false);

            var assistant = AssistantMessage(MessagesOf(fixture, 1), 0);

            Assert.That(BlockTypes(assistant), Is.EqualTo(new[] { "text", "tool_use", "tool_use" }), "the thinking of another system prompt is not sent");
            Assert.That(assistant["content"][0]["text"].Value<string>(), Is.EqualTo("Let me look."));
            Assert.That(assistant["content"][1]["id"].Value<string>(), Is.EqualTo("toolu_a"));
        }

        [Test]
        public async Task ToolsChangedBetweenRounds_ThinkingIsDroppedAndTextAndCallsRemain()
        {
            var fixture = CreateFixture(Round1Stream(), SimpleAnswerStream("Done."));

            await RunFirstRoundAsync(fixture);
            fixture.SetTools("read_file_lines", "find_files", "get_symbol_info");

            await fixture.Service.RunAsync(
                ToolRound(fixture, null, Result("toolu_a", "read_file_lines", "line one"), Result("toolu_b", "find_files", "a.cs")),
                CancellationToken.None).ConfigureAwait(false);

            var assistant = AssistantMessage(MessagesOf(fixture, 1), 0);

            Assert.That(BlockTypes(assistant), Is.EqualTo(new[] { "text", "tool_use", "tool_use" }), "the thinking of another tool set is not sent");
            Assert.That(assistant["content"][0]["text"].Value<string>(), Is.EqualTo("Let me look."));
        }

        [Test]
        public async Task ModeReturnedBack_ReplaysOnlyTheMatchingModeBlocks()
        {
            var fixture = CreateFixture(Round1Stream(), ModeBStream(), SimpleAnswerStream("Done."));

            var first = await RunFirstRoundAsync(fixture, "Mode A");
            Assert.That(first.Outcome, Is.EqualTo(StreamRoundOutcome.ToolCalls));

            var second = await fixture.Service.RunAsync(
                ToolRound(fixture, "Mode B", Result("toolu_a", "read_file_lines", "line one"), Result("toolu_b", "find_files", "a.cs")),
                CancellationToken.None).ConfigureAwait(false);
            Assert.That(second.Outcome, Is.EqualTo(StreamRoundOutcome.ToolCalls));

            var third = await fixture.Service.RunAsync(
                ToolRound(fixture, "Mode A", Result("toolu_c", "get_symbol_info", "class Foo")),
                CancellationToken.None).ConfigureAwait(false);
            Assert.That(third.Outcome, Is.EqualTo(StreamRoundOutcome.Completed));

            var messages = MessagesOf(fixture, 2);
            Assert.That(messages.Count, Is.EqualTo(5), "the whole history of both modes fits into the request");

            var modeA = AssistantMessage(messages, 0);
            Assert.That(BlockTypes(modeA), Is.EqualTo(new[] { "thinking", "text", "tool_use", "tool_use" }), "the blocks of Mode A match again");
            Assert.That(modeA["content"][0]["signature"].Value<string>(), Is.EqualTo("sig-1"));

            var modeB = AssistantMessage(messages, 1);
            Assert.That(BlockTypes(modeB), Is.EqualTo(new[] { "text", "tool_use" }), "the blocks of Mode B do not match the current system prompt");
            Assert.That(modeB["content"][0]["text"].Value<string>(), Is.EqualTo("Mode B work."));
            Assert.That(modeB["content"][1]["id"].Value<string>(), Is.EqualTo("toolu_c"));
        }

        [Test]
        public async Task AfterCompaction_SignedBlocksAreNotSent()
        {
            var fixture = CreateFixture(Round1Stream(), SimpleAnswerStream("Done."), SimpleAnswerStream("Continuing."));

            await RunFirstRoundAsync(fixture);

            await fixture.Service.RunAsync(
                ToolRound(fixture, null, Result("toolu_a", "read_file_lines", "line one"), Result("toolu_b", "find_files", "a.cs")),
                CancellationToken.None).ConfigureAwait(false);

            var snapshot = fixture.History.GetHistoryCopy();
            Assert.That(await fixture.History.ReplaceHistoryAndPersistAsync(null, snapshot, snapshot.Count, null).ConfigureAwait(false), Is.True);

            await fixture.Service.RunAsync(new StreamRoundRequest
            {
                History = fixture.History,
                Prompt = "Continue",
                ModelId = ModelId
            }, CancellationToken.None).ConfigureAwait(false);

            var messages = MessagesOf(fixture, 2);
            var assistant = AssistantMessage(messages, 0);

            Assert.That(BlockTypes(assistant), Is.EqualTo(new[] { "text", "tool_use", "tool_use" }), "compaction stripped the provider state, so signed thinking is not sent");
            Assert.That(messages.ToString(), Does.Not.Contain("\"signature\""), "no signed block survives the compaction");
        }

        [Test]
        public async Task UnfinishedToolUse_WithEndTurn_IsErrorAndQueuesNoCall()
        {
            var stream = Stream(
                Event("{\"type\":\"message_start\",\"message\":{\"role\":\"assistant\",\"content\":[],\"usage\":{\"input_tokens\":10,\"output_tokens\":1}}}"),
                Event("{\"type\":\"content_block_start\",\"index\":0,\"content_block\":{\"type\":\"tool_use\",\"id\":\"toolu_x\",\"name\":\"read_file_lines\",\"input\":{}}}"),
                Event("{\"type\":\"content_block_delta\",\"index\":0,\"delta\":{\"type\":\"input_json_delta\",\"partial_json\":\"{\\\"path\\\":\\\"a.cs\\\"}\"}}"),
                Event("{\"type\":\"message_delta\",\"delta\":{\"stop_reason\":\"end_turn\"},\"usage\":{\"output_tokens\":5}}"),
                Event("{\"type\":\"message_stop\"}"));

            var fixture = CreateFixture(stream);

            var result = await RunFirstRoundAsync(fixture);

            Assert.That(result.Outcome, Is.EqualTo(StreamRoundOutcome.Error));
            Assert.That(result.Stream.ErrorMessage, Is.EqualTo("The response ended before a tool call was finished."));
            Assert.That(fixture.History.GetHistoryCopy().Any(m => m.Role == "assistant" && m.ToolCalls != null && m.ToolCalls.Count > 0), Is.False, "no unfinished call is queued for execution");
        }

        [Test]
        public async Task BrokenArguments_MarkCallInvalid()
        {
            var stream = Stream(
                Event("{\"type\":\"message_start\",\"message\":{\"role\":\"assistant\",\"content\":[],\"usage\":{\"input_tokens\":10,\"output_tokens\":1}}}"),
                Event("{\"type\":\"content_block_start\",\"index\":0,\"content_block\":{\"type\":\"tool_use\",\"id\":\"toolu_x\",\"name\":\"read_file_lines\",\"input\":{}}}"),
                Event("{\"type\":\"content_block_delta\",\"index\":0,\"delta\":{\"type\":\"input_json_delta\",\"partial_json\":\"{\\\"path\\\":\"}}"),
                Event("{\"type\":\"content_block_stop\",\"index\":0}"),
                Event("{\"type\":\"message_delta\",\"delta\":{\"stop_reason\":\"tool_use\"},\"usage\":{\"output_tokens\":5}}"),
                Event("{\"type\":\"message_stop\"}"));

            var fixture = CreateFixture(stream);

            var result = await RunFirstRoundAsync(fixture);

            Assert.That(result.Stream.ToolCalls.Count, Is.EqualTo(1));
            Assert.That(result.Stream.ToolCalls[0].IsInvalid, Is.True);
            Assert.That(result.Stream.ToolCalls[0].ArgumentsJson, Is.EqualTo("{}"));
        }

        [Test]
        public async Task ToolCallInTruncatedAnswer_IsDiscarded()
        {
            var stream = Stream(
                Event("{\"type\":\"message_start\",\"message\":{\"role\":\"assistant\",\"content\":[],\"usage\":{\"input_tokens\":10,\"output_tokens\":1}}}"),
                Event("{\"type\":\"content_block_start\",\"index\":0,\"content_block\":{\"type\":\"text\",\"text\":\"\"}}"),
                Event("{\"type\":\"content_block_delta\",\"index\":0,\"delta\":{\"type\":\"text_delta\",\"text\":\"Partial\"}}"),
                Event("{\"type\":\"content_block_stop\",\"index\":0}"),
                Event("{\"type\":\"content_block_start\",\"index\":1,\"content_block\":{\"type\":\"tool_use\",\"id\":\"toolu_x\",\"name\":\"read_file_lines\",\"input\":{}}}"),
                Event("{\"type\":\"content_block_delta\",\"index\":1,\"delta\":{\"type\":\"input_json_delta\",\"partial_json\":\"{\\\"path\\\":\\\"a.cs\\\"}\"}}"),
                Event("{\"type\":\"content_block_stop\",\"index\":1}"),
                Event("{\"type\":\"message_delta\",\"delta\":{\"stop_reason\":\"max_tokens\"},\"usage\":{\"output_tokens\":50}}"),
                Event("{\"type\":\"message_stop\"}"));

            var fixture = CreateFixture(stream);

            var result = await RunFirstRoundAsync(fixture);

            Assert.That(result.Outcome, Is.EqualTo(StreamRoundOutcome.Incomplete));
            Assert.That(result.Stream.ToolCalls, Is.Empty);

            var assistant = fixture.History.GetHistoryCopy().Single(m => m.Role == "assistant");
            Assert.That(assistant.ToolCalls == null || assistant.ToolCalls.Count == 0, Is.True, "a call of a truncated answer is not queued for execution");
            Assert.That(assistant.Content as string, Does.Contain("Partial"));
        }
    }
}
