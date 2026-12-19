using System.Collections.Generic;
using LMLocal.Core.Models;

namespace LMLocal.Infrastructure.LlmApi.Converter
{
    /// <summary>Converts the parameters of an internal tool definition to the JSON Schema every protocol sends.</summary>
    internal static class ToolDefinitionConverter
    {
        /// <summary>Builds the parameter schema of one tool; an empty object schema when the tool declares no parameters.</summary>
        public static FunctionParameters ConvertParameters(ToolParameters internalParams)
        {
            if (internalParams == null)
            {
                return new FunctionParameters
                {
                    Type = "object",
                    Properties = new Dictionary<string, object>(),
                    Required = new List<string>()
                };
            }

            return new FunctionParameters
            {
                Type = internalParams.Type ?? "object",
                Properties = ConvertProperties(internalParams.Properties),
                Required = internalParams.Required
            };
        }

        private static Dictionary<string, object> ConvertProperties(Dictionary<string, ToolDetails> internalProperties)
        {
            if (internalProperties == null || internalProperties.Count == 0)
                return new Dictionary<string, object>();

            var result = new Dictionary<string, object>();

            foreach (var kvp in internalProperties)
                result[kvp.Key] = ConvertToolDetails(kvp.Value);

            return result;
        }

        private static object ConvertToolDetails(ToolDetails detail)
        {
            var obj = new Dictionary<string, object>
            {
                { "type", detail.Type },
            };

            if (detail.Description != null)
                obj["description"] = detail.Description;

            if (detail.Items != null)
                obj["items"] = ConvertToolDetails(detail.Items);

            if (detail.Properties != null && detail.Properties.Count > 0)
                obj["properties"] = ConvertProperties(detail.Properties);

            if (detail.Required != null && detail.Required.Count > 0)
                obj["required"] = detail.Required;

            return obj;
        }
    }
}
