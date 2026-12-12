using System.Collections.Generic;
using Newtonsoft.Json;

namespace LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Scripting
{
    // The extension does not load LMLocal.ScriptHost.exe, so the protocol messages are mirrored here;
    // ScriptHostProtocolTests compares the JSON names with LMLocal.ScriptHost.Protocol.

    /// <summary>First line sent to the script host: the compiled script and its arguments.</summary>
    internal sealed class ScriptStartMessage
    {
        [JsonProperty("assembly")]
        public string Assembly { get; set; }

        [JsonProperty("pdb")]
        public string Pdb { get; set; }

        [JsonProperty("args")]
        public List<string> Args { get; set; }
    }

    /// <summary>A call of the script API that the host forwards to the broker.</summary>
    internal sealed class ScriptCallMessage
    {
        [JsonProperty("call")]
        public string Call { get; set; }

        [JsonProperty("id")]
        public int Id { get; set; }

        [JsonProperty("args")]
        public List<string> Arguments { get; set; }
    }

    /// <summary>The broker's answer to one call.</summary>
    internal sealed class ScriptReplyMessage
    {
        [JsonProperty("id")]
        public int Id { get; set; }

        [JsonProperty("ok")]
        public bool Ok { get; set; }

        [JsonProperty("error", NullValueHandling = NullValueHandling.Ignore)]
        public string Error { get; set; }

        [JsonProperty("value", NullValueHandling = NullValueHandling.Ignore)]
        public string Value { get; set; }

        [JsonProperty("found", NullValueHandling = NullValueHandling.Ignore)]
        public bool? Found { get; set; }

        [JsonProperty("size", NullValueHandling = NullValueHandling.Ignore)]
        public long? Size { get; set; }

        [JsonProperty("modified_utc", NullValueHandling = NullValueHandling.Ignore)]
        public string ModifiedUtc { get; set; }

        [JsonProperty("lines", NullValueHandling = NullValueHandling.Ignore)]
        public List<string> Lines { get; set; }

        [JsonProperty("eof", NullValueHandling = NullValueHandling.Ignore)]
        public bool? EndOfStream { get; set; }

        [JsonProperty("entries", NullValueHandling = NullValueHandling.Ignore)]
        public List<ScriptFileEntryMessage> Entries { get; set; }

        internal static ScriptReplyMessage Failure(int id, string error)
        {
            return new ScriptReplyMessage { Id = id, Ok = false, Error = error };
        }
    }

    internal sealed class ScriptFileEntryMessage
    {
        [JsonProperty("path")]
        public string Path { get; set; }

        [JsonProperty("size")]
        public long Size { get; set; }

        [JsonProperty("modified_utc")]
        public string ModifiedUtc { get; set; }
    }

    /// <summary>Last line of the script host: the captured output and the unhandled exception, if any.</summary>
    internal sealed class ScriptCompletionMessage
    {
        [JsonProperty("done")]
        public bool Done { get; set; }

        [JsonProperty("output")]
        public string Output { get; set; }

        [JsonProperty("output_truncated")]
        public bool OutputTruncated { get; set; }

        [JsonProperty("error")]
        public ScriptErrorMessage Error { get; set; }
    }

    internal sealed class ScriptErrorMessage
    {
        [JsonProperty("type")]
        public string Type { get; set; }

        [JsonProperty("message")]
        public string Message { get; set; }

        [JsonProperty("line", NullValueHandling = NullValueHandling.Ignore)]
        public int? Line { get; set; }
    }
}
