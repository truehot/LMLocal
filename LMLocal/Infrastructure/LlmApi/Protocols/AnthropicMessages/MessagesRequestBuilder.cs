using System;
using System.Collections.Generic;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using LMLocal.Core.Common;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.LlmApi.Converter;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace LMLocal.Infrastructure.LlmApi.Protocols.AnthropicMessages
{
    /// <summary>Builds the body of an Anthropic Messages API request from a format-free call, and the source of the answer's provider state with the prefix fingerprint.</summary>
    internal class MessagesRequestBuilder
    {
        private const int DefaultMaxTokens = 64000;
        private const string CacheControlType = "ephemeral";
        private const string ToolIdPrefix = "toolu_";
        private const int ToolIdHashLength = 24;

        /// <summary>Closes a request that ends with the model's own unfinished answer: current models reject such a request.</summary>
        internal const string ContinuePrompt = "Continue your last answer from the point where it stopped. Do not repeat what is already written.";

        private static readonly Regex ValidToolId = new Regex("^[A-Za-z0-9_-]+$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

        /// <summary>Builds the body; an assistant message whose saved blocks match the full source, fingerprint included, goes back as it was.</summary>
        public ChatRequestBody BuildRequestBody(MessageContext messageContext, ModelContext modelContext, bool stream, IReadOnlyList<ToolDefinition> tools, string stateSource)
        {
            if (messageContext == null) throw new ArgumentNullException(nameof(messageContext));
            if (modelContext == null) throw new ArgumentNullException(nameof(modelContext));

            string system = ProtocolContent.CollectInstructions(messageContext);
            var toolDefinitions = BuildTools(tools, stream);
            string fingerprint = ComputeFingerprint(system, toolDefinitions);
            string fullSource = StateSource.WithFingerprint(stateSource, fingerprint);

            var body = new JObject
            {
                ["model"] = modelContext.ModelId,
                ["max_tokens"] = modelContext.MaxOutputTokens.HasValue && modelContext.MaxOutputTokens.Value > 0
                    ? modelContext.MaxOutputTokens.Value
                    : DefaultMaxTokens,
                ["stream"] = stream,
                ["messages"] = BuildMessages(messageContext.Input, fullSource)
            };

            if (!string.IsNullOrEmpty(system))
            {
                if (stream)
                    body["system"] = BuildCachedSystem(system);
                else
                    body["system"] = system;
            }

            if (toolDefinitions.Count > 0)
                body["tools"] = toolDefinitions;

            ApplyThinking(body, modelContext, stream);

            if (stream)
                body["cache_control"] = CacheControl();

            return new ChatRequestBody
            {
                Json = body.ToString(Formatting.None),
                StateSource = fullSource
            };
        }

        /// <summary>The system prompt as one cached text block, so the cached prefix stays after history compaction.</summary>
        private static JArray BuildCachedSystem(string system)
        {
            return new JArray
            {
                new JObject
                {
                    ["type"] = "text",
                    ["text"] = system,
                    ["cache_control"] = CacheControl()
                }
            };
        }

        private static JObject CacheControl()
        {
            return new JObject { ["type"] = CacheControlType };
        }

        private static JArray BuildTools(IReadOnlyList<ToolDefinition> tools, bool stream)
        {
            var definitions = new JArray();

            if (tools == null)
                return definitions;

            foreach (var tool in tools)
            {
                if (tool == null)
                    continue;

                var definition = new JObject
                {
                    ["name"] = tool.Name,
                    ["input_schema"] = JObject.FromObject(ToolDefinitionConverter.ConvertParameters(tool.Parameters))
                };

                if (!string.IsNullOrEmpty(tool.Description))
                    definition["description"] = tool.Description;

                if (stream)
                    definition["eager_input_streaming"] = true;

                definitions.Add(definition);
            }

            return definitions;
        }

        private static JArray BuildMessages(IReadOnlyList<ChatMessage> messages, string fullSource)
        {
            var result = new JArray();
            if (messages == null)
                return result;

            JObject openToolResultMessage = null;

            foreach (var message in messages)
            {
                if (message == null)
                    continue;

                switch (message.Role)
                {
                    case "system":
                        break;

                    case "tool":
                        if (openToolResultMessage == null)
                        {
                            openToolResultMessage = new JObject
                            {
                                ["role"] = "user",
                                ["content"] = new JArray()
                            };
                            result.Add(openToolResultMessage);
                        }

                        ((JArray)openToolResultMessage["content"]).Add(BuildToolResultBlock(message));
                        break;

                    case "user":
                        var userBlocks = BuildUserBlocks(message.Content);

                        if (openToolResultMessage != null)
                        {
                            var toolContent = (JArray)openToolResultMessage["content"];
                            foreach (var block in userBlocks)
                                toolContent.Add(block);

                            openToolResultMessage = null;
                        }
                        else if (userBlocks.Count > 0)
                        {
                            result.Add(new JObject
                            {
                                ["role"] = "user",
                                ["content"] = userBlocks
                            });
                        }

                        break;

                    case "assistant":
                        openToolResultMessage = null;
                        var assistantBlocks = BuildAssistantBlocks(message, fullSource);

                        if (assistantBlocks.Count > 0)
                        {
                            result.Add(new JObject
                            {
                                ["role"] = "assistant",
                                ["content"] = assistantBlocks
                            });
                        }

                        break;

                    default:
                        openToolResultMessage = null;
                        break;
                }
            }

            if (EndsWithAssistantText(result))
            {
                result.Add(new JObject
                {
                    ["role"] = "user",
                    ["content"] = BuildUserBlocks(ContinuePrompt)
                });
            }

            return result;
        }

        /// <summary>True when the last message is an assistant answer without tool calls; an open call needs its result, not a text.</summary>
        private static bool EndsWithAssistantText(JArray messages)
        {
            var last = messages.Count > 0 ? messages[messages.Count - 1] : null;
            if ((string)last?["role"] != "assistant")
                return false;

            foreach (var block in (JArray)last["content"])
            {
                if ((string)block["type"] == "tool_use")
                    return false;
            }

            return true;
        }

        private static JArray BuildUserBlocks(object content)
        {
            var blocks = new JArray();

            if (content is string text)
            {
                if (!string.IsNullOrWhiteSpace(text))
                    blocks.Add(new JObject { ["type"] = "text", ["text"] = text });

                return blocks;
            }

            var parts = content as IEnumerable<ContentPart>;
            if (parts == null)
                return blocks;

            foreach (var part in parts)
            {
                if (part == null)
                    continue;

                if (string.Equals(part.Type, "image_url", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(part.ImageUrl?.Url))
                {
                    var image = BuildImageBlock(part.ImageUrl.Url);
                    if (image != null)
                        blocks.Add(image);
                }
                else if (!string.IsNullOrWhiteSpace(part.Text))
                {
                    blocks.Add(new JObject
                    {
                        ["type"] = "text",
                        ["text"] = part.Text
                    });
                }
            }

            return blocks;
        }

        private static JObject BuildImageBlock(string url)
        {
            const string dataPrefix = "data:";

            if (url.StartsWith(dataPrefix, StringComparison.OrdinalIgnoreCase))
            {
                int comma = url.IndexOf(',');
                if (comma <= dataPrefix.Length)
                    return null;

                string header = url.Substring(dataPrefix.Length, comma - dataPrefix.Length);
                if (header.IndexOf("base64", StringComparison.OrdinalIgnoreCase) < 0)
                    return null;

                int semicolon = header.IndexOf(';');
                string mediaType = semicolon >= 0 ? header.Substring(0, semicolon) : header;
                if (string.IsNullOrEmpty(mediaType))
                    return null;

                return new JObject
                {
                    ["type"] = "image",
                    ["source"] = new JObject
                    {
                        ["type"] = "base64",
                        ["media_type"] = mediaType,
                        ["data"] = url.Substring(comma + 1)
                    }
                };
            }

            if (Uri.TryCreate(url, UriKind.Absolute, out Uri uri) &&
                (string.Equals(uri.Scheme, "http", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(uri.Scheme, "https", StringComparison.OrdinalIgnoreCase)))
            {
                return new JObject
                {
                    ["type"] = "image",
                    ["source"] = new JObject
                    {
                        ["type"] = "url",
                        ["url"] = url
                    }
                };
            }

            return null;
        }

        private static JArray BuildAssistantBlocks(ChatMessage message, string fullSource)
        {
            var saved = TryGetSavedBlocks(message.ProviderState, fullSource);
            if (saved != null)
                return saved;

            var blocks = new JArray();
            string text = ProtocolContent.ReadText(message.Content);

            if (!string.IsNullOrWhiteSpace(text))
                blocks.Add(new JObject { ["type"] = "text", ["text"] = text });

            if (message.ToolCalls != null)
            {
                foreach (var call in message.ToolCalls)
                {
                    if (call == null)
                        continue;

                    blocks.Add(new JObject
                    {
                        ["type"] = "tool_use",
                        ["id"] = SanitizeToolId(call.Id),
                        ["name"] = call.Name,
                        ["input"] = ParseToolInput(call.Arguments)
                    });
                }
            }

            return blocks;
        }

        private static JObject BuildToolResultBlock(ChatMessage message)
        {
            return new JObject
            {
                ["type"] = "tool_result",
                ["tool_use_id"] = SanitizeToolId(message.ToolCallId),
                ["content"] = ProtocolContent.ReadText(message.Content) ?? string.Empty
            };
        }

        /// <summary>Saved blocks of a matching answer; null when the state is missing, comes from another source or holds no blocks.</summary>
        private static JArray TryGetSavedBlocks(ProviderState state, string fullSource)
        {
            if (state == null
                || string.IsNullOrEmpty(fullSource)
                || string.IsNullOrWhiteSpace(state.ItemsJson)
                || !string.Equals(state.Source, fullSource, StringComparison.Ordinal))
            {
                return null;
            }

            JArray items;
            try
            {
                items = state.ItemsJson.ParseJson() as JArray;
            }
            catch (JsonException)
            {
                return null;
            }

            return items != null && items.Count > 0 ? items : null;
        }

        private static JObject ParseToolInput(string arguments)
        {
            if (string.IsNullOrWhiteSpace(arguments))
                return new JObject();

            try
            {
                return arguments.ParseJson() as JObject ?? new JObject();
            }
            catch (JsonException)
            {
                return new JObject();
            }
        }

        /// <summary>An id of a call or its result in the shape the API accepts; an id with other characters becomes a stable hash of itself, so the call and its result still match.</summary>
        private static string SanitizeToolId(string id)
        {
            if (!string.IsNullOrEmpty(id) && ValidToolId.IsMatch(id))
                return id;

            return ToolIdPrefix + Sha256Hex(id ?? string.Empty).Substring(0, ToolIdHashLength);
        }

        private static string ComputeFingerprint(string system, JArray tools)
        {
            string toolsJson = tools != null ? tools.ToString(Formatting.None) : "[]";
            return Sha256Hex((system ?? string.Empty) + "\u0000" + toolsJson);
        }

        private static string Sha256Hex(string value)
        {
            using (var sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(value));
                var builder = new StringBuilder(hash.Length * 2);

                foreach (byte b in hash)
                    builder.Append(b.ToString("x2", CultureInfo.InvariantCulture));

                return builder.ToString();
            }
        }

        private static void ApplyThinking(JObject body, ModelContext modelContext, bool stream)
        {
            if (IsOlderThinkingModel(modelContext.ModelId))
                return;

            string raw = modelContext.Reasoning;
            bool unset = string.IsNullOrWhiteSpace(raw);
            bool off = (!unset && string.Equals(raw.Trim(), "none", StringComparison.OrdinalIgnoreCase)) || (unset && !stream);

            if (off)
            {
                body["output_config"] = new JObject { ["effort"] = "low" };
                return;
            }

            body["thinking"] = new JObject
            {
                ["type"] = "adaptive",
                ["display"] = "summarized"
            };

            if (!unset)
                body["output_config"] = new JObject { ["effort"] = raw.Trim() };
        }

        /// <summary>Models that reject adaptive thinking, and Haiku 4.5 also rejects effort; neither field goes to them.</summary>
        private static bool IsOlderThinkingModel(string modelId)
        {
            if (string.IsNullOrWhiteSpace(modelId))
                return false;

            string id = modelId.Trim();

            return id.StartsWith("claude-haiku-4-5", StringComparison.OrdinalIgnoreCase)
                || id.StartsWith("claude-opus-4-5", StringComparison.OrdinalIgnoreCase);
        }
    }
}
