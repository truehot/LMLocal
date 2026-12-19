using LMLocal.Infrastructure.LlmApi.Converter;
using Newtonsoft.Json;

namespace LMLocal.Infrastructure.LlmApi.Protocols.ChatCompletions
{
    /// <summary>Function part of a Chat Completions tool definition.</summary>
    public class FunctionDefinition
    {
        [JsonProperty("name")]
        public string Name { get; set; }

        [JsonProperty("description", NullValueHandling = NullValueHandling.Ignore)]
        public string Description { get; set; }

        [JsonProperty("parameters", NullValueHandling = NullValueHandling.Ignore)]
        public FunctionParameters Parameters { get; set; }
    }

    /// <summary>OpenAI Chat Completions API tool definition format: a function wrapped with its type.</summary>
    public class OpenAiToolDefinition
    {
        [JsonProperty("type")] public string Type { get; set; } = "function";
        [JsonProperty("function")] public FunctionDefinition Function { get; set; }
    }
}
