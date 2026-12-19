using System.Collections.Generic;
using System.Linq;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.LlmApi.Converter;

namespace LMLocal.Infrastructure.LlmApi.Protocols.ChatCompletions
{
    /// <summary>Wraps internal tool definitions in the Chat Completions tool shape; the parameter schema comes from the shared converter.</summary>
    internal static class ChatCompletionsTools
    {
        /// <summary>Converts a list of internal tool definitions to Chat Completions tool definitions; an empty list for no tools.</summary>
        public static List<OpenAiToolDefinition> ConvertToOpenAiFormat(IReadOnlyList<ToolDefinition> internalTools)
        {
            if (internalTools == null || internalTools.Count == 0)
                return new List<OpenAiToolDefinition>();

            return internalTools
                .Select(ConvertSingleTool)
                .ToList();
        }

        private static OpenAiToolDefinition ConvertSingleTool(ToolDefinition internalTool)
        {
            return new OpenAiToolDefinition
            {
                Type = "function",
                Function = new FunctionDefinition
                {
                    Name = internalTool.Name,
                    Description = internalTool.Description,
                    Parameters = ToolDefinitionConverter.ConvertParameters(internalTool.Parameters)
                }
            };
        }
    }
}
