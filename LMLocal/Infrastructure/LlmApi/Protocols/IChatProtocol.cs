using System.Collections.Generic;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.LlmApi.Provider;

namespace LMLocal.Infrastructure.LlmApi.Protocols
{
    /// <summary>Wire format of one protocol family: endpoint, request body, response and stream parsing.</summary>
    internal interface IChatProtocol
    {
        /// <summary>Identifier of this protocol in the source of saved provider data.</summary>
        string StateSourceName { get; }

        /// <summary>Headers every request of the protocol carries; a profile header of the same name wins.</summary>
        IReadOnlyList<KeyValuePair<string, string>> RequestHeaders { get; }

        /// <summary>Endpoint path of the chat call for the given provider.</summary>
        string GetEndpoint(ModelProvider provider);

        /// <summary>Builds the JSON request body and the counters of the usage log.</summary>
        ChatRequestBody BuildBody(ChatCall call);

        /// <summary>Parses a complete response; null when the body cannot be parsed.</summary>
        ChatCompletionResult ParseCompletion(string json);

        /// <summary>Creates the stream parser of the call.</summary>
        ISseParser CreateSseParser(ChatCall call);
    }
}
