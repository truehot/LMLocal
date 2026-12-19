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
    /// <summary>Two real rounds over the Responses protocol: the original answer items of the first round go back unchanged in the second request.</summary>
    [TestFixture]
    public class ResponsesTwoRoundTests
    {
        private const string ReasoningItem = "{\"id\":\"rs_1\",\"type\":\"reasoning\",\"summary\":[{\"type\":\"summary_text\",\"text\":\"Thinking hard\"}],\"encrypted_content\":\"enc-1\"}";
        private const string MessageItem = "{\"id\":\"msg_1\",\"type\":\"message\",\"role\":\"assistant\",\"status\":\"completed\",\"phase\":\"commentary\",\"content\":[{\"type\":\"output_text\",\"text\":\"Let me look.\"}]}";
        private const string CallAItem = "{\"id\":\"fc_1\",\"type\":\"function_call\",\"call_id\":\"call_a\",\"name\":\"read_file_lines\",\"arguments\":\"{\\\"path\\\":\\\"a.cs\\\"}\",\"status\":\"completed\"}";
        private const string CallBItem = "{\"id\":\"fc_2\",\"type\":\"function_call\",\"call_id\":\"call_b\",\"name\":\"find_files\",\"arguments\":\"{\\\"pattern\\\":\\\"*.cs\\\"}\",\"status\":\"completed\"}";

        private static string Event(string json)
        {
            return "data: " + json;
        }

        private static string Round1Stream()
        {
            var lines = new[]
            {
                Event("{\"type\":\"response.output_item.added\",\"output_index\":0,\"item\":{\"id\":\"rs_1\",\"type\":\"reasoning\",\"summary\":[]}}"),
                Event("{\"type\":\"response.reasoning_summary_text.delta\",\"output_index\":0,\"summary_index\":0,\"delta\":\"Thinking\"}"),
                Event("{\"type\":\"response.reasoning_summary_text.delta\",\"output_index\":0,\"summary_index\":0,\"delta\":\" hard\"}"),
                Event("{\"type\":\"response.output_item.done\",\"output_index\":0,\"item\":" + ReasoningItem + "}"),
                Event("{\"type\":\"response.output_item.added\",\"output_index\":1,\"item\":{\"id\":\"msg_1\",\"type\":\"message\",\"role\":\"assistant\",\"status\":\"in_progress\",\"content\":[],\"phase\":\"commentary\"}}"),
                Event("{\"type\":\"response.output_text.delta\",\"output_index\":1,\"content_index\":0,\"delta\":\"Let me \"}"),
                Event("{\"type\":\"response.output_text.delta\",\"output_index\":1,\"content_index\":0,\"delta\":\"look.\"}"),
                Event("{\"type\":\"response.output_item.done\",\"output_index\":1,\"item\":" + MessageItem + "}"),
                Event("{\"type\":\"response.output_item.added\",\"output_index\":2,\"item\":{\"id\":\"fc_1\",\"type\":\"function_call\",\"call_id\":\"call_a\",\"name\":\"read_file_lines\",\"arguments\":\"\"}}"),
                Event("{\"type\":\"response.function_call_arguments.delta\",\"output_index\":2,\"delta\":\"{\\\"path\\\":\"}"),
                Event("{\"type\":\"response.function_call_arguments.delta\",\"output_index\":2,\"delta\":\"\\\"a.cs\\\"}\"}"),
                Event("{\"type\":\"response.output_item.done\",\"output_index\":2,\"item\":" + CallAItem + "}"),
                Event("{\"type\":\"response.output_item.added\",\"output_index\":3,\"item\":{\"id\":\"fc_2\",\"type\":\"function_call\",\"call_id\":\"call_b\",\"name\":\"find_files\",\"arguments\":\"\"}}"),
                Event("{\"type\":\"response.function_call_arguments.delta\",\"output_index\":3,\"delta\":\"{\\\"pattern\\\":\\\"*.cs\\\"}\"}"),
                Event("{\"type\":\"response.output_item.done\",\"output_index\":3,\"item\":" + CallBItem + "}"),
                Event("{\"type\":\"response.completed\",\"response\":{\"id\":\"resp_1\",\"status\":\"completed\",\"output\":[" + ReasoningItem + "," + MessageItem + "," + CallAItem + "," + CallBItem + "],\"usage\":{\"input_tokens\":120,\"output_tokens\":30,\"total_tokens\":150}}}")
            };

            return string.Join("\n", lines) + "\n";
        }

        private static string Round2Stream()
        {
            var lines = new[]
            {
                Event("{\"type\":\"response.output_text.delta\",\"output_index\":0,\"delta\":\"Done.\"}"),
                Event("{\"type\":\"response.completed\",\"response\":{\"id\":\"resp_2\",\"status\":\"completed\",\"output\":[],\"usage\":{\"input_tokens\":150,\"output_tokens\":2,\"total_tokens\":152}}}")
            };

            return string.Join("\n", lines) + "\n";
        }

        private static ProtocolRoundFixture CreateFixture(params string[] streams)
        {
            return ProtocolRoundFixture.Create("openairesponses", "https://api.openai.com", streams);
        }

        [Test]
        public async Task TwoRounds_SecondRequestSendsTheOriginalAnswerItemsBackUnchanged()
        {
            var fixture = CreateFixture(Round1Stream(), Round2Stream());

            var first = await fixture.Service.RunAsync(new StreamRoundRequest
            {
                History = fixture.History,
                Prompt = "Look at a.cs",
                ModelId = "gpt-6-luna",
                ReasoningEffort = "medium"
            }, CancellationToken.None).ConfigureAwait(false);

            Assert.That(first.Outcome, Is.EqualTo(StreamRoundOutcome.ToolCalls));
            Assert.That(first.Stream.ContentResponse, Is.EqualTo("Let me look."));
            Assert.That(first.Stream.Reasoning, Is.EqualTo("Thinking hard"));
            Assert.That(first.Stream.ToolCalls.Count, Is.EqualTo(2));

            var second = await fixture.Service.RunAsync(new StreamRoundRequest
            {
                History = fixture.History,
                IsToolRound = true,
                ToolResults = new List<ToolResultMessage>
                {
                    new ToolResultMessage { ToolCallId = "call_a", ToolName = "read_file_lines", Result = "line one\nline two" },
                    new ToolResultMessage { ToolCallId = "call_b", ToolName = "find_files", Result = "a.cs\nb.cs" }
                },
                ModelId = "gpt-6-luna",
                ReasoningEffort = "medium"
            }, CancellationToken.None).ConfigureAwait(false);

            Assert.That(second.Outcome, Is.EqualTo(StreamRoundOutcome.Completed));
            Assert.That(fixture.Handler.Bodies.Count, Is.EqualTo(2));

            var firstRequest = JObject.Parse(fixture.Handler.Bodies[0]);
            Assert.That(firstRequest["instructions"].Value<string>(), Is.EqualTo("You are helpful."));
            Assert.That(firstRequest["store"].Value<bool>(), Is.False);
            Assert.That(firstRequest["reasoning"]["effort"].Value<string>(), Is.EqualTo("medium"));
            Assert.That(firstRequest["reasoning"]["summary"].Value<string>(), Is.EqualTo("auto"));
            Assert.That(firstRequest["tools"][0]["strict"].Value<bool>(), Is.False);

            var input = (JArray)JObject.Parse(fixture.Handler.Bodies[1])["input"];
            var kinds = input.Select(item => item["type"]?.Value<string>() ?? item["role"]?.Value<string>()).ToList();

            Assert.That(kinds, Is.EqualTo(new[]
            {
                "user", "reasoning", "message", "function_call", "function_call", "function_call_output", "function_call_output"
            }), "the saved items go back in their own order, once each");

            Assert.That(input[1]["encrypted_content"].Value<string>(), Is.EqualTo("enc-1"));
            Assert.That(input[2]["phase"].Value<string>(), Is.EqualTo("commentary"));
            Assert.That(input[2]["content"][0]["text"].Value<string>(), Is.EqualTo("Let me look."));
            Assert.That(input[3]["call_id"].Value<string>(), Is.EqualTo("call_a"));
            Assert.That(input[3]["arguments"].Value<string>(), Is.EqualTo("{\"path\":\"a.cs\"}"));
            Assert.That(input[4]["call_id"].Value<string>(), Is.EqualTo("call_b"));
            Assert.That(input[5]["call_id"].Value<string>(), Is.EqualTo("call_a"));
            Assert.That(input[5]["output"].Value<string>(), Is.EqualTo("line one\nline two"));
            Assert.That(input[6]["call_id"].Value<string>(), Is.EqualTo("call_b"));

            Assert.That(input.OfType<JObject>().Count(item => item["role"]?.Value<string>() == "assistant"), Is.EqualTo(1), "no second assistant message is built next to the saved one");
            Assert.That(input.OfType<JObject>().Count(item => item["type"]?.Value<string>() == "function_call"), Is.EqualTo(2), "the calls of the saved items are not repeated");
            Assert.That(input.ToString().Split(new[] { "Let me look." }, System.StringSplitOptions.None).Length - 1, Is.EqualTo(1), "the text lives only in the saved item");
        }

        [Test]
        public async Task ProfileChangedBetweenRounds_SecondRequestIsBuiltFromHistory()
        {
            var fixture = CreateFixture(Round1Stream(), Round2Stream());

            await fixture.Service.RunAsync(new StreamRoundRequest
            {
                History = fixture.History,
                Prompt = "Look at a.cs",
                ModelId = "gpt-6-luna"
            }, CancellationToken.None).ConfigureAwait(false);

            fixture.Settings.ProviderId = 8;

            await fixture.Service.RunAsync(new StreamRoundRequest
            {
                History = fixture.History,
                IsToolRound = true,
                ToolResults = new List<ToolResultMessage>
                {
                    new ToolResultMessage { ToolCallId = "call_a", ToolName = "read_file_lines", Result = "line one" },
                    new ToolResultMessage { ToolCallId = "call_b", ToolName = "find_files", Result = "a.cs" }
                },
                ModelId = "gpt-6-luna"
            }, CancellationToken.None).ConfigureAwait(false);

            var input = (JArray)JObject.Parse(fixture.Handler.Bodies[1])["input"];
            var kinds = input.Select(item => item["type"]?.Value<string>() ?? item["role"]?.Value<string>()).ToList();

            Assert.That(kinds, Is.EqualTo(new[]
            {
                "user", "assistant", "function_call", "function_call", "function_call_output", "function_call_output"
            }), "the reasoning of another profile is not sent");
        }

        [Test]
        public async Task RoundWithoutTerminalEvent_IsAnErrorAndKeepsTheToolCallOutOfHistory()
        {
            var streamWithoutCompletion = string.Join("\n", new[]
            {
                Event("{\"type\":\"response.output_text.delta\",\"output_index\":0,\"delta\":\"Let me look.\"}"),
                Event("{\"type\":\"response.output_item.added\",\"output_index\":1,\"item\":{\"id\":\"fc_1\",\"type\":\"function_call\",\"call_id\":\"call_a\",\"name\":\"read_file_lines\",\"arguments\":\"\"}}"),
                Event("{\"type\":\"response.function_call_arguments.delta\",\"output_index\":1,\"delta\":\"{\\\"path\\\":\\\"a.cs\\\"}\"}")
            }) + "\n";

            var fixture = CreateFixture(streamWithoutCompletion);

            var result = await fixture.Service.RunAsync(new StreamRoundRequest
            {
                History = fixture.History,
                Prompt = "Look at a.cs",
                ModelId = "gpt-6-luna"
            }, CancellationToken.None).ConfigureAwait(false);

            Assert.That(result.Outcome, Is.EqualTo(StreamRoundOutcome.Error));
            Assert.That(result.Stream.ErrorMessage, Is.EqualTo("The response stream ended before the model finished."));

            var history = fixture.History.GetHistoryCopy();
            Assert.That(history.Count(m => m.Role == "assistant"), Is.EqualTo(0), "the unfinished answer is not committed");
            Assert.That(history.Any(m => m.ToolCalls != null && m.ToolCalls.Count > 0), Is.False, "no tool call is queued for execution");
        }
    }
}
