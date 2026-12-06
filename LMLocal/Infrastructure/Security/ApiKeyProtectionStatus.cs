using System.Collections.Generic;

namespace LMLocal.Infrastructure.Security
{
    /// <summary>Current API key storage mode and the state of every file that holds API keys.</summary>
    public class ApiKeyProtectionStatus
    {
        /// <summary>When true, the keys are stored encrypted with Windows DPAPI.</summary>
        public bool Protected { get; set; }

        /// <summary>Why the mode cannot be read; null when the mode is known.</summary>
        public string Error { get; set; }

        /// <summary>Files that hold API keys, settings.json first.</summary>
        public List<ApiKeyProtectionFileStatus> Files { get; set; } = new List<ApiKeyProtectionFileStatus>();
    }

    /// <summary>State of one configuration file with API keys.</summary>
    public class ApiKeyProtectionFileStatus
    {
        /// <summary>File name without the folder, for the dialog.</summary>
        public string FileName { get; set; }

        /// <summary>False when the file exists but cannot be read.</summary>
        public bool Readable { get; set; } = true;

        /// <summary>True when the file exists but is not valid JSON, so its keys cannot be converted.</summary>
        public bool InvalidJson { get; set; }

        /// <summary>Number of key values that are not stored in the selected mode.</summary>
        public int MismatchedKeys { get; set; }

        /// <summary>Number of encrypted key values that cannot be decrypted on this computer.</summary>
        public int UnreadableKeys { get; set; }
    }

    /// <summary>Outcome of switching the API key storage mode.</summary>
    public class ApiKeyProtectionResult
    {
        /// <summary>False when the mode could not be switched.</summary>
        public bool Success { get; set; }

        /// <summary>What could not be done; null on success.</summary>
        public string Error { get; set; }

        /// <summary>State after the attempt.</summary>
        public ApiKeyProtectionStatus Status { get; set; }
    }
}
