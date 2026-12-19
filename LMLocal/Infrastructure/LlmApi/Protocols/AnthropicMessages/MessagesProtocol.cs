using System;
using System.Collections.Generic;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Core.Common;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.LlmApi.Provider;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace LMLocal.Infrastructure.LlmApi.Protocols.AnthropicMessages
{
    /// <summary>Anthropic Messages API protocol: the messages endpoint, its request body, response parsing and event stream.</summary>
    internal sealed class MessagesProtocol : IChatProtocol
    {
        /// <summary>Name of the header that carries the API version of every Anthropic request.</summary>
        internal const string VersionHeaderName = "anthropic-version";

        /// <summary>API version every request asks for.</summary>
        internal const string ApiVersion = "2026-10-21";

        /// <summary>Headers every Anthropic request carries; the version value from a provider profile wins over this default.</summary>
        internal static readonly IReadOnlyList<KeyValuePair<string, string>> DefaultHeaders = new[]
        {
            new KeyValuePair<string, string>(VersionHeaderName, ApiVersion)
        };

        private readonly MessagesRequestBuilder _requestBuilder = new MessagesRequestBuilder();

        /// <summary>Identifier of this protocol in the source of saved provider data.</summary>
        public string StateSourceName => StateSource.Messages;

        /// <summary>Messages requests carry the anthropic-version header.</summary>
        public IReadOnlyList<KeyValuePair<string, string>> RequestHeaders => DefaultHeaders;

        /// <summary>Endpoint path of the Messages call.</summary>
        public string GetEndpoint(ModelProvider provider)
        {
            return ApiEndpoints.Messages;
        }

        /// <summary>Builds the JSON body and the full source of the answer's provider state, fingerprint included.</summary>
        public ChatRequestBody BuildBody(ChatCall call)
        {
            if (call == null) throw new ArgumentNullException(nameof(call));

            return _requestBuilder.BuildRequestBody(call.Messages, call.Model, call.Stream, call.Tools, call.StateSource);
        }

        /// <summary>Parses a complete response; null when the body is not a JSON object, and an ApiException when the answer failed.</summary>
        public ChatCompletionResult ParseCompletion(string json)
        {
            if (string.IsNullOrWhiteSpace(json))
                return null;

            JObject response;

            try
            {
                response = json.ParseJson() as JObject;
            }
            catch (JsonException ex)
            {
                InternalLogger.Error("MessagesProtocol: failed to parse response JSON", ex);
                return null;
            }

            if (response == null)
                return null;

            var outcome = MessagesResultMapper.Map(response);

            if (outcome.IsError)
                throw outcome.ToException();

            return new ChatCompletionResult
            {
                Text = ReadText(response),
                FinishReason = outcome.FinishReason,
                Usage = outcome.Usage
            };
        }

        /// <summary>Creates the event stream parser of the call, stamped with the source of the call.</summary>
        public ISseParser CreateSseParser(ChatCall call)
        {
            return new MessagesSseParser(call?.StateSource);
        }

        /// <summary>Text of the text blocks of the answer; separate blocks are joined by a blank line.</summary>
        private static string ReadText(JObject response)
        {
            var content = response?["content"] as JArray;
            if (content == null)
                return null;

            var texts = new List<string>();

            foreach (var token in content)
            {
                var block = token as JObject;
                if (block == null || !string.Equals(block["type"]?.ToString(), "text", StringComparison.Ordinal))
                    continue;

                string text = block["text"]?.ToString();
                if (!string.IsNullOrEmpty(text))
                    texts.Add(text);
            }

            return texts.Count == 0 ? null : string.Join("\n\n", texts);
        }
    }
}
