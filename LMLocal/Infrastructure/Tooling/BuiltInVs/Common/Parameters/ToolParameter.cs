using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Parameters
{
    /// <summary>Scalar tool parameter access shared by the built-in tools: JValue unwrapping, exception-free parsing and the reason a value was refused.</summary>
    internal static class ToolParameter
    {
        /// <summary>Value inside a <see cref="JValue"/>, or the value itself when it is not a JValue.</summary>
        public static object Unwrap(object value)
        {
            return value is JValue scalar ? scalar.Value : value;
        }

        /// <summary>A JArray or a CLR list; a string, a JValue, a JObject and a dictionary are IEnumerable but not arrays.</summary>
        public static bool IsArray(object value)
        {
            return value is JArray || (value is IEnumerable && !(value is string) && !(value is JToken) && !(value is IDictionary) && !(value is IDictionary<string, object>));
        }

        /// <summary>True for null, a JValue null and an undefined JValue.</summary>
        public static bool IsMissing(object value)
        {
            return Unwrap(value) == null;
        }

        /// <summary>Reads an <see cref="int"/> from an int, a long within Int32 range or a string parsed as an integer; false with 0 for any other value.</summary>
        public static bool TryParseInt(object value, out int result)
        {
            result = 0;
            object unwrapped = Unwrap(value);

            if (unwrapped is int given)
            {
                result = given;
                return true;
            }

            if (unwrapped is long wide)
            {
                if (wide < int.MinValue || wide > int.MaxValue)
                    return false;

                result = (int)wide;
                return true;
            }

            if (unwrapped is string text)
                return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out result);

            return false;
        }

        /// <summary>Reads a bool from a bool or a string that <see cref="bool.TryParse"/> accepts; false with false for any other value.</summary>
        public static bool TryParseBool(object value, out bool result)
        {
            result = false;
            object unwrapped = Unwrap(value);

            if (unwrapped is bool given)
            {
                result = given;
                return true;
            }

            return unwrapped is string text && bool.TryParse(text, out result);
        }

        /// <summary>Reads a string value as sent, keeping spaces, line breaks and the empty string; false with null for any other type.</summary>
        public static bool TryParseString(object value, out string result)
        {
            result = Unwrap(value) as string;
            return result != null;
        }

        /// <summary>Reads an int and checks it against the inclusive bounds; on <see cref="ParameterStatus.OutOfRange"/> the parsed number stays in <paramref name="result"/>.</summary>
        public static ParameterStatus ReadInt(IDictionary<string, object> parameters, string name, out int result, int min = int.MinValue, int max = int.MaxValue)
        {
            if (min > max)
                throw new ArgumentOutOfRangeException(nameof(min), $"The lower bound {min} is greater than the upper bound {max}.");

            result = 0;
            if (!TryGetValue(parameters, name, out object value))
                return ParameterStatus.Missing;

            if (!TryParseInt(value, out result))
            {
                result = 0;
                return ParameterStatus.InvalidType;
            }

            return result < min || result > max ? ParameterStatus.OutOfRange : ParameterStatus.Valid;
        }

        /// <summary>Reads a bool parameter and reports whether it is missing, of the wrong type or valid.</summary>
        public static ParameterStatus ReadBool(IDictionary<string, object> parameters, string name, out bool result)
        {
            result = false;
            if (!TryGetValue(parameters, name, out object value))
                return ParameterStatus.Missing;

            if (!TryParseBool(value, out result))
            {
                result = false;
                return ParameterStatus.InvalidType;
            }

            return ParameterStatus.Valid;
        }

        /// <summary>Reads a string parameter and reports whether it is missing, of the wrong type or valid.</summary>
        public static ParameterStatus ReadString(IDictionary<string, object> parameters, string name, out string result)
        {
            result = null;
            if (!TryGetValue(parameters, name, out object value))
                return ParameterStatus.Missing;

            if (!TryParseString(value, out result))
            {
                result = null;
                return ParameterStatus.InvalidType;
            }

            return ParameterStatus.Valid;
        }

        /// <summary>Reads an int limited to the inclusive bounds; a value outside them is clamped, an absent or unparsable value keeps <paramref name="defaultValue"/> unchanged.</summary>
        public static int GetClampedInt(IDictionary<string, object> parameters, string name, int defaultValue, int min, int max)
        {
            ParameterStatus status = ReadInt(parameters, name, out int value, min, max);
            if (status == ParameterStatus.Valid)
                return value;

            if (status == ParameterStatus.OutOfRange)
                return value < min ? min : max;

            return defaultValue;
        }

        /// <summary>A JSON array in a parameter as JArray.Parse reads it, except that a string shaped like a date stays a string.</summary>
        public static JArray ParseJsonArray(string text)
        {
            using (var reader = new JsonTextReader(new StringReader(text)) { DateParseHandling = DateParseHandling.None })
            {
                JArray array = JArray.Load(reader);
                while (reader.Read())
                {
                    if (reader.TokenType != JsonToken.Comment)
                        throw new JsonReaderException("Additional text found in JSON string after parsing content.");
                }

                return array;
            }
        }

        /// <summary>One dictionary lookup for a parameter that is present and not missing; a null or empty name is missing without a lookup.</summary>
        private static bool TryGetValue(IDictionary<string, object> parameters, string name, out object value)
        {
            value = null;
            if (parameters == null || string.IsNullOrEmpty(name))
                return false;

            if (!parameters.TryGetValue(name, out object raw) || IsMissing(raw))
                return false;

            value = Unwrap(raw);
            return true;
        }
    }
}
