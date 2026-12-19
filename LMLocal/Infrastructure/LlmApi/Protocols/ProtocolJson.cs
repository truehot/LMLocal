using Newtonsoft.Json.Linq;

namespace LMLocal.Infrastructure.LlmApi.Protocols
{
    /// <summary>Reads values of provider answers that the protocols share.</summary>
    internal static class ProtocolJson
    {
        /// <summary>Integer value of a token, also when it comes as text; null when the token is missing or holds no integer.</summary>
        public static int? ReadInt(JToken token)
        {
            if (token == null || token.Type == JTokenType.Null)
                return null;

            if (token.Type == JTokenType.Integer)
                return token.Value<int>();

            return int.TryParse(token.ToString(), out int value) ? value : (int?)null;
        }
    }
}
