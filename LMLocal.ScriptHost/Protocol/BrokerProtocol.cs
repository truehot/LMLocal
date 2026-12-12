using System.Collections.Generic;
using Newtonsoft.Json;

namespace LMLocal.ScriptHost.Protocol
{
    /// <summary>
    /// First and only request on stdin: the compiled script image and the arguments of the run.
    /// </summary>
    public sealed class ScriptStartRequest
    {
        [JsonProperty("assembly")]
        public string Assembly { get; set; }

        [JsonProperty("pdb")]
        public string Pdb { get; set; }

        [JsonProperty("args")]
        public List<string> Args { get; set; }

        public string[] ToArgumentArray()
        {
            return Args == null ? new string[0] : Args.ToArray();
        }
    }

    /// <summary>
    /// One API request written by the script process on stdout.
    /// </summary>
    public sealed class BrokerCall
    {
        [JsonProperty("call")]
        public string Call { get; set; }

        [JsonProperty("id")]
        public int Id { get; set; }

        [JsonProperty("args")]
        public List<string> Arguments { get; set; }
    }

    /// <summary>
    /// The host's answer to one <see cref="BrokerCall"/>.
    /// </summary>
    public sealed class BrokerReply
    {
        [JsonProperty("id")]
        public int Id { get; set; }

        [JsonProperty("ok")]
        public bool Ok { get; set; }

        [JsonProperty("error")]
        public string Error { get; set; }

        [JsonProperty("value")]
        public string Value { get; set; }

        [JsonProperty("found")]
        public bool? Found { get; set; }

        [JsonProperty("size")]
        public long? Size { get; set; }

        [JsonProperty("modified_utc")]
        public string ModifiedUtc { get; set; }

        [JsonProperty("lines")]
        public List<string> Lines { get; set; }

        [JsonProperty("eof")]
        public bool? EndOfStream { get; set; }

        [JsonProperty("entries")]
        public List<BrokerFileEntry> Entries { get; set; }
    }

    /// <summary>
    /// One file of a listing: path, size and last write time, all as the host read them.
    /// </summary>
    public sealed class BrokerFileEntry
    {
        [JsonProperty("path")]
        public string Path { get; set; }

        [JsonProperty("size")]
        public long Size { get; set; }

        [JsonProperty("modified_utc")]
        public string ModifiedUtc { get; set; }
    }

    /// <summary>
    /// Last message on stdout: the captured output and the unhandled exception of the script, if any.
    /// </summary>
    public sealed class ScriptCompletion
    {
        [JsonProperty("done")]
        public bool Done { get; set; }

        [JsonProperty("output")]
        public string Output { get; set; }

        [JsonProperty("output_truncated")]
        public bool OutputTruncated { get; set; }

        [JsonProperty("error")]
        public ScriptError Error { get; set; }
    }

    /// <summary>
    /// Unhandled exception of the script: its type, message and the line of the script it was thrown from.
    /// </summary>
    public sealed class ScriptError
    {
        /// <summary>File name the host gives the script tree, which is what a stack frame names.</summary>
        private const string ScriptFileName = "script.cs";

        [JsonProperty("type")]
        public string Type { get; set; }

        [JsonProperty("message")]
        public string Message { get; set; }

        [JsonProperty("line")]
        public int? Line { get; set; }

        /// <summary>
        /// Builds the payload for an exception thrown by the script, taking the innermost exception and its script line from the stack trace.
        /// </summary>
        public static ScriptError FromException(System.Exception exception)
        {
            if (exception == null)
                return null;

            System.Exception innermost = exception;
            while (innermost.InnerException != null)
                innermost = innermost.InnerException;

            return new ScriptError
            {
                Type = innermost.GetType().Name,
                Message = innermost.Message,
                Line = FindScriptLine(innermost.StackTrace)
            };
        }

        /// <summary>
        /// Line of the first stack frame that belongs to the script file: frames of the runtime and of the host have no script
        /// line, and a frame names the file as <c>in script.cs:line 12</c>.
        /// </summary>
        private static int? FindScriptLine(string stackTrace)
        {
            if (string.IsNullOrEmpty(stackTrace))
                return null;

            int? fallback = null;

            foreach (string line in stackTrace.Split('\n'))
            {
                int lineIndex = line.IndexOf(":line ", System.StringComparison.Ordinal);
                if (lineIndex < 0)
                    continue;

                string digits = line.Substring(lineIndex + ":line ".Length).Trim();

                int number;
                if (!int.TryParse(digits, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out number))
                    continue;

                if (line.IndexOf(ScriptFileName + ":line ", System.StringComparison.Ordinal) >= 0)
                    return number;

                if (fallback == null)
                    fallback = number;
            }

            return fallback;
        }
    }
}
