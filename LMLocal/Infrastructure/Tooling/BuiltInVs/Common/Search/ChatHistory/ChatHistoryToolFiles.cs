using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using LMLocal.Core.Models;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Search.ChatHistory
{
    /// <summary>
    /// Reads one logged tool call together with its result and adds the files it worked with to the turn.
    /// </summary>
    internal static class ChatHistoryToolFiles
    {
        private const string ReadFileLines = "read_file_lines";
        private const string GetActiveDocument = "get_active_document";
        private const string CreateFile = "create_file";
        private const string ReplaceFileContent = "replace_file_content";
        private const string ReplaceFileLines = "replace_file_lines";
        private const string InsertFileLines = "insert_file_lines";
        private const string DeleteFile = "delete_file";

        private const string FilePathField = "file_path";
        private const string FilesField = "files";
        private const string SuccessField = "success";

        /// <summary>
        /// Header of an expanded file reference: <c>File: &lt;path&gt;, lines &lt;start&gt;-&lt;end&gt;</c>; not anchored, the marker is expanded where the subagent wrote it, often mid-line.
        /// </summary>
        private static readonly Regex RefHeaderRegex = new Regex(
            @"File: ([^\r\n,]+), lines \d+-\d+",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        /// <summary>Subagent answer line that starts with a path and a line number: <c>path:12</c>, optionally as a list item.</summary>
        private static readonly Regex PathLineRegex = new Regex(
            @"^\s*[-*]?\s*`?([\w./\\-]+\.\w{1,6}):\d+",
            RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.Multiline);

        /// <summary>
        /// Adds the files of one call: a read and a write go to the turn's tool files, a write also makes the path a changed file (and cancels an earlier delete of it), a delete marks the path removed.
        /// </summary>
        public static void Collect(ChatToolCall call, string resultText, ChatHistoryTurn turn)
        {
            if (turn == null)
                return;

            string name = call?.Name ?? string.Empty;

            if (!NamesAFile(name))
            {
                // A tool of the extension answers with JSON, which names no file for the map; only a subagent answers in markdown.
                if (!LooksLikeJsonObject(resultText))
                    CollectResultText(resultText, turn);

                return;
            }

            JObject result = ParseJsonObject(resultText);

            if (IsWriteTool(name) && CollectWrittenFiles(result, turn))
                return;

            if (result != null && IsFailure(result))
                return;

            switch (name)
            {
                case ReadFileLines:
                    CollectReadArguments(ParseJsonObject(call.Arguments), turn);
                    return;

                case GetActiveDocument:
                    Add(turn.ToolFiles, StringField(result, FilePathField));
                    return;

                case CreateFile:
                case ReplaceFileContent:
                case ReplaceFileLines:
                case InsertFileLines:
                    CollectWriteArguments(ParseJsonObject(call.Arguments), turn);
                    return;

                case DeleteFile:
                    CollectDeleteArguments(ParseJsonObject(call.Arguments), turn);
                    return;
            }
        }

        /// <summary>
        /// True for the tools whose call names the file it worked with, so their result is read as JSON and never as text.
        /// </summary>
        private static bool NamesAFile(string name)
        {
            switch (name)
            {
                case ReadFileLines:
                case GetActiveDocument:
                case CreateFile:
                case ReplaceFileContent:
                case ReplaceFileLines:
                case InsertFileLines:
                case DeleteFile:
                    return true;

                default:
                    return false;
            }
        }

        private static void CollectReadArguments(JObject arguments, ChatHistoryTurn turn)
        {
            if (arguments == null)
                return;

            Add(turn.ToolFiles, StringField(arguments, FilePathField));

            if (arguments[FilesField] is JArray files)
            {
                foreach (JToken file in files)
                    Add(turn.ToolFiles, StringField(file as JObject, FilePathField));
            }
        }

        /// <summary>
        /// Records a write call whose arguments name the one file it worked with.
        /// </summary>
        private static void CollectWriteArguments(JObject arguments, ChatHistoryTurn turn)
        {
            AddWrittenFile(turn, StringField(arguments, FilePathField));
        }

        /// <summary>
        /// Records the files a bulk write reports as written. The result wins over the call arguments, so a partial answer
        /// never marks a failed or a not-attempted file as changed.
        /// </summary>
        private static bool CollectWrittenFiles(JObject result, ChatHistoryTurn turn)
        {
            if (!(result?[FilesField] is JArray files) || files.Count == 0)
                return false;

            foreach (JToken file in files)
            {
                if (!(file is JObject fileJson) || !IsWritten(fileJson))
                    continue;

                AddWrittenFile(turn, StringField(fileJson, FilePathField));
            }

            return true;
        }

        private static bool IsWritten(JObject fileJson)
        {
            JToken success = fileJson[SuccessField];
            return success != null && success.Type == JTokenType.Boolean && success.Value<bool>();
        }

        /// <summary>True for the tools that write files and may therefore report several written files.</summary>
        private static bool IsWriteTool(string name)
        {
            switch (name)
            {
                case CreateFile:
                case ReplaceFileContent:
                case ReplaceFileLines:
                case InsertFileLines:
                    return true;

                default:
                    return false;
            }
        }

        /// <summary>
        /// Records one written path: it is a file the turn worked with and one it changed.
        /// </summary>
        private static void AddWrittenFile(ChatHistoryTurn turn, string path)
        {
            if (string.IsNullOrEmpty(path))
                return;

            RemoveMatching(turn.DeletedFiles, path);
            Add(turn.ToolFiles, path);
            Add(turn.ChangedFiles, path);
        }

        private static void CollectDeleteArguments(JObject arguments, ChatHistoryTurn turn)
        {
            Add(turn.DeletedFiles, StringField(arguments, FilePathField));
        }

        /// <summary>
        /// Adds the files a subagent answer cites: its ref-expansion headers, or the path-and-line lines when it has none.
        /// </summary>
        private static void CollectResultText(string text, ChatHistoryTurn turn)
        {
            if (string.IsNullOrEmpty(text))
                return;

            MatchCollection matches = RefHeaderRegex.Matches(text);
            if (matches.Count == 0)
                matches = PathLineRegex.Matches(text);

            foreach (Match match in matches)
                Add(turn.ToolFiles, match.Groups[1].Value.Trim());
        }

        private static bool IsFailure(JObject result)
        {
            JToken success = result[SuccessField];
            return success != null && success.Type == JTokenType.Boolean && !success.Value<bool>();
        }

        private static string StringField(JObject source, string field)
        {
            JToken token = source?[field];
            return token != null && token.Type == JTokenType.String ? token.Value<string>() : null;
        }

        /// <summary>
        /// Single JSON object of a tool argument or result, or null for anything else (markdown of a subagent, a fragment, an array).
        /// </summary>
        private static JObject ParseJsonObject(string json)
        {
            if (!LooksLikeJsonObject(json))
                return null;

            try
            {
                using (var reader = new JsonTextReader(new StringReader(json)) { DateParseHandling = DateParseHandling.None })
                {
                    JToken token = JToken.ReadFrom(reader);
                    if (reader.Read())
                        return null;

                    return token as JObject;
                }
            }
            catch (JsonException)
            {
                return null;
            }
        }

        private static bool LooksLikeJsonObject(string text)
        {
            if (string.IsNullOrEmpty(text))
                return false;

            for (int i = 0; i < text.Length; i++)
            {
                if (char.IsWhiteSpace(text[i]))
                    continue;

                return text[i] == '{';
            }

            return false;
        }

        private static void Add(List<string> paths, string path)
        {
            if (string.IsNullOrEmpty(path) || Contains(paths, path))
                return;

            paths.Add(path);
        }

        private static void RemoveMatching(List<string> paths, string path)
        {
            for (int i = paths.Count - 1; i >= 0; i--)
            {
                if (ChatHistoryPathMatcher.SameFile(paths[i], path))
                    paths.RemoveAt(i);
            }
        }

        private static bool Contains(List<string> paths, string path)
        {
            foreach (string existing in paths)
            {
                if (ChatHistoryPathMatcher.SameFile(existing, path))
                    return true;
            }

            return false;
        }
    }
}
