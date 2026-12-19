namespace LMLocal.Application.Abstractions.Ports
{
    /// <summary>Provider facts Application needs without knowing the concrete provider model.</summary>
    public interface IProviderPolicy
    {
        /// <summary>True when the backend accepts only strictly alternating user/assistant turns; unknown, empty and null names give false.</summary>
        bool RequiresStrictRoleAlternation(string providerName);

        /// <summary>Reasoning effort a compaction summary sends when the model profile sets one: "low" for the Responses API, "none" otherwise.</summary>
        string GetSummaryReasoningEffort(string providerName);
    }
}
