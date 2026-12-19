namespace LMLocal.Core.Models
{
    /// <summary>Original provider payload of an assistant answer, kept so a protocol can send the answer back unchanged.</summary>
    public sealed class ProviderState
    {
        /// <summary>Protocol, endpoint, provider profile and model the payload came from; a protocol sends the payload back only when this matches.</summary>
        public string Source { get; }

        /// <summary>Raw JSON of the provider's answer items.</summary>
        public string ItemsJson { get; }

        public ProviderState(string source, string itemsJson)
        {
            Source = source;
            ItemsJson = itemsJson;
        }
    }
}
