using System.Collections.Generic;
using Newtonsoft.Json;

namespace LMLocal.Infrastructure.Tooling.BuiltInVs.Common
{
    /// <summary>
    /// Response of a tool call that processed several files: one entry per file, in request order.
    /// </summary>
    public class FileBatchResponse<T>
    {
        /// <summary>
        /// False only when no file could be processed; per-file outcomes are in <see cref="Files"/>.
        /// </summary>
        [JsonProperty("success")]
        public bool Success { get; set; }

        [JsonProperty("error_message", NullValueHandling = NullValueHandling.Ignore)]
        public string ErrorMessage { get; set; }

        /// <summary>One note for the whole call (not repeated per file).</summary>
        [JsonProperty("warning", NullValueHandling = NullValueHandling.Ignore)]
        public string Warning { get; set; }

        [JsonProperty("total_files")]
        public int TotalFiles { get; set; }

        [JsonProperty("succeeded")]
        public int Succeeded { get; set; }

        [JsonProperty("files")]
        public List<T> Files { get; set; } = new List<T>();
    }
}
