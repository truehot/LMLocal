using System.Collections.Generic;
using System.Linq;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.LlmApi.Protocols.OpenAiResponses;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure
{
    /// <summary>The body an OpenAI Responses API request goes out with: instructions, input items, saved provider answers and parameters.</summary>
    [TestFixture]
    public class ResponsesRequestBuilderTests
    {
        private const string Source = "responses|https://api.openai.com|7|gpt-6-luna";

        private static JObject Build(MessageContext context, ModelContext model, IReadOnlyList<ToolDefinition> tools = null, string stateSource = Source, bool stream = true)
        {
            var json = new ResponsesRequestBuilder().BuildJson(context, model, stream, tools, stateSource);
            return JObject.Parse(json);
        }

        private static JObject BuildForUser(string prompt, ModelContext model = null)
        {
            return Build(new MessageContext(new[] { new ChatMessage("user", prompt) }), model ?? new ModelContext("m"));
        }

        [Test]
        public void BuildJson_NullContexts_Throw()
        {
            var builder = new ResponsesRequestBuilder();

            Assert.That(() => builder.BuildJson(null, new ModelContext("m"), true, null, Source), Throws.ArgumentNullException);
            Assert.That(() => builder.BuildJson(new MessageContext(new ChatMessage[0]), null, true, null, Source), Throws.ArgumentNullException);
        }

        [Test]
        public void BuildJson_SystemMessage_GoesToInstructionsAndNotToInput()
        {
            var context = new MessageContext(new[] { new ChatMessage("system", "You are helpful."), new ChatMessage("user", "hi") });

            var body = Build(context, new ModelContext("m"));

            Assert.That(body["instructions"].Value<string>(), Is.EqualTo("You are helpful."));
            var input = (JArray)body["input"];
            Assert.That(input.Count, Is.EqualTo(1));
            Assert.That(input[0]["role"].Value<string>(), Is.EqualTo("user"));
            Assert.That(input[0]["content"].Value<string>(), Is.EqualTo("hi"));
        }

        [Test]
        public void BuildJson_AlwaysStoresNothingAndSendsModelAndStreamFlag()
        {
            var body = BuildForUser("hi", new ModelContext("gpt-6-luna", maxOutputTokens: 1234));

            Assert.That(body["store"].Value<bool>(), Is.False);
            Assert.That(body["model"].Value<string>(), Is.EqualTo("gpt-6-luna"));
            Assert.That(body["stream"].Value<bool>(), Is.True);
            Assert.That(body["max_output_tokens"].Value<int>(), Is.EqualTo(1234));
            Assert.That(body["max_completion_tokens"], Is.Null);
        }

        [Test]
        public void BuildJson_AssistantWithTextOnly_GetsFinalAnswerPhase()
        {
            var context = new MessageContext(new[]
            {
                new ChatMessage("user", "hi"),
                new ChatMessage("assistant", "hello")
            });

            var input = (JArray)Build(context, new ModelContext("m"))["input"];

            Assert.That(input.Count, Is.EqualTo(2));
            Assert.That(input[1]["role"].Value<string>(), Is.EqualTo("assistant"));
            Assert.That(input[1]["content"].Value<string>(), Is.EqualTo("hello"));
            Assert.That(input[1]["phase"].Value<string>(), Is.EqualTo("final_answer"));
        }

        [Test]
        public void BuildJson_AssistantCallsAndToolResults_KeepOrderAndCallIds()
        {
            var assistant = new ChatMessage("assistant", "checking")
            {
                ToolCalls = new List<ChatToolCall>
                {
                    new ChatToolCall { Id = "call_a", Name = "read_file_lines", Arguments = "{\"path\":\"a.cs\"}" },
                    new ChatToolCall { Id = "call_b", Name = "find_files", Arguments = "{\"pattern\":\"*.cs\"}" }
                }
            };

            var context = new MessageContext(new[]
            {
                new ChatMessage("user", "hi"),
                assistant,
                new ChatMessage("tool", "file text", "call_a"),
                new ChatMessage("tool", "found", "call_b")
            });

            var input = (JArray)Build(context, new ModelContext("m"))["input"];

            Assert.That(input.Count, Is.EqualTo(6));
            Assert.That(input[1]["role"].Value<string>(), Is.EqualTo("assistant"));
            Assert.That(input[1]["phase"].Value<string>(), Is.EqualTo("commentary"));
            Assert.That(input[2]["type"].Value<string>(), Is.EqualTo("function_call"));
            Assert.That(input[2]["call_id"].Value<string>(), Is.EqualTo("call_a"));
            Assert.That(input[2]["name"].Value<string>(), Is.EqualTo("read_file_lines"));
            Assert.That(input[2]["arguments"].Value<string>(), Is.EqualTo("{\"path\":\"a.cs\"}"));
            Assert.That(input[3]["type"].Value<string>(), Is.EqualTo("function_call"));
            Assert.That(input[3]["call_id"].Value<string>(), Is.EqualTo("call_b"));
            Assert.That(input[4]["type"].Value<string>(), Is.EqualTo("function_call_output"));
            Assert.That(input[4]["call_id"].Value<string>(), Is.EqualTo("call_a"));
            Assert.That(input[4]["output"].Value<string>(), Is.EqualTo("file text"));
            Assert.That(input[5]["type"].Value<string>(), Is.EqualTo("function_call_output"));
            Assert.That(input[5]["call_id"].Value<string>(), Is.EqualTo("call_b"));
        }

        [Test]
        public void BuildJson_AssistantWithCallsAndNoText_SendsOnlyFunctionCalls()
        {
            var assistant = new ChatMessage("assistant", null)
            {
                ToolCalls = new List<ChatToolCall> { new ChatToolCall { Id = "call_a", Name = "find_files", Arguments = "{}" } }
            };

            var input = (JArray)Build(new MessageContext(new[] { assistant }), new ModelContext("m"))["input"];

            Assert.That(input.Count, Is.EqualTo(1));
            Assert.That(input[0]["type"].Value<string>(), Is.EqualTo("function_call"));
        }

        [Test]
        public void BuildJson_AssistantWithMatchingProviderState_SendsSavedItemsInsteadOfHistory()
        {
            const string saved = "[{\"type\":\"reasoning\",\"encrypted_content\":\"enc\"},{\"type\":\"message\",\"role\":\"assistant\",\"phase\":\"commentary\",\"content\":[{\"type\":\"output_text\",\"text\":\"Let me look.\"}]},{\"type\":\"function_call\",\"call_id\":\"call_a\",\"name\":\"read_file_lines\",\"arguments\":\"{}\"}]";
            var assistant = new ChatMessage("assistant", "Let me look.")
            {
                ToolCalls = new List<ChatToolCall> { new ChatToolCall { Id = "call_a", Name = "read_file_lines", Arguments = "{}" } },
                ProviderState = new ProviderState(Source, saved)
            };

            var context = new MessageContext(new[] { new ChatMessage("user", "hi"), assistant });

            var input = (JArray)Build(context, new ModelContext("m"))["input"];

            Assert.That(input.Count, Is.EqualTo(4), "the saved items replace the text and the calls of the message");
            Assert.That(input[1]["type"].Value<string>(), Is.EqualTo("reasoning"));
            Assert.That(input[1]["encrypted_content"].Value<string>(), Is.EqualTo("enc"));
            Assert.That(input[2]["phase"].Value<string>(), Is.EqualTo("commentary"));
            Assert.That(input[3]["type"].Value<string>(), Is.EqualTo("function_call"));
            Assert.That(input[3]["call_id"].Value<string>(), Is.EqualTo("call_a"));
            Assert.That(input.OfType<JObject>().Count(i => i["phase"]?.Value<string>() == "final_answer"), Is.EqualTo(0));
        }

        [TestCase("responses|https://api.openai.com|7|other-model", "another model")]
        [TestCase("responses|https://other.example.com|7|gpt-6-luna", "another endpoint")]
        [TestCase("responses|https://api.openai.com|8|gpt-6-luna", "another profile")]
        public void BuildJson_AssistantWithStateOfAnotherTarget_IsBuiltFromHistory(string otherSource, string reason)
        {
            var assistant = new ChatMessage("assistant", "answer")
            {
                ProviderState = new ProviderState(otherSource, "[{\"type\":\"message\"}]")
            };

            var context = new MessageContext(new[] { new ChatMessage("user", "hi"), assistant });

            var input = (JArray)Build(context, new ModelContext("m"), stateSource: Source)["input"];

            Assert.That(input.Count, Is.EqualTo(2), reason);
            Assert.That(input[1]["role"].Value<string>(), Is.EqualTo("assistant"), reason);
            Assert.That(input[1]["content"].Value<string>(), Is.EqualTo("answer"), reason);
            Assert.That(input[1]["phase"].Value<string>(), Is.EqualTo("final_answer"), reason);
        }

        [Test]
        public void BuildJson_AssistantWithEmptyOrBrokenState_IsBuiltFromHistory()
        {
            foreach (var itemsJson in new[] { "[]", "not json", null })
            {
                var assistant = new ChatMessage("assistant", "answer") { ProviderState = new ProviderState(Source, itemsJson) };
                var context = new MessageContext(new[] { new ChatMessage("user", "hi"), assistant });

                var input = (JArray)Build(context, new ModelContext("m"))["input"];

                Assert.That(input.Count, Is.EqualTo(2), itemsJson);
                Assert.That(input[1]["role"].Value<string>(), Is.EqualTo("assistant"), itemsJson);
            }
        }

        [Test]
        public void BuildJson_UserImages_SendInputTextAndInputImage()
        {
            var parts = new List<ContentPart>
            {
                new ContentPart { Type = "text", Text = "look at this" },
                new ContentPart { Type = "image_url", ImageUrl = new ImageUrlInfo { Url = "data:image/png;base64,AAA", Detail = "auto" } }
            };

            var body = Build(new MessageContext(new[] { new ChatMessage("user", parts) }), new ModelContext("m"));

            var content = (JArray)body["input"][0]["content"];
            Assert.That(content.Count, Is.EqualTo(2));
            Assert.That(content[0]["type"].Value<string>(), Is.EqualTo("input_text"));
            Assert.That(content[0]["text"].Value<string>(), Is.EqualTo("look at this"));
            Assert.That(content[1]["type"].Value<string>(), Is.EqualTo("input_image"));
            Assert.That(content[1]["image_url"].Value<string>(), Is.EqualTo("data:image/png;base64,AAA"));
            Assert.That(content[1]["detail"].Value<string>(), Is.EqualTo("auto"));
        }

        [Test]
        public void BuildJson_Tools_AreFlatFunctionsWithStrictFalse()
        {
            var tool = new ToolDefinition
            {
                Name = "read_file_lines",
                Description = "Reads lines.",
                Parameters = new ToolParameters
                {
                    Properties = new Dictionary<string, ToolDetails> { { "path", new ToolDetails { Type = "string" } } },
                    Required = new List<string> { "path" }
                }
            };

            var body = Build(new MessageContext(new ChatMessage[0]), new ModelContext("m"), new List<ToolDefinition> { tool });

            var definition = (JObject)body["tools"][0];
            Assert.That(definition["type"].Value<string>(), Is.EqualTo("function"));
            Assert.That(definition["name"].Value<string>(), Is.EqualTo("read_file_lines"));
            Assert.That(definition["description"].Value<string>(), Is.EqualTo("Reads lines."));
            Assert.That(definition["strict"].Value<bool>(), Is.False);
            Assert.That(definition["function"], Is.Null);
            Assert.That(definition["parameters"]["type"].Value<string>(), Is.EqualTo("object"));
            Assert.That(definition["parameters"]["properties"]["path"]["type"].Value<string>(), Is.EqualTo("string"));
            Assert.That(definition["parameters"]["required"][0].Value<string>(), Is.EqualTo("path"));
            Assert.That(body["tool_choice"].Value<string>(), Is.EqualTo("auto"));
            Assert.That(body["parallel_tool_calls"].Value<bool>(), Is.True);
        }

        [Test]
        public void BuildJson_NoTools_SendsNoToolFields()
        {
            var body = Build(new MessageContext(new ChatMessage[0]), new ModelContext("m"), new List<ToolDefinition>());

            Assert.That(body["tools"], Is.Null);
            Assert.That(body["tool_choice"], Is.Null);
            Assert.That(body["parallel_tool_calls"], Is.Null);
        }

        [Test]
        public void BuildJson_ReasoningMedium_SetsEffortAndSummaryAndDropsSampling()
        {
            var body = BuildForUser("hi", new ModelContext("m", temperature: 0.5, topP: 0.9, presencePenalty: 0.1, frequencyPenalty: 0.2, reasoning: "medium"));

            Assert.That(body["reasoning"]["effort"].Value<string>(), Is.EqualTo("medium"));
            Assert.That(body["reasoning"]["summary"].Value<string>(), Is.EqualTo("auto"));
            Assert.That(body["temperature"], Is.Null);
            Assert.That(body["top_p"], Is.Null);
            Assert.That(body["presence_penalty"], Is.Null);
            Assert.That(body["frequency_penalty"], Is.Null);
            Assert.That(body["stream_options"], Is.Null);
        }

        [Test]
        public void BuildJson_ReasoningNone_KeepsTemperatureAndTopPWithoutSummary()
        {
            var body = BuildForUser("hi", new ModelContext("m", temperature: 0.5, topP: 0.9, reasoning: "none"));

            Assert.That(body["reasoning"]["effort"].Value<string>(), Is.EqualTo("none"));
            Assert.That(body["reasoning"]["summary"], Is.Null);
            Assert.That(body["temperature"].Value<double>(), Is.EqualTo(0.5));
            Assert.That(body["top_p"].Value<double>(), Is.EqualTo(0.9));
        }

        [Test]
        public void BuildJson_ReasoningUnset_DropsTemperatureAndTopP()
        {
            var body = BuildForUser("hi", new ModelContext("m", temperature: 0.5, topP: 0.9));

            Assert.That(body["reasoning"], Is.Null);
            Assert.That(body["temperature"], Is.Null);
            Assert.That(body["top_p"], Is.Null);
        }

        [Test]
        public void BuildJson_SavedDateText_GoesBackUnchanged()
        {
            const string date = "2026-12-18T10:00:00.1230Z";
            var assistant = new ChatMessage("assistant", date)
            {
                ProviderState = new ProviderState(Source, "[{\"type\":\"message\",\"content\":[{\"type\":\"output_text\",\"text\":\"" + date + "\"}]}]")
            };

            var json = new ResponsesRequestBuilder().BuildJson(new MessageContext(new[] { assistant }), new ModelContext("m"), true, null, Source);

            Assert.That(json, Does.Contain("\"text\":\"" + date + "\""));
        }
    }
}
