using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using LMLocal.Core.Common;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.LlmApi;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace LMLocal.Infrastructure.Persistence
{
    /// <summary>
    /// Pure serialization helpers for the JSON Lines chat log format. No I/O, no dependencies on services.
    /// </summary>
    internal static class ChatLogSerializer
    {
        /// <summary>Type of the first line of a session file.</summary>
        internal const string SessionStartType = "session_start";

        /// <summary>Type of a line that carries a chat message.</summary>
        internal const string MessageType = "message";

        /// <summary>
        /// Builds the consistent hourly file name: yyyyMMdd_HH_label.jsonl, still used by the subagent logs.
        /// </summary>
        internal static string BuildFileName(DateTime utcNow, string label)
        {
            return $"{utcNow:yyyyMMdd_HH}_{label}.jsonl";
        }

        /// <summary>
        /// Serializes a ChatMessage into a JSON line with type, session_id, timestamp and created_at.
        /// </summary>
        internal static string BuildMessageLine(ChatMessage message, string sessionId, DateTime utcNow)
        {
            object content = message.Content;

            if (content is List<ContentPart> parts)
            {
                int imageCount = parts.Count(p => p.Type == "image_url");
                if (imageCount > 0)
                    content = ChatMessagePlaceholders.FormatImagePlaceholder(imageCount);
            }

            var entry = new Dictionary<string, object>
            {
                { "type", MessageType },
                { "session_id", sessionId },
                { "timestamp", utcNow.ToString("o") },
                { "created_at", (message.Timestamp ?? utcNow).ToString("o") },
                { "role", message.Role },
                { "content", content },
                { "tool_call_id", message.ToolCallId },
                { "tool_calls", ToolCallProjection.ToWire(message.ToolCalls) },
                { "model_id", message.ModelId }
            };

            if (!string.IsNullOrEmpty(message.DisplayText))
                entry["display_text"] = message.DisplayText;

            if (!string.IsNullOrEmpty(message.SkillName))
                entry["skill_name"] = message.SkillName;

            if (!string.IsNullOrEmpty(message.RequestId))
                entry["request_id"] = message.RequestId;

            return JsonConvert.SerializeObject(entry) + Environment.NewLine;
        }

        /// <summary>
        /// Serializes the first line of a session file: the session id, when it was created, and the solution, Visual Studio installation and tab it belongs to.
        /// </summary>
        internal static string BuildSessionStartMarker(string sessionId, DateTime utcNow, string solution, string vs, string tabId)
        {
            var marker = new Dictionary<string, object>
            {
                { "type", SessionStartType },
                { "session_id", sessionId },
                { "timestamp", utcNow.ToString("o") },
                { "solution", string.IsNullOrEmpty(solution) ? null : solution },
                { "vs", string.IsNullOrEmpty(vs) ? null : vs },
                { "tab_id", string.IsNullOrEmpty(tabId) ? null : tabId }
            };

            return JsonConvert.SerializeObject(marker) + Environment.NewLine;
        }

        /// <summary>
        /// Reads a session_start line into the session header it describes, or null when the line is not one.
        /// </summary>
        internal static ChatSessionInfo ParseSessionStart(JObject obj)
        {
            if (obj == null || !IsSessionStart(obj))
                return null;

            return new ChatSessionInfo
            {
                SessionId = obj.Value<string>("session_id"),
                Solution = obj.Value<string>("solution"),
                Vs = obj.Value<string>("vs"),
                TabId = obj.Value<string>("tab_id"),
                Created = ParseTimestamp(obj)
            };
        }

        /// <summary>
        /// True when the entry opens a session.
        /// </summary>
        internal static bool IsSessionStart(JObject obj)
        {
            return string.Equals(obj?.Value<string>("type"), SessionStartType, StringComparison.Ordinal);
        }

        /// <summary>
        /// True when the entry carries a chat message; anything that is not a message or a session_start line is ignored.
        /// </summary>
        internal static bool IsMessage(JObject obj)
        {
            return string.Equals(obj?.Value<string>("type"), MessageType, StringComparison.Ordinal);
        }

        /// <summary>
        /// Deserializes a JObject (from jsonl) into a ChatMessage, or null if the line is malformed.
        /// </summary>
        internal static ChatMessage ParseChatMessage(JObject obj)
        {
            try
            {
                string role = obj.Value<string>("role");
                object content = obj["content"]?.ToObject<object>();
                string toolCallId = obj.Value<string>("tool_call_id");
                DateTime created = ParseTimestamp(obj, "created_at");
                if (created == DateTime.MinValue)
                    created = ParseTimestamp(obj);

                List<ToolCall> toolCalls = null;
                var toolCallsToken = obj["tool_calls"];
                if (toolCallsToken != null && toolCallsToken.Type != JTokenType.Null)
                {
                    toolCalls = toolCallsToken.ToObject<List<ToolCall>>();
                }

                return new ChatMessage(role ?? "unknown", content, toolCallId)
                {
                    ToolCalls = ToolCallProjection.FromWire(toolCalls),
                    ModelId = obj.Value<string>("model_id"),
                    DisplayText = obj.Value<string>("display_text"),
                    SkillName = obj.Value<string>("skill_name"),
                    RequestId = obj.Value<string>("request_id"),
                    Timestamp = created == DateTime.MinValue ? (DateTime?)null : created
                };
            }
            catch (Exception ex)
            {
                InternalLogger.Error("Failed to parse chat message from jsonl line", ex);
                return null;
            }
        }

        /// <summary>
        /// Parses one JSON Lines entry.
        /// </summary>
        internal static JObject ParseLine(string line)
        {
            using (var reader = new JsonTextReader(new StringReader(line)) { DateParseHandling = DateParseHandling.None })
            {
                return JObject.Load(reader);
            }
        }

        /// <summary>
        /// Reads a time field of an entry as UTC, or <see cref="DateTime.MinValue"/> when it is absent or unparsable.
        /// </summary>
        internal static DateTime ParseTimestamp(JObject obj, string field = "timestamp")
        {
            string timestamp = obj.Value<string>(field);
            if (!string.IsNullOrEmpty(timestamp)
                && DateTimeOffset.TryParse(timestamp, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset parsed))
            {
                return parsed.UtcDateTime;
            }

            return DateTime.MinValue;
        }
    }
}
