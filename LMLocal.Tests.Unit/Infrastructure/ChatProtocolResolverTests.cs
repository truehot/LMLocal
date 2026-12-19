using System;
using LMLocal.Infrastructure.LlmApi.Protocols;
using LMLocal.Infrastructure.LlmApi.Protocols.AnthropicMessages;
using LMLocal.Infrastructure.LlmApi.Protocols.ChatCompletions;
using LMLocal.Infrastructure.LlmApi.Protocols.OpenAiResponses;
using LMLocal.Infrastructure.LlmApi.Provider;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure
{
    [TestFixture]
    public class ChatProtocolResolverTests
    {
        [Test]
        public void Resolve_EveryProviderButResponsesAndMessages_GivesChatCompletionsAndLegacyEndpoint()
        {
            foreach (ModelProvider provider in Enum.GetValues(typeof(ModelProvider)))
            {
                if (provider == ModelProvider.OpenAiResponses || provider == ModelProvider.AnthropicMessages)
                    continue;

                var protocol = ChatProtocolResolver.Resolve(provider);

                Assert.That(protocol, Is.InstanceOf<ChatCompletionsProtocol>(), provider.ToString());
                Assert.That(protocol.GetEndpoint(provider), Is.EqualTo(ProviderResolver.GetChatCompletionsEndpoint(provider)), provider.ToString());
                Assert.That(protocol.CreateSseParser(new ChatCall()), Is.InstanceOf<ChatCompletionsSseParser>(), provider.ToString());
                Assert.That(protocol.RequestHeaders, Is.Empty, provider.ToString());
            }
        }

        [Test]
        public void Resolve_OpenAiResponses_GivesResponsesProtocolAndEndpoint()
        {
            var protocol = ChatProtocolResolver.Resolve(ModelProvider.OpenAiResponses);

            Assert.That(protocol, Is.InstanceOf<ResponsesProtocol>());
            Assert.That(protocol.GetEndpoint(ModelProvider.OpenAiResponses), Is.EqualTo("/v1/responses"));
            Assert.That(protocol.CreateSseParser(new ChatCall { StateSource = "source" }), Is.InstanceOf<ResponsesSseParser>());
            Assert.That(protocol.RequestHeaders, Is.Empty);
        }

        [Test]
        public void Resolve_AnthropicMessages_GivesMessagesProtocolAndEndpoint()
        {
            var protocol = ChatProtocolResolver.Resolve(ModelProvider.AnthropicMessages);

            Assert.That(protocol, Is.InstanceOf<MessagesProtocol>());
            Assert.That(protocol.GetEndpoint(ModelProvider.AnthropicMessages), Is.EqualTo("/v1/messages"));
            Assert.That(protocol.CreateSseParser(new ChatCall { StateSource = "source" }), Is.InstanceOf<MessagesSseParser>());
        }
    }
}
