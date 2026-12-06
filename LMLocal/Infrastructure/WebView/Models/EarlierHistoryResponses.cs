using Newtonsoft.Json;

namespace LMLocal.Infrastructure.WebView.Models
{
    /// <summary>
    /// Response for GetEarlierHistoryStateAsync: whether the hourly logs of an earlier version wait to be imported.
    /// </summary>
    public class EarlierHistoryStateResponse
    {
        /// <summary>True while the history folder holds hourly log files or the marker of an import that did not finish.</summary>
        [JsonProperty("pending")]
        public bool Pending { get; set; }
    }

    /// <summary>
    /// Response for ImportEarlierHistoryAsync: the number of imported conversations, the "nothing left" flag and the text of a failure.
    /// The callback helper of the frontend owns a top-level success field, so a failure is told by the error text alone.
    /// </summary>
    public class EarlierHistoryImportResponse
    {
        /// <summary>Number of session files written by the import.</summary>
        [JsonProperty("imported")]
        public int Imported { get; set; }

        /// <summary>True when nothing was left to import.</summary>
        [JsonProperty("nothingToImport")]
        public bool NothingToImport { get; set; }

        /// <summary>True when some old log files could not be moved to ChatHistory_Old and wait for the next import.</summary>
        [JsonProperty("oldLogsLeft")]
        public bool OldLogsLeft { get; set; }

        /// <summary>Text of the failure, or null.</summary>
        [JsonProperty("error", NullValueHandling = NullValueHandling.Ignore)]
        public string Error { get; set; }
    }
}
