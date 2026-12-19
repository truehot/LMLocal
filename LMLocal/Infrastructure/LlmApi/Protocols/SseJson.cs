using System;
using LMLocal.Core.Common;
using Newtonsoft.Json.Linq;

namespace LMLocal.Infrastructure.LlmApi.Protocols
{
    /// <summary>Reads the payload of one `data:` line of a server-sent event stream.</summary>
    internal static class SseJson
    {
        private const string DataPrefix = "data:";

        /// <summary>Payload of a data line, where the space after the colon is optional; null for other lines.</summary>
        public static string ReadData(string line)
        {
            return line != null && line.StartsWith(DataPrefix, StringComparison.Ordinal)
                ? line.Substring(DataPrefix.Length).Trim()
                : null;
        }

        /// <summary>True when the line is a data line carrying a JSON object; false for other lines, empty data and broken JSON.</summary>
        public static bool TryRead(string line, out JObject json)
        {
            json = null;

            var dataJson = ReadData(line);
            if (string.IsNullOrEmpty(dataJson))
                return false;

            try
            {
                json = dataJson.ParseJson() as JObject;
                return json != null;
            }
            catch
            {
                return false;
            }
        }
    }
}
