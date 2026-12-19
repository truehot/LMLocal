using System.Globalization;

namespace LMLocal.Infrastructure.LlmApi.Protocols
{
    /// <summary>Source of saved provider data: protocol, endpoint, provider profile and model, so the data never goes back to another target.</summary>
    internal static class StateSource
    {
        /// <summary>Protocol part of a Responses API source.</summary>
        public const string Responses = "responses";

        /// <summary>Protocol part of a Chat Completions source.</summary>
        public const string ChatCompletions = "chat-completions";

        /// <summary>Protocol part of an Anthropic Messages API source.</summary>
        public const string Messages = "messages";

        /// <summary>Builds the source string; a call without a provider profile (a subagent run) leaves the profile part empty.</summary>
        public static string Build(string protocol, string baseUrl, int? providerId, string modelId)
        {
            return string.Join("|",
                protocol ?? string.Empty,
                baseUrl ?? string.Empty,
                providerId.HasValue ? providerId.Value.ToString(CultureInfo.InvariantCulture) : string.Empty,
                modelId ?? string.Empty);
        }

        /// <summary>Appends a protocol fingerprint to the source, so saved data goes back only while the request prefix it was created with is unchanged.</summary>
        public static string WithFingerprint(string source, string fingerprint)
        {
            if (string.IsNullOrEmpty(fingerprint))
                return source;

            return string.IsNullOrEmpty(source) ? fingerprint : source + "|" + fingerprint;
        }
    }
}
