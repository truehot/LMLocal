using Newtonsoft.Json;

namespace LMLocal.Infrastructure.WebView.Models
{
    /// <summary>
    /// One item of the solution selection above the session list: the folder key the dialog sends back with its request, the name it shows and the path of its tooltip.
    /// </summary>
    public class SolutionOptionResponse
    {
        /// <summary>Name of the folder that holds the sessions of the solution.</summary>
        [JsonProperty("key")]
        public string Key { get; set; }

        /// <summary>Name the item shows.</summary>
        [JsonProperty("name")]
        public string Name { get; set; }

        /// <summary>Full path of the solution file, or of the folder when no file was recorded.</summary>
        [JsonProperty("path")]
        public string Path { get; set; }
    }
}
