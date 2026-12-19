using LMLocal.Application.Abstractions.Ports;

namespace LMLocal.Infrastructure.LlmApi.Provider
{
    /// <summary>Answers provider questions from <see cref="ProviderResolver"/>.</summary>
    internal class ProviderPolicy : IProviderPolicy
    {
        /// <summary>True only for LlamaCpp, resolved like everywhere else (unknown names fall back to LmStudio).</summary>
        public bool RequiresStrictRoleAlternation(string providerName)
        {
            return ProviderResolver.ResolveProvider(providerName) == ModelProvider.LlamaCpp;
        }

        /// <summary>"low" for the OpenAI Responses API, where some models reject "none" with a 400; "none" for every other provider, resolved like everywhere else.</summary>
        public string GetSummaryReasoningEffort(string providerName)
        {
            return ProviderResolver.ResolveProvider(providerName) == ModelProvider.OpenAiResponses ? "low" : "none";
        }
    }
}
