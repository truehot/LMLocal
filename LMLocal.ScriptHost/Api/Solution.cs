using System.Collections.Generic;

namespace LMLocal.ScriptHost.Api
{
    /// <summary>
    /// Files of the open solution: paths are relative to the solution directory and are checked by the host on every call.
    /// </summary>
    public static class Solution
    {
        /// <summary>Full text of a solution file; fails when the file is larger than the configured per-file limit.</summary>
        public static string ReadAllText(string path) => BrokerFileReader.ReadAllText("solution", path);

        /// <summary>All lines of a solution file.</summary>
        public static string[] ReadAllLines(string path) => BrokerFileReader.ReadAllLines("solution", path);

        /// <summary>Lines of a solution file, requested from the host page by page while the loop runs.</summary>
        public static IEnumerable<string> ReadLines(string path) => BrokerFileReader.ReadLines("solution", path);

        /// <summary>First lines of a solution file; the host reads no more than <paramref name="count"/> lines.</summary>
        public static IEnumerable<string> ReadLines(string path, int count) => BrokerFileReader.ReadLines("solution", path, count);

        /// <summary>Last lines of a solution file; the host reads the file from its end.</summary>
        public static string[] ReadTailLines(string path, int count) => BrokerFileReader.ReadTailLines("solution", path, count);

        /// <summary>True when the solution contains the file.</summary>
        public static bool Exists(string path) => BrokerFileReader.Exists("solution", path);

        /// <summary>Size and last write time of a solution file.</summary>
        public static FileEntry GetInfo(string path) => BrokerFileReader.GetInfo("solution", path);

        /// <summary>Files of the solution matching a glob, newest first; service folders such as bin and obj are skipped.</summary>
        public static FileEntry[] FindFiles(string glob) => BrokerFileReader.FindFiles("solution", glob);
    }

    /// <summary>
    /// Read-only folders of the settings, addressed as <c>"alias:relative-path"</c> (for example <c>chathistory:no-solution/202612/&lt;session id&gt;.jsonl</c>).
    /// </summary>
    public static class Files
    {
        /// <summary>Full text of a file of a configured read-only folder.</summary>
        public static string ReadAllText(string path) => BrokerFileReader.ReadAllText("files", path);

        /// <summary>All lines of a file of a configured read-only folder.</summary>
        public static string[] ReadAllLines(string path) => BrokerFileReader.ReadAllLines("files", path);

        /// <summary>Lines of a file of a configured read-only folder, requested page by page.</summary>
        public static IEnumerable<string> ReadLines(string path) => BrokerFileReader.ReadLines("files", path);

        /// <summary>First lines of a file of a configured read-only folder; the host reads no more than <paramref name="count"/> lines.</summary>
        public static IEnumerable<string> ReadLines(string path, int count) => BrokerFileReader.ReadLines("files", path, count);

        /// <summary>Last lines of a file of a configured read-only folder.</summary>
        public static string[] ReadTailLines(string path, int count) => BrokerFileReader.ReadTailLines("files", path, count);

        /// <summary>True when the configured read-only folder contains the file.</summary>
        public static bool Exists(string path) => BrokerFileReader.Exists("files", path);

        /// <summary>Size and last write time of a file of a configured read-only folder.</summary>
        public static FileEntry GetInfo(string path) => BrokerFileReader.GetInfo("files", path);

        /// <summary>Files of a configured read-only folder matching a glob, newest first.</summary>
        public static FileEntry[] FindFiles(string glob) => BrokerFileReader.FindFiles("files", glob);
    }

    /// <summary>
    /// Session scratch folder: the only place the script may write, readable later through <c>script_files</c> (<c>read_scratch</c>).
    /// </summary>
    public static class Scratch
    {
        /// <summary>Full text of a scratch file.</summary>
        public static string ReadAllText(string name) => BrokerFileReader.ReadAllText("scratch", name);

        /// <summary>All lines of a scratch file.</summary>
        public static string[] ReadAllLines(string name) => BrokerFileReader.ReadAllLines("scratch", name);

        /// <summary>Lines of a scratch file, requested page by page.</summary>
        public static IEnumerable<string> ReadLines(string name) => BrokerFileReader.ReadLines("scratch", name);

        /// <summary>First lines of a scratch file; the host reads no more than <paramref name="count"/> lines.</summary>
        public static IEnumerable<string> ReadLines(string name, int count) => BrokerFileReader.ReadLines("scratch", name, count);

        /// <summary>Last lines of a scratch file.</summary>
        public static string[] ReadTailLines(string name, int count) => BrokerFileReader.ReadTailLines("scratch", name, count);

        /// <summary>True when the scratch file exists.</summary>
        public static bool Exists(string name) => BrokerFileReader.Exists("scratch", name);

        /// <summary>Size and last write time of a scratch file.</summary>
        public static FileEntry GetInfo(string name) => BrokerFileReader.GetInfo("scratch", name);

        /// <summary>Names of the scratch files of this session, newest first.</summary>
        public static string[] ListFiles()
        {
            FileEntry[] entries = BrokerFileReader.FindFiles("scratch", "*");
            var names = new string[entries.Length];

            for (int i = 0; i < entries.Length; i++)
                names[i] = entries[i].Path;

            return names;
        }

        /// <summary>Writes the whole text of a scratch file; the write is atomic, so parallel scripts never see half a file.</summary>
        public static void WriteAllText(string name, string text) => BrokerChannel.Send("scratch.write_all_text", name ?? string.Empty, text ?? string.Empty);

        /// <summary>Appends text to a scratch file, creating it when it does not exist.</summary>
        public static void AppendAllText(string name, string text) => BrokerChannel.Send("scratch.append_all_text", name ?? string.Empty, text ?? string.Empty);

        /// <summary>Deletes a scratch file; deleting a missing file is not an error, as with <c>System.IO.File.Delete</c>.</summary>
        public static void Delete(string name) => BrokerChannel.Send("scratch.delete", name ?? string.Empty);
    }
}
