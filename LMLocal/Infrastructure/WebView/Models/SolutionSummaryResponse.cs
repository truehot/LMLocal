using Newtonsoft.Json;

namespace LMLocal.Infrastructure.WebView.Models
{
    /// <summary>
    /// One solution of a session card: the name the badge shows and the path its tooltip carries.
    /// </summary>
    public class SolutionSummaryResponse
    {
        /// <summary>Name of the solution: the file name without extension, or the folder name for an older entry.</summary>
        [JsonProperty("name")]
        public string Name { get; set; }

        /// <summary>Full path of the solution file, or the folder for an older entry.</summary>
        [JsonProperty("path")]
        public string Path { get; set; }
    }
}
