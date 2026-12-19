using LMLocal.Infrastructure.LlmApi.Protocols.AnthropicMessages;
using LMLocal.Infrastructure.LlmApi.Protocols.ChatCompletions;
using LMLocal.Infrastructure.LlmApi.Protocols.OpenAiResponses;
using LMLocal.Infrastructure.LlmApi.Provider;

namespace LMLocal.Infrastructure.LlmApi.Protocols
{
    /// <summary>Picks the protocol that serves a provider; providers without a protocol of their own speak Chat Completions.</summary>
    internal static class ChatProtocolResolver
    {
        private static readonly IChatProtocol ChatCompletions = new ChatCompletionsProtocol();

        private static readonly IChatProtocol Responses = new ResponsesProtocol();

        private static readonly IChatProtocol Messages = new MessagesProtocol();

        /// <summary>Returns the protocol of the given provider.</summary>
        public static IChatProtocol Resolve(ModelProvider provider)
        {
            switch (provider)
            {
                case ModelProvider.OpenAiResponses:
                    return Responses;
                case ModelProvider.AnthropicMessages:
                    return Messages;
                default:
                    return ChatCompletions;
            }
        }
    }
}
