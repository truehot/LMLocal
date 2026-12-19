using System;
using System.Collections.Generic;
using System.Linq;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.LlmApi.Protocols;
using LMLocal.Infrastructure.LlmApi.Protocols.AnthropicMessages;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure
{
    /// <summary>The body an Anthropic Messages API request goes out with: system, message blocks, tool results, call ids, thinking, cache marks and the prefix fingerprint.</summary>
    [TestFixture]
    public class MessagesRequestBuilderTests
    {
        private const string Source = "messages|https://api.anthropic.com|7|claude-sonnet-5-5";

        private static ChatRequestBody BuildBody(MessageContext context, ModelContext model, IReadOnlyList<ToolDefinition> tools = null, string stateSource = Source, bool stream = true)
        {
            return new MessagesRequestBuilder().BuildRequestBody(context, model, stream, tools, stateSource);
        }

        private static JObject Build(MessageContext context, ModelContext model, IReadOnlyList<ToolDefinition> tools = null, string stateSource = Source, bool stream = true)
        {
            return JObject.Parse(BuildBody(context, model, tools, stateSource, stream).Json);
        }

        private static JObject BuildForUser(string prompt, ModelContext model = null, bool stream = true)
        {
            return Build(new MessageContext(new[] { new ChatMessage("user", prompt) }), model ?? new ModelContext("claude-sonnet-5-5"), stream: stream);
        }

        private static JArray MessagesOf(JObject body)
        {
            return (JArray)body["messages"];
        }

        private static JObject MessageWithRole(JObject body, string role, int index = 0)
        {
            return (JObject)MessagesOf(body).Where(m => m["role"]?.Value<string>() == role).ElementAt(index);
        }

        private static List<string> BlockTypes(JObject message)
        {
            return ((JArray)message["content"]).Select(block => block["type"]?.Value<string>()).ToList();
        }

        [Test]
        public void BuildRequestBody_NullContexts_Throw()
        {
            var builder = new MessagesRequestBuilder();

            Assert.That(() => builder.BuildRequestBody(null, new ModelContext("m"), true, null, Source), Throws.ArgumentNullException);
            Assert.That(() => builder.BuildRequestBody(new MessageContext(new ChatMessage[0]), null, true, null, Source), Throws.ArgumentNullException);
        }

        [Test]
        public void BuildJson_SystemMessage_GoesToSystemFieldAndNotToMessages()
        {
            var context = new MessageContext(new[] { new ChatMessage("system", "You are helpful."), new ChatMessage("user", "hi") });

            var plain = Build(context, new ModelContext("claude-sonnet-5-5"), stream: false);
            Assert.That(plain["system"].Value<string>(), Is.EqualTo("You are helpful."));
            Assert.That(MessagesOf(plain).Count, Is.EqualTo(1));

            var streamed = Build(context, new ModelContext("claude-sonnet-5-5"), stream: true);
            Assert.That(streamed["system"][0]["type"].Value<string>(), Is.EqualTo("text"));
            Assert.That(streamed["system"][0]["text"].Value<string>(), Is.EqualTo("You are helpful."));
            Assert.That(streamed["system"][0]["cache_control"]["type"].Value<string>(), Is.EqualTo("ephemeral"));
            Assert.That(MessagesOf(streamed).Count, Is.EqualTo(1));
        }

        [Test]
        public void BuildJson_SendsModelStreamAndDefaultMaxTokens_AndNoSamplingFields()
        {
            var model = new ModelContext(
                "claude-sonnet-5-5",
                temperature: 0.5,
                topP: 0.9,
                topK: 40,
                minP: 0.05,
                repeatPenalty: 1.1,
                presencePenalty: 0.1,
                frequencyPenalty: 0.2);

            var body = BuildForUser("hi", model);

            Assert.That(body["model"].Value<string>(), Is.EqualTo("claude-sonnet-5-5"));
            Assert.That(body["stream"].Value<bool>(), Is.True);
            Assert.That(body["max_tokens"].Value<int>(), Is.EqualTo(64000));
            Assert.That(body["temperature"], Is.Null);
            Assert.That(body["top_p"], Is.Null);
            Assert.That(body["top_k"], Is.Null);
            Assert.That(body["min_p"], Is.Null);
            Assert.That(body["repeat_penalty"], Is.Null);
            Assert.That(body["presence_penalty"], Is.Null);
            Assert.That(body["frequency_penalty"], Is.Null);
        }

        [Test]
        public void BuildJson_MaxOutputTokensFromRequest_WinsOverDefault()
        {
            var body = BuildForUser("hi", new ModelContext("claude-sonnet-5-5", maxOutputTokens: 1234));

            Assert.That(body["max_tokens"].Value<int>(), Is.EqualTo(1234));
        }

        [Test]
        public void BuildJson_UserText_IsATextBlock()
        {
            var message = MessageWithRole(BuildForUser("hi"), "user");

            Assert.That(BlockTypes(message), Is.EqualTo(new[] { "text" }));
            Assert.That(message["content"][0]["text"].Value<string>(), Is.EqualTo("hi"));
        }

        [Test]
        public void BuildJson_UserImageDataUrl_IsSplitIntoMediaTypeAndBase64Data()
        {
            var parts = new List<ContentPart>
            {
                new ContentPart { Type = "text", Text = "look at this" },
                new ContentPart { Type = "image_url", ImageUrl = new ImageUrlInfo { Url = "data:image/png;base64,AAA", Detail = "auto" } }
            };

            var body = Build(new MessageContext(new[] { new ChatMessage("user", parts) }), new ModelContext("claude-sonnet-5-5"));
            var message = MessageWithRole(body, "user");

            Assert.That(BlockTypes(message), Is.EqualTo(new[] { "text", "image" }));
            Assert.That(message["content"][0]["text"].Value<string>(), Is.EqualTo("look at this"));
            Assert.That(message["content"][1]["source"]["type"].Value<string>(), Is.EqualTo("base64"));
            Assert.That(message["content"][1]["source"]["media_type"].Value<string>(), Is.EqualTo("image/png"));
            Assert.That(message["content"][1]["source"]["data"].Value<string>(), Is.EqualTo("AAA"));
        }

        [Test]
        public void BuildJson_AssistantCallsAndToolResults_KeepOrderInOneUserMessage()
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
                new ChatMessage("tool", "found", "call_b"),
                new ChatMessage("user", "follow up")
            });

            var body = Build(context, new ModelContext("claude-sonnet-5-5"));
            var messages = MessagesOf(body);

            Assert.That(messages.Count, Is.EqualTo(3));

            var builtAssistant = MessageWithRole(body, "assistant");
            Assert.That(BlockTypes(builtAssistant), Is.EqualTo(new[] { "text", "tool_use", "tool_use" }));
            Assert.That(builtAssistant["content"][0]["text"].Value<string>(), Is.EqualTo("checking"));
            Assert.That(builtAssistant["content"][1]["id"].Value<string>(), Is.EqualTo("call_a"));
            Assert.That(builtAssistant["content"][1]["name"].Value<string>(), Is.EqualTo("read_file_lines"));
            Assert.That(builtAssistant["content"][1]["input"]["path"].Value<string>(), Is.EqualTo("a.cs"));
            Assert.That(builtAssistant["content"][2]["id"].Value<string>(), Is.EqualTo("call_b"));
            Assert.That(builtAssistant["content"][2]["input"]["pattern"].Value<string>(), Is.EqualTo("*.cs"));

            var results = (JObject)messages[2];
            Assert.That(results["role"].Value<string>(), Is.EqualTo("user"));
            Assert.That(BlockTypes(results), Is.EqualTo(new[] { "tool_result", "tool_result", "text" }), "the user text follows the results of one round in the same message");
            Assert.That(results["content"][0]["tool_use_id"].Value<string>(), Is.EqualTo("call_a"));
            Assert.That(results["content"][0]["content"].Value<string>(), Is.EqualTo("file text"));
            Assert.That(results["content"][1]["tool_use_id"].Value<string>(), Is.EqualTo("call_b"));
            Assert.That(results["content"][1]["content"].Value<string>(), Is.EqualTo("found"));
            Assert.That(results["content"][2]["text"].Value<string>(), Is.EqualTo("follow up"));
        }

        [Test]
        public void BuildJson_InvalidToolIds_AreReplacedConsistentlyAndDoNotCollide()
        {
            var assistant = new ChatMessage("assistant", null)
            {
                ToolCalls = new List<ChatToolCall>
                {
                    new ChatToolCall { Id = "call_a-1", Name = "valid", Arguments = "{}" },
                    new ChatToolCall { Id = "bad:id1", Name = "first", Arguments = "{}" },
                    new ChatToolCall { Id = "bad:id2", Name = "second", Arguments = "{}" }
                }
            };

            var context = new MessageContext(new[]
            {
                assistant,
                new ChatMessage("tool", "ok", "call_a-1"),
                new ChatMessage("tool", "one", "bad:id1"),
                new ChatMessage("tool", "two", "bad:id2")
            });

            var body = Build(context, new ModelContext("claude-sonnet-5-5"));
            var builtAssistant = MessageWithRole(body, "assistant");
            var results = MessageWithRole(body, "user");

            string validId = builtAssistant["content"][0]["id"].Value<string>();
            string firstId = builtAssistant["content"][1]["id"].Value<string>();
            string secondId = builtAssistant["content"][2]["id"].Value<string>();

            Assert.That(validId, Is.EqualTo("call_a-1"), "a valid id is left as it is");
            Assert.That(firstId, Does.StartWith("toolu_"));
            Assert.That(secondId, Does.StartWith("toolu_"));
            Assert.That(firstId, Is.Not.EqualTo(secondId), "two different invalid ids do not collide");

            Assert.That(results["content"][0]["tool_use_id"].Value<string>(), Is.EqualTo(validId));
            Assert.That(results["content"][1]["tool_use_id"].Value<string>(), Is.EqualTo(firstId));
            Assert.That(results["content"][2]["tool_use_id"].Value<string>(), Is.EqualTo(secondId));
        }

        [Test]
        public void BuildJson_ArgumentsThatAreNotAJsonObject_AreSentAsEmptyObject()
        {
            var assistant = new ChatMessage("assistant", null)
            {
                ToolCalls = new List<ChatToolCall>
                {
                    new ChatToolCall { Id = "call_a", Name = "broken", Arguments = "{broken" },
                    new ChatToolCall { Id = "call_b", Name = "array", Arguments = "[]" },
                    new ChatToolCall { Id = "call_c", Name = "empty", Arguments = null }
                }
            };

            var body = Build(new MessageContext(new[] { assistant }), new ModelContext("claude-sonnet-5-5"));
            var blocks = (JArray)MessageWithRole(body, "assistant")["content"];

            foreach (var block in blocks)
            {
                Assert.That(block["input"].Type, Is.EqualTo(JTokenType.Object), block["name"].Value<string>());
                Assert.That(((JObject)block["input"]).Count, Is.EqualTo(0), block["name"].Value<string>());
            }
        }

        [Test]
        public void BuildJson_HistoryEndingWithAnAnswer_AsksToContinueWithoutChangingTheHistory()
        {
            var history = new[] { new ChatMessage("user", "question"), new ChatMessage("assistant", "first part") };

            var messages = MessagesOf(Build(new MessageContext(history), new ModelContext("claude-sonnet-5-5")));

            Assert.That(messages.Select(m => m["role"].Value<string>()), Is.EqualTo(new[] { "user", "assistant", "user" }));
            Assert.That(messages[1]["content"][0]["text"].Value<string>(), Is.EqualTo("first part"));
            Assert.That(messages[2]["content"][0]["text"].Value<string>(), Is.EqualTo(MessagesRequestBuilder.ContinuePrompt));
            Assert.That(history, Has.Length.EqualTo(2));
        }

        [Test]
        public void BuildJson_HistoryEndingWithAUserOrAToolResult_GetsNoContinueRequest()
        {
            var call = new ChatMessage("assistant", null)
            {
                ToolCalls = new List<ChatToolCall> { new ChatToolCall { Id = "c1", Name = "read", Arguments = "{}" } }
            };

            var afterUser = BuildForUser("hi");
            var afterTool = Build(
                new MessageContext(new[] { new ChatMessage("user", "hi"), call, new ChatMessage("tool", "result", "c1") }),
                new ModelContext("claude-sonnet-5-5"));
            var openCall = Build(new MessageContext(new[] { new ChatMessage("user", "hi"), call }), new ModelContext("claude-sonnet-5-5"));

            foreach (var body in new[] { afterUser, afterTool, openCall })
                Assert.That(body["messages"].ToString(), Does.Not.Contain(MessagesRequestBuilder.ContinuePrompt));
        }

        [Test]
        public void BuildJson_EmptyTextBlocks_AreSkippedAndEmptyMessagesOmitted()
        {
            var context = new MessageContext(new[]
            {
                new ChatMessage("system", "You are helpful."),
                new ChatMessage("user", ""),
                new ChatMessage("user", "   "),
                new ChatMessage("assistant", ""),
                new ChatMessage("assistant", "  "),
                new ChatMessage("user", new List<ContentPart> { new ContentPart { Type = "text", Text = " " } }),
                new ChatMessage("user", "hi")
            });

            var body = Build(context, new ModelContext("claude-sonnet-5-5"));
            var messages = MessagesOf(body);

            Assert.That(messages.Count, Is.EqualTo(1));
            Assert.That(messages[0]["content"][0]["text"].Value<string>(), Is.EqualTo("hi"));
        }

        [Test]
        public void BuildJson_AssistantWithSavedBlocksOfTheSameSource_SendsThemAsTheyAre()
        {
            const string saved = "[{\"type\":\"thinking\",\"thinking\":\"\",\"signature\":\"sig\"},{\"type\":\"text\",\"text\":\"answer\"},{\"type\":\"tool_use\",\"id\":\"toolu_a\",\"name\":\"find_files\",\"input\":{\"pattern\":\"*.cs\"}}]";

            var system = new ChatMessage("system", "You are helpful.");
            var first = BuildBody(new MessageContext(new[] { system, new ChatMessage("user", "hi") }), new ModelContext("claude-sonnet-5-5"));
            string fullSource = first.StateSource;

            var assistant = new ChatMessage("assistant", "answer")
            {
                ToolCalls = new List<ChatToolCall> { new ChatToolCall { Id = "toolu_a", Name = "find_files", Arguments = "{\"pattern\":\"*.cs\"}" } },
                ProviderState = new ProviderState(fullSource, saved)
            };

            var body = Build(new MessageContext(new[] { system, new ChatMessage("user", "hi"), assistant }), new ModelContext("claude-sonnet-5-5"));
            var built = MessageWithRole(body, "assistant");

            Assert.That(BlockTypes(built), Is.EqualTo(new[] { "thinking", "text", "tool_use" }));
            Assert.That(built["content"][0]["signature"].Value<string>(), Is.EqualTo("sig"));
            Assert.That(built["content"][1]["text"].Value<string>(), Is.EqualTo("answer"));
            Assert.That(built["content"][2]["input"]["pattern"].Value<string>(), Is.EqualTo("*.cs"));
        }

        [TestCase("messages|https://api.anthropic.com|7|other-model")]
        [TestCase("messages|https://api.anthropic.com|8|claude-sonnet-5-5")]
        [TestCase("other-source")]
        public void BuildJson_AssistantWithStateOfAnotherSource_IsBuiltFromHistoryWithoutThinking(string otherSource)
        {
            const string saved = "[{\"type\":\"thinking\",\"thinking\":\"\",\"signature\":\"sig\"},{\"type\":\"text\",\"text\":\"answer\"}]";

            var assistant = new ChatMessage("assistant", "answer")
            {
                ToolCalls = new List<ChatToolCall> { new ChatToolCall { Id = "call_a", Name = "find_files", Arguments = "{}" } },
                ProviderState = new ProviderState(otherSource, saved)
            };

            var body = Build(new MessageContext(new[] { new ChatMessage("user", "hi"), assistant }), new ModelContext("claude-sonnet-5-5"));
            var built = MessageWithRole(body, "assistant");

            Assert.That(BlockTypes(built), Is.EqualTo(new[] { "text", "tool_use" }));
            Assert.That(built["content"][0]["text"].Value<string>(), Is.EqualTo("answer"));
            Assert.That(built["content"][1]["id"].Value<string>(), Is.EqualTo("call_a"));
        }

        [Test]
        public void BuildRequestBody_StateSource_CarriesTheFingerprintOfSystemAndTools()
        {
            var system = new ChatMessage("system", "You are helpful.");
            var user = new ChatMessage("user", "hi");
            var tools = new List<ToolDefinition> { new ToolDefinition { Name = "find_files" } };

            var first = BuildBody(new MessageContext(new[] { system, user }), new ModelContext("claude-sonnet-5-5"), tools);
            var same = BuildBody(new MessageContext(new[] { system, user }), new ModelContext("claude-sonnet-5-5"), tools);
            var otherSystem = BuildBody(new MessageContext(new[] { new ChatMessage("system", "Other."), user }), new ModelContext("claude-sonnet-5-5"), tools);
            var otherTools = BuildBody(new MessageContext(new[] { system, user }), new ModelContext("claude-sonnet-5-5"), new List<ToolDefinition> { new ToolDefinition { Name = "read_file_lines" } });

            Assert.That(first.StateSource, Does.StartWith(Source + "|"));
            Assert.That(first.StateSource, Is.EqualTo(same.StateSource));
            Assert.That(otherSystem.StateSource, Is.Not.EqualTo(first.StateSource));
            Assert.That(otherTools.StateSource, Is.Not.EqualTo(first.StateSource));
        }

        [Test]
        public void BuildJson_StreamRequest_HasBothCacheMarks()
        {
            var context = new MessageContext(new[] { new ChatMessage("system", "You are helpful."), new ChatMessage("user", "hi") });
            var body = Build(context, new ModelContext("claude-sonnet-5-5"));

            Assert.That(body["cache_control"]["type"].Value<string>(), Is.EqualTo("ephemeral"));
            Assert.That(body["system"][0]["cache_control"]["type"].Value<string>(), Is.EqualTo("ephemeral"));
        }

        [Test]
        public void BuildJson_PlainRequest_HasNoCacheMarks()
        {
            var body = Build(new MessageContext(new[] { new ChatMessage("system", "You are helpful."), new ChatMessage("user", "hi") }), new ModelContext("claude-sonnet-5-5"), stream: false);

            Assert.That(body["cache_control"], Is.Null);
            Assert.That(body["system"].Value<string>(), Is.EqualTo("You are helpful."));
            Assert.That(body.ToString(), Does.Not.Contain("cache_control"));
        }

        [Test]
        public void BuildJson_Tools_AreNamedWithSchemaAndEagerStreamingOnlyInStream()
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
            var tools = new List<ToolDefinition> { tool };

            var streamed = Build(new MessageContext(new ChatMessage[0]), new ModelContext("claude-sonnet-5-5"), tools, stream: true);
            var definition = (JObject)streamed["tools"][0];

            Assert.That(definition["name"].Value<string>(), Is.EqualTo("read_file_lines"));
            Assert.That(definition["description"].Value<string>(), Is.EqualTo("Reads lines."));
            Assert.That(definition["input_schema"]["type"].Value<string>(), Is.EqualTo("object"));
            Assert.That(definition["input_schema"]["properties"]["path"]["type"].Value<string>(), Is.EqualTo("string"));
            Assert.That(definition["input_schema"]["required"][0].Value<string>(), Is.EqualTo("path"));
            Assert.That(definition["eager_input_streaming"].Value<bool>(), Is.True);
            Assert.That(streamed["tool_choice"], Is.Null, "tool_choice stays at its auto default");

            var plain = Build(new MessageContext(new ChatMessage[0]), new ModelContext("claude-sonnet-5-5"), tools, stream: false);
            Assert.That(plain["tools"][0]["eager_input_streaming"], Is.Null);
            Assert.That(plain["tool_choice"], Is.Null);
        }

        [Test]
        public void BuildJson_NoTools_SendsNoToolsField()
        {
            var body = Build(new MessageContext(new ChatMessage[0]), new ModelContext("claude-sonnet-5-5"), new List<ToolDefinition>());

            Assert.That(body["tools"], Is.Null);
        }

        [Test]
        public void BuildJson_ReasoningUnsetInStream_SendsAdaptiveSummarizedThinkingWithoutEffort()
        {
            var body = BuildForUser("hi", new ModelContext("claude-sonnet-5-5"));

            Assert.That(body["thinking"]["type"].Value<string>(), Is.EqualTo("adaptive"));
            Assert.That(body["thinking"]["display"].Value<string>(), Is.EqualTo("summarized"));
            Assert.That(body["output_config"], Is.Null);
        }

        [TestCase("low")]
        [TestCase("medium")]
        [TestCase("high")]
        [TestCase("max")]
        public void BuildJson_ReasoningSet_SendsAdaptiveSummarizedThinkingAndEffort(string effort)
        {
            var body = BuildForUser("hi", new ModelContext("claude-sonnet-5-5", reasoning: effort));

            Assert.That(body["thinking"]["type"].Value<string>(), Is.EqualTo("adaptive"));
            Assert.That(body["thinking"]["display"].Value<string>(), Is.EqualTo("summarized"));
            Assert.That(body["output_config"]["effort"].Value<string>(), Is.EqualTo(effort));
        }

        [Test]
        public void BuildJson_ReasoningNone_SendsLowEffortWithoutThinking()
        {
            var body = BuildForUser("hi", new ModelContext("claude-sonnet-5-5", reasoning: "none"));

            Assert.That(body["thinking"], Is.Null);
            Assert.That(body["output_config"]["effort"].Value<string>(), Is.EqualTo("low"));
        }

        [Test]
        public void BuildJson_ReasoningUnsetInPlainRequest_SendsLowEffortWithoutThinking()
        {
            var body = BuildForUser("hi", new ModelContext("claude-sonnet-5-5"), stream: false);

            Assert.That(body["thinking"], Is.Null);
            Assert.That(body["output_config"]["effort"].Value<string>(), Is.EqualTo("low"));
        }

        [TestCase("claude-haiku-4-5")]
        [TestCase("claude-haiku-4-5-20251001")]
        [TestCase("claude-opus-4-5")]
        public void BuildJson_OlderModels_SendNeitherThinkingNorEffort(string modelId)
        {
            var streamed = BuildForUser("hi", new ModelContext(modelId, reasoning: "medium"));
            Assert.That(streamed["thinking"], Is.Null, modelId);
            Assert.That(streamed["output_config"], Is.Null, modelId);

            var unset = BuildForUser("hi", new ModelContext(modelId));
            Assert.That(unset["thinking"], Is.Null, modelId);
            Assert.That(unset["output_config"], Is.Null, modelId);

            var plain = BuildForUser("hi", new ModelContext(modelId), stream: false);
            Assert.That(plain["output_config"], Is.Null, modelId);
        }
    }
}
