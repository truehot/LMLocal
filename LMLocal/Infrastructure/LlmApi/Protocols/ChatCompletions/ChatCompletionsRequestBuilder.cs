using System;
using System.Collections.Generic;
using LMLocal.Core.Common;
using LMLocal.Core.Models;

namespace LMLocal.Infrastructure.LlmApi.Protocols.ChatCompletions
{
    /// <summary>Builds the body of a Chat Completions request from a format-free call.</summary>
    internal class ChatCompletionsRequestBuilder
    {
        /// <summary>Builds the request with the given tools; null or empty sends no tools and drops the reasoning echo.</summary>
        public SendChatRequest BuildRequest(MessageContext messageContext, ModelContext modelContext, bool stream, IReadOnlyList<ToolDefinition> tools)
        {
            if (messageContext == null) throw new ArgumentNullException(nameof(messageContext));
            if (modelContext == null) throw new ArgumentNullException(nameof(modelContext));

            var request = CreateRequest(messageContext, modelContext, stream);
            AddTools(request, tools);
            ApplyReasoningEchoGate(request);
            return request;
        }

        private static SendChatRequest CreateRequest(MessageContext messageContext, ModelContext modelContext, bool stream)
        {
            var messages = new List<Message>();

            foreach (var msg in messageContext.Input)
            {
                var apiMessage = new Message
                {
                    Role = msg.Role,
                    Content = msg.Content,
                    ToolCallId = msg.ToolCallId,
                    ToolCalls = ToolCallProjection.ToWire(msg.ToolCalls),
                    ReasoningContent = modelContext.EchoReasoning ? msg.ReasoningContent : null
                };
                messages.Add(apiMessage);
            }

            return new SendChatRequest
            {
                Model = modelContext.ModelId,
                Messages = messages,
                Stream = stream,
                Temperature = modelContext.Temperature,
                TopP = modelContext.TopP,
                MaxCompletionTokens = modelContext.MaxOutputTokens,
                PresencePenalty = modelContext.PresencePenalty,
                FrequencyPenalty = modelContext.FrequencyPenalty,
                ReasoningEffort = modelContext.Reasoning,
                StreamOptions = stream ? new StreamOptions { IncludeUsage = stream } : null
            };
        }

        private static void AddTools(SendChatRequest request, IReadOnlyList<ToolDefinition> tools)
        {
            if (tools == null || tools.Count == 0)
                return;

            try
            {
                var openAiTools = ChatCompletionsTools.ConvertToOpenAiFormat(tools);
                request.Tools = openAiTools;
                request.ToolChoice = "auto";
                request.ParallelToolCalls = true;
            }
            catch (Exception ex)
            {
                InternalLogger.Warn("ChatCompletionsRequestBuilder: failed to add tools to request", ex);
            }
        }

        /// <summary>
        /// reasoning_content goes back only with the tools of the request, and never when the model profile opted out
        /// (the messages were already filtered in CreateRequest). The echoed size is kept on the request for the usage log.
        /// </summary>
        private static void ApplyReasoningEchoGate(SendChatRequest request)
        {
            bool hasTools = request.Tools != null && request.Tools.Count > 0;
            int messages = 0, chars = 0;

            foreach (var message in request.Messages)
            {
                if (string.IsNullOrEmpty(message?.ReasoningContent))
                    continue;

                if (!hasTools)
                {
                    message.ReasoningContent = null;
                    continue;
                }

                messages++;
                chars += message.ReasoningContent.Length;
            }

            request.ReasoningEchoChars = chars;

            if (messages > 0)
                InternalLogger.Info($"[ReasoningEcho] attached to {messages} message(s), {chars} chars, tools: {request.Tools.Count}.");
        }
    }
}
