using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace LMLocal.Infrastructure.LlmApi
{
    /// <summary>Tool call of a message in the wire shape shared by the chat log and every protocol.</summary>
    public class ToolCall
    {
        [JsonProperty("id")]
        public string Id { get; set; }

        [JsonProperty("type")]
        public string Type { get; set; } = "function";

        [JsonProperty("function")]
        public FunctionCallDetails Function { get; set; }

        /// <summary>Opaque per-call payload returned by the model (Gemini).</summary>
        [JsonProperty("extra_content", NullValueHandling = NullValueHandling.Ignore)]
        public JToken ExtraContent { get; set; }
    }

    /// <summary>Function name and JSON arguments of a tool call.</summary>
    public class FunctionCallDetails
    {
        [JsonProperty("name")]
        public string Name { get; set; }

        /// <summary>Arguments as a JSON string; the client parses them according to the function definition.</summary>
        [JsonProperty("arguments")]
        public string Arguments { get; set; }
    }
}
