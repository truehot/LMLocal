using System;
using System.Collections.Generic;
using System.Text;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Core.Common;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.LlmApi.Provider;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace LMLocal.Infrastructure.LlmApi.Protocols.OpenAiResponses
{
    /// <summary>OpenAI Responses API protocol: the responses endpoint, its request body, response parsing and event stream.</summary>
    internal sealed class ResponsesProtocol : IChatProtocol
    {
        private static readonly IReadOnlyList<KeyValuePair<string, string>> NoHeaders = new KeyValuePair<string, string>[0];

        private readonly ResponsesRequestBuilder _requestBuilder = new ResponsesRequestBuilder();

        /// <summary>Identifier of this protocol in the source of saved provider data.</summary>
        public string StateSourceName => StateSource.Responses;

        /// <summary>Responses needs no headers besides the profile ones.</summary>
        public IReadOnlyList<KeyValuePair<string, string>> RequestHeaders => NoHeaders;

        /// <summary>Endpoint path of the Responses call.</summary>
        public string GetEndpoint(ModelProvider provider)
        {
            return ApiEndpoints.Responses;
        }

        /// <summary>Builds the JSON body; the protocol echoes no reasoning_content, so that counter stays zero.</summary>
        public ChatRequestBody BuildBody(ChatCall call)
        {
            if (call == null) throw new ArgumentNullException(nameof(call));

            return new ChatRequestBody
            {
                Json = _requestBuilder.BuildJson(call.Messages, call.Model, call.Stream, call.Tools, call.StateSource)
            };
        }

        /// <summary>Parses a complete response; null when the body is not a JSON object, and an ApiException when the provider reports a failed answer.</summary>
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
                InternalLogger.Error("ResponsesProtocol: failed to parse response JSON", ex);
                return null;
            }

            if (response == null)
                return null;

            var outcome = ResponsesResultMapper.Map(response);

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
            return new ResponsesSseParser(call?.StateSource);
        }

        /// <summary>Text of the output_text parts of every message the answer holds; separate messages are joined by a line break.</summary>
        private static string ReadText(JObject response)
        {
            var output = response?["output"] as JArray;
            if (output == null)
                return null;

            var messages = new List<string>();

            foreach (var token in output)
            {
                var message = token as JObject;
                if (message == null || !string.Equals(message["type"]?.ToString(), "message", StringComparison.Ordinal))
                    continue;

                var content = message["content"] as JArray;
                if (content == null)
                    continue;

                var parts = new StringBuilder();

                foreach (var partToken in content)
                {
                    var part = partToken as JObject;
                    if (part == null || !string.Equals(part["type"]?.ToString(), "output_text", StringComparison.Ordinal))
                        continue;

                    parts.Append(part["text"]?.ToString() ?? string.Empty);
                }

                if (parts.Length > 0)
                    messages.Add(parts.ToString());
            }

            return messages.Count == 0 ? null : string.Join("\n", messages);
        }
    }
}
