using System;
using System.Collections.Generic;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.Persistence;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure
{
    [TestFixture]
    public class ChatLogSerializerTests
    {
        private static readonly DateTime UtcNow = new DateTime(2025, 2, 1, 14, 30, 0, DateTimeKind.Utc);

        [Test]
        public void BuildFileName_FormatsHourlyFileName()
        {
            var result = ChatLogSerializer.BuildFileName(UtcNow, "chat_");

            Assert.That(result, Is.EqualTo("20250201_14_chat_.jsonl"));
        }

        [Test]
        public void BuildMessageLine_ContainsAllRequiredFields()
        {
            var message = new ChatMessage("user", "hello");

            var line = ChatLogSerializer.BuildMessageLine(message, "session-1", UtcNow);
            var obj = JObject.Parse(line.Trim());

            Assert.That(obj.Value<string>("type"), Is.EqualTo("message"));
            Assert.That(obj.Value<string>("session_id"), Is.EqualTo("session-1"));
            Assert.That(obj.Value<string>("role"), Is.EqualTo("user"));
            Assert.That(obj.Value<string>("content"), Is.EqualTo("hello"));
            Assert.That(line, Does.Contain("\"timestamp\":\"2025-02-01T14:30:00.0000000Z\""));
            Assert.That(line, Does.Contain("\"created_at\":\"2025-02-01T14:30:00.0000000Z\""),
                "a message created now is written with the creation time it already carries");
        }

        [Test]
        public void BuildMessageLine_WithToolCalls_SerializesToolCallsArray()
        {
            var toolCalls = new List<ChatToolCall>
            {
                new ChatToolCall
                {
                    Id = "call_1",
                    Name = "search",
                    Arguments = "{\"q\":\"x\"}"
                }
            };
            var message = new ChatMessage("assistant", "using tools") { ToolCalls = toolCalls };

            var line = ChatLogSerializer.BuildMessageLine(message, "session-1", UtcNow);
            var obj = JObject.Parse(line.Trim());

            Assert.That(obj["tool_calls"].Type, Is.EqualTo(JTokenType.Array));
            Assert.That(obj["tool_calls"][0].Value<string>("id"), Is.EqualTo("call_1"));
            Assert.That(obj["tool_calls"][0].Value<string>("type"), Is.EqualTo("function"));
            Assert.That(obj["tool_calls"][0]["function"].Value<string>("name"), Is.EqualTo("search"));
            Assert.That(obj["tool_calls"][0]["function"].Value<string>("arguments"), Is.EqualTo("{\"q\":\"x\"}"));
        }

        [Test]
        public void BuildSessionStartMarker_ContainsTypeSessionIdTimestampAndSolution()
        {
            var line = ChatLogSerializer.BuildSessionStartMarker("session-9", UtcNow, @"D:\Work\lmlocal\LMLocal.sln", "17.0_9fc9171c", "main");
            var obj = JObject.Parse(line.Trim());

            Assert.That(obj.Value<string>("type"), Is.EqualTo("session_start"));
            Assert.That(obj.Value<string>("session_id"), Is.EqualTo("session-9"));
            Assert.That(obj.Value<string>("solution"), Is.EqualTo(@"D:\Work\lmlocal\LMLocal.sln"));
            Assert.That(obj.Value<string>("vs"), Is.EqualTo("17.0_9fc9171c"));
            Assert.That(obj.Value<string>("tab_id"), Is.EqualTo("main"));
            Assert.That(line, Does.Contain("\"timestamp\":\"2025-02-01T14:30:00.0000000Z\""));
        }

        [Test]
        public void ParseChatMessage_ValidLine_ReturnsMessage()
        {
            var obj = JObject.Parse(
                "{\"type\":\"message\",\"session_id\":\"s1\",\"role\":\"user\",\"content\":\"hi\",\"timestamp\":\"2025-02-01T14:00:00Z\"}");

            var result = ChatLogSerializer.ParseChatMessage(obj);

            Assert.That(result, Is.Not.Null);
            Assert.That(result.Role, Is.EqualTo("user"));
            Assert.That(result.Content, Is.EqualTo("hi"));
        }

        [Test]
        public void ParseChatMessage_MissingRole_DefaultsToUnknown()
        {
            var obj = JObject.Parse("{\"content\":\"hi\"}");

            var result = ChatLogSerializer.ParseChatMessage(obj);

            Assert.That(result, Is.Not.Null);
            Assert.That(result.Role, Is.EqualTo("unknown"));
        }

        [Test]
        public void ParseChatMessage_MalformedToolCalls_ReturnsNull()
        {
            var obj = JObject.Parse("{\"role\":\"assistant\",\"tool_calls\":\"not-an-array\"}");

            var result = ChatLogSerializer.ParseChatMessage(obj);

            Assert.That(result, Is.Null);
        }

        [Test]
        public void ParseChatMessage_WithToolCalls_ReturnsListOfToolCall()
        {
            var obj = JObject.Parse(
                "{\"role\":\"assistant\",\"tool_calls\":[{\"id\":\"call_1\",\"type\":\"function\",\"function\":{\"name\":\"search\",\"arguments\":\"{}\"}}]}");

            var result = ChatLogSerializer.ParseChatMessage(obj);

            Assert.That(result, Is.Not.Null);
            Assert.That(result.ToolCalls, Is.InstanceOf<List<ChatToolCall>>());

            var toolCalls = result.ToolCalls;
            Assert.That(toolCalls.Count, Is.EqualTo(1));
            Assert.That(toolCalls[0].Id, Is.EqualTo("call_1"));
            Assert.That(toolCalls[0].Name, Is.EqualTo("search"));
            Assert.That(toolCalls[0].Arguments, Is.EqualTo("{}"));
        }

        [Test]
        public void BuildMessageLine_WithImageParts_WritesPlaceholderNotBase64()
        {
            var parts = new List<ContentPart>
            {
                new ContentPart { Type = "text", Text = "describe" },
                new ContentPart { Type = "image_url", ImageUrl = new ImageUrlInfo { Url = "data:image/png;base64,AAAA", Detail = "auto" } },
                new ContentPart { Type = "image_url", ImageUrl = new ImageUrlInfo { Url = "data:image/png;base64,BBBB", Detail = "auto" } }
            };
            var message = new ChatMessage("user", parts);

            var line = ChatLogSerializer.BuildMessageLine(message, "session-1", UtcNow);
            var obj = JObject.Parse(line.Trim());

            Assert.That(obj.Value<string>("content"), Is.EqualTo("[2 images attached - not available in this session]"));
            Assert.That(line, Does.Not.Contain("data:image"));
        }

        [Test]
        public void BuildMessageLine_WithTextOnlyParts_KeepsContentArray()
        {
            var parts = new List<ContentPart>
            {
                new ContentPart { Type = "text", Text = "describe" }
            };
            var message = new ChatMessage("user", parts);

            var line = ChatLogSerializer.BuildMessageLine(message, "session-1", UtcNow);
            var obj = JObject.Parse(line.Trim());

            Assert.That(obj["content"].Type, Is.EqualTo(JTokenType.Array));
            Assert.That(obj["content"][0].Value<string>("type"), Is.EqualTo("text"));
            Assert.That(obj["content"][0].Value<string>("text"), Is.EqualTo("describe"));
        }

        [Test]
        public void BuildMessageLine_WithSingleImage_WritesSingularPlaceholder()
        {
            var parts = new List<ContentPart>
            {
                new ContentPart { Type = "image_url", ImageUrl = new ImageUrlInfo { Url = "data:image/png;base64,AAAA", Detail = "auto" } }
            };
            var message = new ChatMessage("user", parts);

            var line = ChatLogSerializer.BuildMessageLine(message, "session-1", UtcNow);
            var obj = JObject.Parse(line.Trim());

            Assert.That(obj.Value<string>("content"), Is.EqualTo("[1 image attached - not available in this session]"));
            Assert.That(line, Does.Not.Contain("data:image"));
        }

        // ================ Gemini extra_content round-trip (passthrough) ================

        [Test]
        public void BuildMessageLine_WithExtraContent_WritesRawObjectNotEscapedString()
        {
            var toolCalls = new List<ChatToolCall>
            {
                new ChatToolCall
                {
                    Id = "call_1",
                    Name = "check_flight",
                    Arguments = "{\"flight\":\"AA100\"}",
                    ExtraContentJson = "{\"google\":{\"thought_signature\":\"sigA\"}}"
                }
            };
            var message = new ChatMessage("assistant", null) { ToolCalls = toolCalls };

            var line = ChatLogSerializer.BuildMessageLine(message, "session-1", UtcNow);
            var obj = JObject.Parse(line.Trim());

            var extra = obj["tool_calls"][0]["extra_content"];
            Assert.That(extra, Is.Not.Null);
            Assert.That(extra.Type, Is.EqualTo(JTokenType.Object));
            Assert.That(extra["google"].Value<string>("thought_signature"), Is.EqualTo("sigA"));
        }

        [Test]
        public void BuildMessageLine_NoExtraContent_OmitsField()
        {
            var toolCalls = new List<ChatToolCall>
            {
                new ChatToolCall
                {
                    Id = "call_1",
                    Name = "check_flight",
                    Arguments = "{}"
                }
            };
            var message = new ChatMessage("assistant", null) { ToolCalls = toolCalls };

            var line = ChatLogSerializer.BuildMessageLine(message, "session-1", UtcNow);
            var obj = JObject.Parse(line.Trim());

            Assert.That(obj["tool_calls"][0]["extra_content"], Is.Null);
        }

        [Test]
        public void BuildMessageLine_UnparsableExtraContent_OmitsField()
        {
            var toolCalls = new List<ChatToolCall>
            {
                new ChatToolCall
                {
                    Id = "call_1",
                    Name = "check_flight",
                    Arguments = "{}",
                    ExtraContentJson = "{not valid json"
                }
            };
            var message = new ChatMessage("assistant", null) { ToolCalls = toolCalls };

            var line = ChatLogSerializer.BuildMessageLine(message, "session-1", UtcNow);
            var obj = JObject.Parse(line.Trim());

            Assert.That(obj["tool_calls"][0]["extra_content"], Is.Null);
        }

        [Test]
        public void BuildMessageLine_EmptyToolCalls_WritesEmptyArray()
        {
            var message = new ChatMessage("assistant", null) { ToolCalls = new List<ChatToolCall>() };

            var line = ChatLogSerializer.BuildMessageLine(message, "session-1", UtcNow);
            var obj = JObject.Parse(line.Trim());

            Assert.That(obj["tool_calls"].Type, Is.EqualTo(JTokenType.Array));
            Assert.That(((JArray)obj["tool_calls"]).Count, Is.EqualTo(0));
        }

        [Test]
        public void BuildMessageLine_NoToolCalls_WritesNull()
        {
            var message = new ChatMessage("assistant", "answer");

            var line = ChatLogSerializer.BuildMessageLine(message, "session-1", UtcNow);
            var obj = JObject.Parse(line.Trim());

            Assert.That(obj["tool_calls"].Type, Is.EqualTo(JTokenType.Null));
        }

        [Test]
        public void ParseChatMessage_WithExtraContent_RestoresJToken()
        {
            var obj = JObject.Parse(
                "{\"role\":\"assistant\",\"tool_calls\":[{\"id\":\"call_1\",\"type\":\"function\",\"function\":{\"name\":\"check_flight\",\"arguments\":\"{}\"},\"extra_content\":{\"google\":{\"thought_signature\":\"sigA\"}}}]}");

            var result = ChatLogSerializer.ParseChatMessage(obj);

            Assert.That(result, Is.Not.Null);
            var toolCalls = result.ToolCalls;
            Assert.That(toolCalls[0].ExtraContentJson, Is.Not.Null);
            Assert.That(JToken.Parse(toolCalls[0].ExtraContentJson)["google"].Value<string>("thought_signature"), Is.EqualTo("sigA"));
        }

        [Test]
        public void ParseChatMessage_OldLogWithoutExtraContent_ExtraContentNull()
        {
            var obj = JObject.Parse(
                "{\"role\":\"assistant\",\"tool_calls\":[{\"id\":\"call_1\",\"type\":\"function\",\"function\":{\"name\":\"check_flight\",\"arguments\":\"{}\"}}]}");

            var result = ChatLogSerializer.ParseChatMessage(obj);

            Assert.That(result, Is.Not.Null);
            var toolCalls = result.ToolCalls;
            Assert.That(toolCalls[0].ExtraContentJson, Is.Null);
        }

        [Test]
        public void SerializeThenParse_RoundTripsExtraContent()
        {
            var toolCalls = new List<ChatToolCall>
            {
                new ChatToolCall
                {
                    Id = "call_1",
                    Name = "check_flight",
                    Arguments = "{\"flight\":\"AA100\"}",
                    ExtraContentJson = "{\"google\":{\"thought_signature\":\"sigA\"}}"
                }
            };
            var message = new ChatMessage("assistant", null) { ToolCalls = toolCalls };

            var line = ChatLogSerializer.BuildMessageLine(message, "session-1", UtcNow);
            var restored = ChatLogSerializer.ParseChatMessage(JObject.Parse(line.Trim()));

            var restoredCalls = restored.ToolCalls;
            Assert.That(restoredCalls[0].ExtraContentJson, Is.Not.Null);
            Assert.That(JToken.DeepEquals(JToken.Parse(restoredCalls[0].ExtraContentJson), JToken.Parse("{\"google\":{\"thought_signature\":\"sigA\"}}")), Is.True);
        }

        [Test]
        public void ParseThenBuild_ToolCallWithoutFunction_WritesFunctionWithNullFields()
        {
            var restored = ChatLogSerializer.ParseChatMessage(ChatLogSerializer.ParseLine(
                "{\"role\":\"assistant\",\"tool_calls\":[{\"id\":\"call_1\",\"type\":\"function\"}]}"));

            Assert.That(restored, Is.Not.Null);
            Assert.That(restored.ToolCalls[0].Id, Is.EqualTo("call_1"));
            Assert.That(restored.ToolCalls[0].Name, Is.Null);
            Assert.That(restored.ToolCalls[0].Arguments, Is.Null);

            var obj = JObject.Parse(ChatLogSerializer.BuildMessageLine(restored, "session-1", UtcNow).Trim());

            Assert.That(JToken.DeepEquals(obj["tool_calls"],
                JToken.Parse("[{\"id\":\"call_1\",\"type\":\"function\",\"function\":{\"name\":null,\"arguments\":null}}]")), Is.True,
                obj["tool_calls"].ToString());
        }

        [Test]
        public void ParseThenBuild_NullToolCallEntry_StaysNull()
        {
            var restored = ChatLogSerializer.ParseChatMessage(ChatLogSerializer.ParseLine(
                "{\"role\":\"assistant\",\"tool_calls\":[null,{\"id\":\"call_1\",\"type\":\"function\",\"function\":{\"name\":\"search\",\"arguments\":\"{}\"}}]}"));

            Assert.That(restored.ToolCalls.Count, Is.EqualTo(2));
            Assert.That(restored.ToolCalls[0], Is.Null);

            var obj = JObject.Parse(ChatLogSerializer.BuildMessageLine(restored, "session-1", UtcNow).Trim());

            Assert.That(obj["tool_calls"][0].Type, Is.EqualTo(JTokenType.Null));
            Assert.That(obj["tool_calls"][1].Value<string>("id"), Is.EqualTo("call_1"));
        }

        [Test]
        public void ParseThenBuild_DateLikeExtraContent_StaysVerbatim()
        {
            const string extra = "{\"google\":{\"thought_signature\":\"2025-02-01T15:00:01+05:00\"}}";
            var restored = ChatLogSerializer.ParseChatMessage(ChatLogSerializer.ParseLine(
                "{\"role\":\"assistant\",\"tool_calls\":[{\"id\":\"call_1\",\"type\":\"function\",\"function\":{\"name\":\"search\",\"arguments\":\"{}\"},\"extra_content\":" + extra + "}]}"));

            Assert.That(restored.ToolCalls[0].ExtraContentJson, Is.EqualTo(extra));

            var line = ChatLogSerializer.BuildMessageLine(restored, "session-1", UtcNow);

            Assert.That(line, Does.Contain("\"extra_content\":" + extra));
        }

        [Test]
        public void BuildMessageLine_WritesModelId()
        {
            var message = new ChatMessage("assistant", "answer") { ModelId = "qwen-7b" };

            var line = ChatLogSerializer.BuildMessageLine(message, "session-1", UtcNow);
            var obj = JObject.Parse(line.Trim());

            Assert.That(obj.Value<string>("model_id"), Is.EqualTo("qwen-7b"));
        }

        [Test]
        public void SerializeThenParse_RoundTripsModelId()
        {
            var message = new ChatMessage("assistant", "answer") { ModelId = "qwen-7b" };

            var line = ChatLogSerializer.BuildMessageLine(message, "session-1", UtcNow);
            var restored = ChatLogSerializer.ParseChatMessage(JObject.Parse(line.Trim()));

            Assert.That(restored.ModelId, Is.EqualTo("qwen-7b"));
        }

        [Test]
        public void ParseChatMessage_WithoutModelId_LeavesItNull()
        {
            // Log line written before the field existed.
            var obj = JObject.Parse("{\"type\":\"message\",\"session_id\":\"s\",\"role\":\"assistant\",\"content\":\"answer\"}");

            var restored = ChatLogSerializer.ParseChatMessage(obj);

            Assert.That(restored, Is.Not.Null);
            Assert.That(restored.ModelId, Is.Null);
        }

        [Test]
        public void ParseChatMessage_OldLogWithoutCreatedAt_FallsBackToTimestamp()
        {
            // Line written before created_at existed: the only time it has is when it was written.
            var obj = ChatLogSerializer.ParseLine(
                "{\"type\":\"message\",\"session_id\":\"s1\",\"role\":\"user\",\"content\":\"hi\",\"timestamp\":\"2025-02-01T14:00:00Z\"}");

            var result = ChatLogSerializer.ParseChatMessage(obj);

            Assert.That(result.Timestamp, Is.EqualTo(new DateTime(2025, 2, 1, 14, 0, 0, DateTimeKind.Utc)));
        }

        [Test]
        public void ParseChatMessage_WithCreatedAt_PrefersItOverTimestamp()
        {
            // A rewritten line: the message was created a day before the line was written.
            var obj = ChatLogSerializer.ParseLine(
                "{\"type\":\"message\",\"session_id\":\"s1\",\"role\":\"assistant\",\"content\":\"hi\","
                + "\"timestamp\":\"2025-02-01T14:00:00Z\",\"created_at\":\"2025-01-31T09:15:00Z\"}");

            var result = ChatLogSerializer.ParseChatMessage(obj);

            Assert.That(result.Timestamp, Is.EqualTo(new DateTime(2025, 1, 31, 9, 15, 0, DateTimeKind.Utc)),
                "the UI must show when the message was created, not when the history was last rewritten");
        }

        [Test]
        public void ParseChatMessage_WithoutTimestamp_LeavesItNull()
        {
            // Log line written before the field existed.
            var obj = JObject.Parse("{\"type\":\"message\",\"session_id\":\"s\",\"role\":\"user\",\"content\":\"hi\"}");

            var result = ChatLogSerializer.ParseChatMessage(obj);

            Assert.That(result.Timestamp, Is.Null);
        }

        [Test]
        public void BuildMessageLine_SeparatesWrittenTimeFromCreationTime()
        {
            var message = new ChatMessage("user", "hi")
            {
                Timestamp = new DateTime(2025, 1, 2, 3, 4, 5, DateTimeKind.Utc)
            };

            var line = ChatLogSerializer.BuildMessageLine(message, "session-1", UtcNow);
            var obj = ChatLogSerializer.ParseLine(line.Trim());

            Assert.That(obj.Value<string>("timestamp"), Is.EqualTo("2025-02-01T14:30:00.0000000Z"),
                "timestamp keeps meaning 'when the line was written', which is what orders sessions and searches");
            Assert.That(obj.Value<string>("created_at"), Is.EqualTo("2025-01-02T03:04:05.0000000Z"),
                "created_at keeps the creation time of a message across a rewrite of the history");
        }

        [Test]
        public void SerializeThenParse_RoundTripsTimestamp()
        {
            var message = new ChatMessage("user", "hi")
            {
                Timestamp = new DateTime(2025, 1, 2, 3, 4, 5, DateTimeKind.Utc)
            };

            var line = ChatLogSerializer.BuildMessageLine(message, "session-1", UtcNow);
            var restored = ChatLogSerializer.ParseChatMessage(ChatLogSerializer.ParseLine(line.Trim()));

            Assert.That(restored.Timestamp, Is.EqualTo(message.Timestamp));
        }

        [Test]
        public void ParseLine_DateLikeContent_StaysString()
        {
            var obj = ChatLogSerializer.ParseLine(
                "{\"type\":\"message\",\"session_id\":\"s1\",\"role\":\"user\",\"content\":\"2025-02-01T13:00:00Z\"}");

            Assert.That(obj["content"].Type, Is.EqualTo(JTokenType.String));
            Assert.That(obj.Value<string>("content"), Is.EqualTo("2025-02-01T13:00:00Z"));
        }

        [TestCase("2025-02-01T13:00:01Z")]
        [TestCase("2025-02-01T15:00:01+02:00")]
        [TestCase("2025-02-01T13:00:01")]
        public void ParseTimestamp_IsReadAsUtc(string timestamp)
        {
            var obj = ChatLogSerializer.ParseLine("{\"timestamp\":\"" + timestamp + "\"}");

            Assert.That(ChatLogSerializer.ParseTimestamp(obj), Is.EqualTo(new DateTime(2025, 2, 1, 13, 0, 1, DateTimeKind.Utc)),
                "an explicit offset is honoured and a zoneless value is taken as UTC, never as the machine's local time");
        }

        [TestCase("{\"type\":\"message\"}")]
        [TestCase("{\"timestamp\":\"not a timestamp\"}")]
        public void ParseTimestamp_AbsentOrUnparsable_ReturnsMinValue(string line)
        {
            var obj = ChatLogSerializer.ParseLine(line);

            Assert.That(ChatLogSerializer.ParseTimestamp(obj), Is.EqualTo(DateTime.MinValue));
        }

        [Test]
        public void BuildMessageLine_DoesNotWriteProviderState()
        {
            var message = new ChatMessage("assistant", "answer")
            {
                ProviderState = new ProviderState("source-marker", "{\"items\":[\"item-marker\"]}")
            };

            var line = ChatLogSerializer.BuildMessageLine(message, "session-1", UtcNow);

            Assert.That(line, Does.Not.Contain("source-marker"));
            Assert.That(line, Does.Not.Contain("item-marker"));
            Assert.That(line, Does.Not.Contain("provider_state"));
        }
    }
}
