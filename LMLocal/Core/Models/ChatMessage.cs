using System;
using System.Collections.Generic;

namespace LMLocal.Core.Models
{
    public class ChatMessage
    {
        /// <summary>
        /// Role of the message sender. Common values: "user", "assistant", "system" (or developer?), "tool".
        /// </summary>
        public string Role { get; }

        /// <summary>
        /// Content of the message. Can be a string for simple text messages, or null for assistant messages with only tool calls.
        /// </summary>
        public object Content { get; }

        /// <summary>
        /// Optional ID for tool call being responded to (required when role is "tool").
        /// </summary>
        public string ToolCallId { get; set; }

        /// <summary>
        /// Tool calls initiated by assistant (only for role="assistant" when tool_calls are present).
        /// </summary>
        public IReadOnlyList<ChatToolCall> ToolCalls { get; set; }

        /// <summary>
        /// Id of the model that produced this assistant message.
        /// </summary>
        public string ModelId { get; set; }

        /// <summary>
        /// Time the message was created, in UTC. Persisted as created_at so it survives a rewrite of the history;
        /// UI only, it is never sent to the model.
        /// </summary>
        public DateTime? Timestamp { get; set; }

        /// <summary>
        /// Text the user typed, without the skill text the model received; persisted as display_text. UI and history
        /// bookkeeping only, it is never sent to the model.
        /// </summary>
        public string DisplayText { get; set; }

        /// <summary>
        /// Name of the skill the message invoked with /name; persisted as skill_name. UI only.
        /// </summary>
        public string SkillName { get; set; }

        /// <summary>
        /// Reasoning text of this assistant message, echoed back as reasoning_content to providers that require it
        /// (DeepSeek thinking mode with tools). Kept in memory only, not written to the chat log.
        /// </summary>
        public string ReasoningContent { get; set; }

        /// <summary>Original provider answer of this assistant message. Kept in memory only, not written to the chat log.</summary>
        public ProviderState ProviderState { get; set; }

        /// <summary>
        /// Id of the request the user message belongs to; persisted as request_id. It ties the file changes of a request to
        /// the answer they came from, so a replaced answer can discard them. UI and history bookkeeping only, it is never sent to the model.
        /// </summary>
        public string RequestId { get; set; }

        public ChatMessage(string role, object content, string toolCallId = null)
        {
            Role = role;
            Content = content;
            ToolCallId = toolCallId;
        }

        /// <summary>Returns a copy with the given content and tool calls and without the provider state, which no longer matches an edited message.</summary>
        public ChatMessage CopyWith(object content, IReadOnlyList<ChatToolCall> toolCalls)
        {
            return new ChatMessage(Role, content, ToolCallId)
            {
                ToolCalls = toolCalls,
                ModelId = ModelId,
                Timestamp = Timestamp,
                DisplayText = DisplayText,
                SkillName = SkillName,
                ReasoningContent = ReasoningContent,
                RequestId = RequestId
            };
        }
    }
}
