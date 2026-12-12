using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace LMLocal.ScriptHost.Api
{
    /// <summary>
    /// JSON reading of the script: a bounded-depth parser whose dates stay strings, so a log file is compared as text.
    /// </summary>
    public static class Json
    {
        /// <summary>Deepest nesting the parser accepts; deeper input is an error instead of a stack overflow.</summary>
        public const int MaxDepth = 64;

        /// <summary>Parses one JSON value; dates are kept as strings.</summary>
        public static JToken Parse(string text)
        {
            if (text == null)
                throw new ArgumentNullException(nameof(text));

            using (var reader = new StringReader(text))
            using (var json = CreateReader(reader))
            {
                JToken token = JToken.ReadFrom(json);

                if (json.Read() && json.TokenType != JsonToken.Comment)
                    throw new JsonReaderException("Unexpected content after the JSON value.");

                return token;
            }
        }

        /// <summary>
        /// Parses a JSON Lines text: one value per line, blank lines skipped, and a broken line is reported with its line number.
        /// </summary>
        public static List<JToken> ParseLines(string text)
        {
            var result = new List<JToken>();

            if (string.IsNullOrEmpty(text))
                return result;

            string[] lines = text.Split(new[] { "\r\n", "\n", "\r" }, StringSplitOptions.None);

            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i];
                if (string.IsNullOrWhiteSpace(line))
                    continue;

                try
                {
                    result.Add(Parse(line));
                }
                catch (JsonException ex)
                {
                    throw new JsonReaderException("Line " + (i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture) + ": " + ex.Message, ex);
                }
            }

            return result;
        }

        private static JsonTextReader CreateReader(TextReader reader)
        {
            return new JsonTextReader(reader)
            {
                MaxDepth = MaxDepth,
                DateParseHandling = DateParseHandling.None,
                FloatParseHandling = FloatParseHandling.Double
            };
        }
    }
}
