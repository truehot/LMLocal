using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Parameters;
using Newtonsoft.Json.Linq;

namespace LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Git.Operations
{
    /// <summary>
    /// Typed parameter access. The runtime hands tools values produced by JObject.ToObject, so JValue/JArray
    /// must be accepted alongside plain CLR values.
    /// </summary>
    internal static class GitParams
    {
        public static string GetString(Dictionary<string, object> parameters, string name)
        {
            object value = ToolParameter.Unwrap(Get(parameters, name));
            if (value == null)
                return null;

            string text = Convert.ToString(value, CultureInfo.InvariantCulture);
            return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
        }

        /// <summary>
        /// A search/filter value passed to git as is: spaces are kept (-S " var " differs from -S "var"); NUL is rejected
        /// because it ends the CreateProcess command line and silently drops every later argument.
        /// </summary>
        public static string GetSearchText(Dictionary<string, object> parameters, string name, out string error)
        {
            error = null;
            object value = ToolParameter.Unwrap(Get(parameters, name));
            if (value == null)
                return null;

            string text = Convert.ToString(value, CultureInfo.InvariantCulture);
            if (string.IsNullOrEmpty(text))
                return null;

            if (text.IndexOf('\0') >= 0)
            {
                error = $"Parameter '{name}' must not contain a NUL character.";
                return null;
            }

            return text;
        }

        public static bool GetBool(Dictionary<string, object> parameters, string name, bool defaultValue, out string error)
        {
            error = null;
            object value = Get(parameters, name);
            if (ToolParameter.IsMissing(value))
                return defaultValue;

            if (value is bool flag)
                return flag;

            if (value is JValue jBool && jBool.Type == JTokenType.Boolean)
                return (bool)jBool.Value;

            string text = Convert.ToString(value, CultureInfo.InvariantCulture);
            if (string.Equals(text, "true", StringComparison.OrdinalIgnoreCase)) return true;
            if (string.Equals(text, "false", StringComparison.OrdinalIgnoreCase)) return false;

            error = $"Parameter '{name}' must be a boolean (true or false).";
            return defaultValue;
        }

        public static int GetInt(Dictionary<string, object> parameters, string name, int defaultValue, int min, int max, out string error)
        {
            error = null;
            ParameterStatus status = ToolParameter.ReadInt(parameters, name, out int parsed, min, max);
            if (status == ParameterStatus.Missing)
                return defaultValue;
            if (status == ParameterStatus.InvalidType)
            {
                error = $"Parameter '{name}' must be an integer.";
                return defaultValue;
            }
            if (status == ParameterStatus.OutOfRange)
            {
                error = $"Parameter '{name}' must be between {min} and {max}.";
                return defaultValue;
            }

            return parsed;
        }

        public static string GetEnum(Dictionary<string, object> parameters, string name, string defaultValue, string[] allowed, out string error)
        {
            error = null;
            string value = GetString(parameters, name);
            if (value == null)
                return defaultValue;

            foreach (string candidate in allowed)
            {
                if (string.Equals(value, candidate, StringComparison.OrdinalIgnoreCase))
                    return candidate;
            }

            error = $"Parameter '{name}' must be one of: {string.Join(", ", allowed)}.";
            return defaultValue;
        }

        /// <summary>Trimmed non-blank strings of an array, nulls skipped; <paramref name="scalarsAsText"/> also takes numbers and booleans as their text.</summary>
        public static List<string> GetStringArray(Dictionary<string, object> parameters, string name, out string error, bool scalarsAsText = false)
        {
            error = null;
            object value = Get(parameters, name);
            if (ToolParameter.IsMissing(value))
                return new List<string>();

            if (ToolParameter.Unwrap(value) is string)
            {
                error = $"Parameter '{name}' must be an array of strings, not a single string.";
                return new List<string>();
            }

            if (!ToolParameter.IsArray(value))
            {
                error = $"Parameter '{name}' must be an array of strings.";
                return new List<string>();
            }

            var result = new List<string>();
            int index = 0;
            foreach (object item in (IEnumerable)value)
            {
                index++;
                if (ToolParameter.IsMissing(item))
                    continue;

                object element = ToolParameter.Unwrap(item);
                string text = element as string;
                if (text == null)
                {
                    if (!scalarsAsText || element is IEnumerable)
                    {
                        error = $"Item {index} of '{name}' must be a string.";
                        return new List<string>();
                    }

                    text = Convert.ToString(element, CultureInfo.InvariantCulture);
                }

                if (!string.IsNullOrWhiteSpace(text))
                    result.Add(text.Trim());
            }

            return result;
        }

        private static object Get(Dictionary<string, object> parameters, string name)
        {
            object value;
            return parameters != null && parameters.TryGetValue(name, out value) ? value : null;
        }
    }
}
