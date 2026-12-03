using System;
using System.Collections.Generic;
using System.Linq;
using LMLocal.Core.Models;

namespace LMLocal.Infrastructure.LlmApi
{
    /// <summary>
    /// Turns the HTTP headers a user typed into a provider profile into the header pairs of a request.
    /// </summary>
    internal static class ProviderHeadersBuilder
    {
        /// <summary>
        /// Placeholder that a header value can contain to receive the ID of the current chat.
        /// </summary>
        public const string ChatIdPlaceholder = "{chat_id}";

        /// <summary>
        /// Header names the extension sets itself, so a profile cannot override them.
        /// </summary>
        private static readonly HashSet<string> ReservedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Authorization",
            "Content-Type",
            "Content-Length",
            "Host",
            "User-Agent"
        };

        /// <summary>
        /// Returns the header pairs to add to a request: empty and reserved names are skipped and the chat placeholder is replaced.
        /// </summary>
        public static List<KeyValuePair<string, string>> Build(IReadOnlyDictionary<string, string> headers, Guid? chatId)
        {
            var result = new List<KeyValuePair<string, string>>();
            if (headers == null)
                return result;

            foreach (var header in headers)
            {
                string name = header.Key?.Trim();
                if (string.IsNullOrEmpty(name) || ReservedNames.Contains(name) || HasLineBreak(name) || HasLineBreak(header.Value))
                    continue;

                result.Add(new KeyValuePair<string, string>(name, ExpandChatId(header.Value, chatId)));
            }

            return result;
        }

        /// <summary>
        /// A name or value with a line break cannot be sent and could be used to inject another header.
        /// </summary>
        private static bool HasLineBreak(string value)
        {
            return !string.IsNullOrEmpty(value) && (value.IndexOf('\r') >= 0 || value.IndexOf('\n') >= 0);
        }

        /// <summary>
        /// Finds the profile of the main chat: by its ID while the settings still know it, otherwise by provider type, base URL and API key.
        /// </summary>
        public static CustomProvider FindActiveProvider(ProvidersConfigFile config, AppSettings settings)
        {
            if (config == null || settings == null)
                return null;

            if (settings.ProviderId.HasValue)
            {
                var byId = AllProviders(config).FirstOrDefault(p =>
                    p.Id == settings.ProviderId.Value
                    && (string.IsNullOrEmpty(settings.Provider)
                        || string.Equals(p.ProviderType, settings.Provider, StringComparison.OrdinalIgnoreCase)));

                if (byId != null)
                    return byId;
            }

            return FindProvider(config, settings.Provider, settings.LmStudioBaseUrl, settings.ApiKey);
        }

        /// <summary>
        /// Finds the profile that describes a connection: same provider type and base URL, and the same API key when the profile has one.
        /// </summary>
        public static CustomProvider FindProvider(ProvidersConfigFile config, string providerType, string baseUrl, string apiKey)
        {
            if (config == null)
                return null;

            return AllProviders(config).FirstOrDefault(p =>
                string.Equals(p.ProviderType, providerType, StringComparison.OrdinalIgnoreCase)
                && Serves(p, baseUrl, apiKey));
        }

        /// <summary>
        /// Finds the profile for a request to an explicit URL: the main chat profile when it serves that URL, otherwise any profile with that base URL and API key.
        /// </summary>
        public static CustomProvider FindConnectionProvider(ProvidersConfigFile config, AppSettings settings, string baseUrl, string apiKey)
        {
            if (config == null)
                return null;

            var active = FindActiveProvider(config, settings);
            if (active != null && Serves(active, baseUrl, apiKey))
                return active;

            return AllProviders(config).FirstOrDefault(p => Serves(p, baseUrl, apiKey));
        }

        /// <summary>
        /// Same base URL, and the same API key when the profile has one.
        /// </summary>
        private static bool Serves(CustomProvider provider, string baseUrl, string apiKey)
        {
            string url = (baseUrl ?? string.Empty).TrimEnd('/');

            if (!string.Equals((provider.CustomBaseUrl ?? string.Empty).TrimEnd('/'), url, StringComparison.OrdinalIgnoreCase))
                return false;

            return string.IsNullOrEmpty(provider.CustomApiKey) || string.Equals(provider.CustomApiKey, apiKey, StringComparison.Ordinal);
        }

        private static IEnumerable<CustomProvider> AllProviders(ProvidersConfigFile config)
        {
            var defaults = config.DefaultProviders ?? Enumerable.Empty<CustomProvider>();
            var providers = config.Providers ?? Enumerable.Empty<CustomProvider>();
            return defaults.Concat(providers).Where(p => p != null);
        }

        private static string ExpandChatId(string value, Guid? chatId)
        {
            if (string.IsNullOrEmpty(value) || value.IndexOf(ChatIdPlaceholder, StringComparison.Ordinal) < 0)
                return value ?? string.Empty;

            return value.Replace(ChatIdPlaceholder, chatId.HasValue ? chatId.Value.ToString() : string.Empty);
        }
    }
}
