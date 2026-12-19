using System.Collections.Generic;
using LMLocal.Core.Models;

namespace LMLocal.Infrastructure.LlmApi.Protocols
{
    /// <summary>A chat request without the wire format of any protocol.</summary>
    internal class ChatCall
    {
        /// <summary>Conversation and system prompt to send.</summary>
        public MessageContext Messages { get; set; }

        /// <summary>Model id and sampling parameters to send.</summary>
        public ModelContext Model { get; set; }

        /// <summary>Tools the model may call; null or empty when the request carries none.</summary>
        public IReadOnlyList<ToolDefinition> Tools { get; set; }

        /// <summary>True when the answer arrives as a server-sent event stream.</summary>
        public bool Stream { get; set; }

        /// <summary>Protocol, endpoint, provider profile and model of this call; saved provider data goes back only when its source matches this value.</summary>
        public string StateSource { get; set; }
    }
}
