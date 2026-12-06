namespace LMLocal.Core.Models
{
    /// <summary>
    /// Outcome of importing the hourly chat logs of an earlier version into session files.
    /// </summary>
    public sealed class ChatHistoryImportResult
    {
        /// <summary>Number of session files written by the import.</summary>
        public int Imported { get; set; }

        /// <summary>True when there was nothing left to import.</summary>
        public bool NothingToImport { get; set; }

        /// <summary>Text of the failure, or null when the import finished.</summary>
        public string Error { get; set; }

        /// <summary>True when some hourly log files could not be moved to <c>ChatHistory_Old</c> and wait for the next import.</summary>
        public bool OldLogsLeft { get; set; }

        /// <summary>Result of an import that found nothing left to do.</summary>
        public static ChatHistoryImportResult Nothing()
        {
            return new ChatHistoryImportResult { NothingToImport = true };
        }

        /// <summary>Result of an import that wrote <paramref name="imported"/> session files; <paramref name="oldLogsLeft"/> when some hourly files were not moved.</summary>
        public static ChatHistoryImportResult Done(int imported, bool oldLogsLeft = false)
        {
            return new ChatHistoryImportResult { Imported = imported, OldLogsLeft = oldLogsLeft };
        }

        /// <summary>Result of a failed import.</summary>
        public static ChatHistoryImportResult Failed(string error)
        {
            return new ChatHistoryImportResult { Error = error };
        }
    }
}
