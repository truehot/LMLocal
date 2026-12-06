namespace LMLocal.Infrastructure.WebView.Models
{
    /// <summary>
    /// Payload of SetApiKeyProtectionAsync: true stores the API keys encrypted with Windows DPAPI, false keeps them as plain text.
    /// </summary>
    public class SetApiKeyProtectionRequest
    {
        /// <summary>Requested storage mode.</summary>
        public bool Protect { get; set; }
    }
}
