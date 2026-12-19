using System;
using System.Collections.Generic;
using LMLocal.Core.Common;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.LlmApi.Converter;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace LMLocal.Infrastructure.LlmApi.Protocols.OpenAiResponses
{
    /// <summary>Builds the body of an OpenAI Responses API request from a format-free call.</summary>
    internal class ResponsesRequestBuilder
    {
        /// <summary>Builds the JSON body; an assistant message whose saved provider state came from the same source is sent back as it was.</summary>
        public string BuildJson(MessageContext messageContext, ModelContext modelContext, bool stream, IReadOnlyList<ToolDefinition> tools, string stateSource)
        {
            if (messageContext == null) throw new ArgumentNullException(nameof(messageContext));
            if (modelContext == null) throw new ArgumentNullException(nameof(modelContext));

            var body = new JObject
            {
                ["model"] = modelContext.ModelId,
                ["store"] = false,
                ["stream"] = stream,
                ["input"] = BuildInput(messageContext.Input, stateSource)
            };

            string instructions = ProtocolContent.CollectInstructions(messageContext);
            if (!string.IsNullOrEmpty(instructions))
                body["instructions"] = instructions;

            if (modelContext.MaxOutputTokens.HasValue)
                body["max_output_tokens"] = modelContext.MaxOutputTokens.Value;

            ApplyReasoning(body, modelContext);
            ApplyTools(body, tools);

            return body.ToString(Formatting.None);
        }

        private static JArray BuildInput(IReadOnlyList<ChatMessage> messages, string stateSource)
        {
            var input = new JArray();

            if (messages == null)
                return input;

            foreach (var message in messages)
            {
                if (message == null)
                    continue;

                switch (message.Role)
                {
                    case "system":
                        break;
                    case "user":
                        input.Add(BuildUserItem(message));
                        break;
                    case "assistant":
                        AppendAssistant(input, message, stateSource);
                        break;
                    case "tool":
                        input.Add(BuildToolOutput(message));
                        break;
                }
            }

            return input;
        }

        private static JObject BuildUserItem(ChatMessage message)
        {
            var contentParts = message.Content as IEnumerable<ContentPart>;

            if (contentParts == null)
            {
                return new JObject
                {
                    ["role"] = "user",
                    ["content"] = ProtocolContent.ReadText(message.Content) ?? string.Empty
                };
            }

            var parts = new JArray();

            foreach (var part in contentParts)
            {
                if (part == null)
                    continue;

                if (string.Equals(part.Type, "image_url", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(part.ImageUrl?.Url))
                {
                    parts.Add(new JObject
                    {
                        ["type"] = "input_image",
                        ["image_url"] = part.ImageUrl.Url,
                        ["detail"] = "auto"
                    });
                }
                else if (!string.IsNullOrEmpty(part.Text))
                {
                    parts.Add(new JObject
                    {
                        ["type"] = "input_text",
                        ["text"] = part.Text
                    });
                }
            }

            return new JObject
            {
                ["role"] = "user",
                ["content"] = parts
            };
        }

        private static void AppendAssistant(JArray input, ChatMessage message, string stateSource)
        {
            if (TryAppendProviderState(input, message.ProviderState, stateSource))
                return;

            bool hasToolCalls = message.ToolCalls != null && message.ToolCalls.Count > 0;
            string text = ProtocolContent.ReadText(message.Content);

            if (!string.IsNullOrEmpty(text))
            {
                input.Add(new JObject
                {
                    ["role"] = "assistant",
                    ["content"] = text,
                    ["phase"] = hasToolCalls ? "commentary" : "final_answer"
                });
            }

            if (!hasToolCalls)
                return;

            foreach (var call in message.ToolCalls)
            {
                if (call == null)
                    continue;

                input.Add(new JObject
                {
                    ["type"] = "function_call",
                    ["call_id"] = call.Id,
                    ["name"] = call.Name,
                    ["arguments"] = string.IsNullOrEmpty(call.Arguments) ? "{}" : call.Arguments
                });
            }
        }

        /// <summary>Appends the saved answer items as they were; false when the state is missing, came from another target or holds no items.</summary>
        private static bool TryAppendProviderState(JArray input, ProviderState state, string stateSource)
        {
            if (state == null
                || string.IsNullOrEmpty(stateSource)
                || string.IsNullOrWhiteSpace(state.ItemsJson)
                || !string.Equals(state.Source, stateSource, StringComparison.Ordinal))
            {
                return false;
            }

            JArray items;
            try
            {
                items = state.ItemsJson.ParseJson() as JArray;
            }
            catch (JsonException)
            {
                return false;
            }

            if (items == null || items.Count == 0)
                return false;

            foreach (var item in items)
                input.Add(item);

            return true;
        }

        private static JObject BuildToolOutput(ChatMessage message)
        {
            return new JObject
            {
                ["type"] = "function_call_output",
                ["call_id"] = message.ToolCallId,
                ["output"] = ProtocolContent.ReadText(message.Content) ?? string.Empty
            };
        }

        private static void ApplyReasoning(JObject body, ModelContext modelContext)
        {
            string effort = modelContext.Reasoning;
            if (string.IsNullOrWhiteSpace(effort))
                return;

            bool reasoningOff = string.Equals(effort.Trim(), "none", StringComparison.OrdinalIgnoreCase);

            var reasoning = new JObject
            {
                ["effort"] = effort.Trim()
            };

            if (!reasoningOff)
                reasoning["summary"] = "auto";

            body["reasoning"] = reasoning;

            if (!reasoningOff)
                return;

            if (modelContext.Temperature.HasValue)
                body["temperature"] = modelContext.Temperature.Value;

            if (modelContext.TopP.HasValue)
                body["top_p"] = modelContext.TopP.Value;
        }

        private static void ApplyTools(JObject body, IReadOnlyList<ToolDefinition> tools)
        {
            if (tools == null || tools.Count == 0)
                return;

            var items = new JArray();

            foreach (var tool in tools)
            {
                if (tool == null)
                    continue;

                var definition = new JObject
                {
                    ["type"] = "function",
                    ["name"] = tool.Name,
                    ["parameters"] = JObject.FromObject(ToolDefinitionConverter.ConvertParameters(tool.Parameters)),
                    ["strict"] = false
                };

                if (!string.IsNullOrEmpty(tool.Description))
                    definition["description"] = tool.Description;

                items.Add(definition);
            }

            if (items.Count == 0)
                return;

            body["tools"] = items;
            body["tool_choice"] = "auto";
            body["parallel_tool_calls"] = true;
        }
    }
}
