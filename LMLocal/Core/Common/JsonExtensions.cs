using System.IO;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;
using Newtonsoft.Json.Linq;

namespace LMLocal.Core.Common
{
    internal static class JsonExtensions
    {
        private static readonly JsonSerializerSettings DefaultSettings = new JsonSerializerSettings
        {
        };

        private static readonly JsonSerializerSettings IndentedSettings = new JsonSerializerSettings
        {
            Formatting = Formatting.Indented,

        };

        private static readonly JsonSerializerSettings IndentedSettingsWithEnumValues = new JsonSerializerSettings
        {
            Formatting = Formatting.Indented,
            Converters = new JsonConverter[] { new StringEnumConverter() }
        };

        internal static string ToJson(this object obj)
        {
            return JsonConvert.SerializeObject(obj, DefaultSettings);
        }

        internal static string ToJsonIndented(this object obj)
        {
            return JsonConvert.SerializeObject(obj, IndentedSettings);
        }

        internal static string ToJsonIndentedWithEnumValues(this object obj)
        {
            return JsonConvert.SerializeObject(obj, IndentedSettingsWithEnumValues);
        }

        internal static T FromJson<T>(this string json)
        {
            return JsonConvert.DeserializeObject<T>(json, DefaultSettings);
        }

        /// <summary>Parses JSON like JToken.Parse, except that a string shaped like a date stays the same string.</summary>
        internal static JToken ParseJson(this string json)
        {
            using (var reader = new JsonTextReader(new StringReader(json)) { DateParseHandling = DateParseHandling.None })
            {
                var token = JToken.Load(reader);

                // Reading on makes the reader throw on text after the JSON value.
                while (reader.Read())
                {
                }

                return token;
            }
        }
    }
}
