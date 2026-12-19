using System;
using System.Collections.Generic;
using System.Linq;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Core.Common;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.LlmApi.Provider;
using Newtonsoft.Json;

namespace LMLocal.Infrastructure.LlmApi.Protocols.ChatCompletions
{
    /// <summary>Chat Completions protocol: the OpenAI-compatible chat endpoint, its request body, response parsing and SSE stream.</summary>
    internal sealed class ChatCompletionsProtocol : IChatProtocol
    {
        private static readonly IReadOnlyList<KeyValuePair<string, string>> NoHeaders = new KeyValuePair<string, string>[0];

        private readonly ChatCompletionsRequestBuilder _requestBuilder = new ChatCompletionsRequestBuilder();

        /// <summary>Identifier of this protocol in the source of saved provider data.</summary>
        public string StateSourceName => StateSource.ChatCompletions;

        /// <summary>Chat Completions needs no headers besides the profile ones.</summary>
        public IReadOnlyList<KeyValuePair<string, string>> RequestHeaders => NoHeaders;

        /// <summary>Endpoint path of the Chat Completions call of the provider.</summary>
        public string GetEndpoint(ModelProvider provider)
        {
            return ProviderResolver.GetChatCompletionsEndpoint(provider);
        }

        /// <summary>Builds the JSON body and keeps the reasoning echo counter for the usage log.</summary>
        public ChatRequestBody BuildBody(ChatCall call)
        {
            if (call == null) throw new ArgumentNullException(nameof(call));

            var request = _requestBuilder.BuildRequest(call.Messages, call.Model, call.Stream, call.Tools);

            return new ChatRequestBody
            {
                Json = request.ToJson(),
                ReasoningEchoChars = request.ReasoningEchoChars
            };
        }

        /// <summary>Parses a complete response; null when the body is not valid JSON.</summary>
        public ChatCompletionResult ParseCompletion(string json)
        {
            SendChatResponse response;

            try
            {
                response = json.FromJson<SendChatResponse>();
            }
            catch (JsonException ex)
            {
                InternalLogger.Error("ChatCompletionsProtocol: failed to parse response JSON", ex);
                return null;
            }

            var choice = response?.Choices?.FirstOrDefault(x => x != null);

            return new ChatCompletionResult
            {
                Text = choice?.Message?.Content,
                FinishReason = choice?.FinishReason,
                Usage = ConvertUsage(response?.Usage)
            };
        }

        /// <summary>Creates the SSE parser of the Chat Completions stream.</summary>
        public ISseParser CreateSseParser(ChatCall call)
        {
            return new ChatCompletionsSseParser();
        }

        /// <summary>Maps the wire usage of the response to the format-free token usage.</summary>
        private static TokenUsageMetadata ConvertUsage(CompletionUsage usage)
        {
            if (usage == null)
                return null;

            return new TokenUsageMetadata
            {
                TotalTokens = usage.TotalTokens,
                PromptTokens = usage.PromptTokens,
                CompletionTokens = usage.CompletionTokens,
                ReasoningTokens = usage.CompletionTokensDetails?.ReasoningTokens,
                CachedTokens = usage.PromptTokensDetails?.CachedTokens
            };
        }
    }
}
