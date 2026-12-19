using System;
using System.Collections.Generic;
using System.Text;
using LMLocal.Application.Tool;
using LMLocal.Core.Models;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace LMLocal.Application.Chat
{
    /// <summary>
    /// Tuning of the prune ladder.
    /// </summary>
    internal sealed class PruneOptions
    {

        /// <summary>Lines of the body kept at the start of a stage A trace.</summary>
        public int StageAHeadLines { get; set; } = 20;

        /// <summary>Lines of the body kept at the end of a stage A trace.</summary>
        public int StageATailLines { get; set; } = 20;
    }

    /// <summary>
    /// Result of one prune pass. <see cref="PrunedCount"/> counts only the messages this call actually changed, so pruning an already pruned history returns zero.
    /// </summary>
    internal sealed class PruneResult
    {
        public PruneResult(IReadOnlyList<ChatMessage> messages, int prunedCount, bool fits)
        {
            Messages = messages;
            PrunedCount = prunedCount;
            Fits = fits;
        }

        public IReadOnlyList<ChatMessage> Messages { get; }

        public int PrunedCount { get; }

        public bool Fits { get; }
    }

    /// <summary>
    /// Compresses tool results and write-tool arguments without an LLM.
    /// </summary>
    internal static class ToolHistoryPruner
    {
        /// <summary>Marker written into a compressed body. Recognising it keeps pruning idempotent.</summary>
        internal const string Marker = "\u27E6pruned";

        /// <summary>Argument flag that marks compressed write-tool arguments.</summary>
        internal const string PrunedKey = "_pruned";

        /// <summary>Argument flag that records how many lines were removed.</summary>
        internal const string LinesKey = "_lines";

        private const string TraceMarker = Marker + "\u27E7 ";

        /// <summary>
        /// Compresses history until it fits <paramref name="limit"/> or until nothing is left to compress; the size is the sum of <paramref name="messageTokens"/>, converted by <paramref name="toReal"/> when it is given.
        /// </summary>
        public static PruneResult Prune(
            IReadOnlyList<ChatMessage> messages,
            PruneOptions options,
            Func<ChatMessage, int> messageTokens,
            int limit,
            Func<int, int> toReal = null)
        {
            if (messages == null || messages.Count == 0)
                return new PruneResult(new List<ChatMessage>(), 0, true);

            if (options == null)
                options = new PruneOptions();

            var work = new List<ChatMessage>(messages);
            int edits = 0;

            // Only a replaced message is estimated again: estimating the whole history after every edit is quadratic.
            var costs = new int[work.Count];
            int total = 0;
            for (int i = 0; i < work.Count; i++)
            {
                costs[i] = messageTokens == null ? 0 : messageTokens(work[i]);
                total += costs[i];
            }

            bool FitsLimit() => (toReal == null ? total : toReal(total)) <= limit;

            void Replace(int index, ChatMessage replacement)
            {
                int cost = messageTokens == null ? 0 : messageTokens(replacement);
                total += cost - costs[index];
                costs[index] = cost;
                work[index] = replacement;
                edits++;
            }

            if (FitsLimit())
                return new PruneResult(work, 0, true);

            int lastUser = ConversationSegmenter.FindLastUser(work);
            var roundIndex = BuildRoundIndex(work, lastUser);
            var callsById = ConversationSegmenter.MapToolCallsById(messages);

            for (int i = 0; i < work.Count; i++)
            {
                if (!TryPruneToolCallArguments(work[i], out var replacedArguments))
                    continue;

                Replace(i, replacedArguments);

                if (FitsLimit())
                    return new PruneResult(work, edits, true);
            }

            for (int pass = 0; pass < 2; pass++)
            {
                bool stageB = pass == 1;

                for (int i = 0; i < work.Count; i++)
                {
                    var message = work[i];
                    if (message == null || message.Role != "tool")
                        continue;

                    string body = message.Content as string;
                    if (string.IsNullOrEmpty(body))
                        continue;

                    bool isNewestRound = roundIndex.TryGetValue(i, out int roundFromEnd) && roundFromEnd == 1;
                    if (stageB && isNewestRound)
                        continue;

                    if (!stageB && body.IndexOf(Marker, StringComparison.Ordinal) >= 0)
                        continue;
                    if (stageB && body.StartsWith(Marker, StringComparison.Ordinal))
                        continue;

                    string replacement;
                    if (stageB)
                    {
                        callsById.TryGetValue(message.ToolCallId ?? string.Empty, out var call);
                        replacement = BuildStageB(body, call);
                    }
                    else
                    {
                        replacement = BuildStageA(body, options);
                    }

                    if (string.IsNullOrEmpty(replacement) || replacement.Length >= body.Length)
                        continue;

                    Replace(i, Rebuild(message, replacement));

                    if (FitsLimit())
                        return new PruneResult(work, edits, true);
                }
            }

            return new PruneResult(work, edits, FitsLimit());
        }

        /// <summary>
        /// Maps every index inside the current cycle to its round number counted from the end (1 = newest).
        /// </summary>
        private static Dictionary<int, int> BuildRoundIndex(IReadOnlyList<ChatMessage> messages, int lastUser)
        {
            var index = new Dictionary<int, int>();
            var rounds = ConversationSegmenter.GetCurrentCycleRounds(messages, lastUser);

            for (int i = 0; i < rounds.Count; i++)
            {
                int numberFromEnd = rounds.Count - i;
                for (int j = rounds[i].Start; j <= rounds[i].End; j++)
                    index[j] = numberFromEnd;
            }

            return index;
        }

        /// <summary>
        /// Replaces an assistant message whose write-tool arguments still carry content with a copy that does not.
        /// </summary>
        private static bool TryPruneToolCallArguments(ChatMessage message, out ChatMessage replaced)
        {
            replaced = null;

            if (message == null || message.Role != "assistant")
                return false;

            var calls = message.ToolCalls;
            if (calls == null || calls.Count == 0)
                return false;

            List<ChatToolCall> prunedCalls = null;

            for (int i = 0; i < calls.Count; i++)
            {
                var pruned = TryPruneSingleCall(calls[i]);
                if (pruned == null)
                    continue;

                if (prunedCalls == null)
                    prunedCalls = new List<ChatToolCall>(calls);

                prunedCalls[i] = pruned;
            }

            if (prunedCalls == null)
                return false;

            replaced = message.CopyWith(message.Content, prunedCalls);
            return true;
        }

        /// <summary>
        /// Removes the content arguments of one write-tool call. Everything else (file path, line numbers) is kept so the model still knows what it already did.
        /// </summary>
        private static ChatToolCall TryPruneSingleCall(ChatToolCall call)
        {
            if (call == null || string.IsNullOrEmpty(call.Name) || !WriteTools.IsWriteTool(call.Name))
                return null;

            JObject arguments;
            try
            {
                arguments = JObject.Parse(string.IsNullOrWhiteSpace(call.Arguments) ? "{}" : call.Arguments);
            }
            catch (JsonException)
            {
                return null;
            }

            if (arguments.Property(PrunedKey) != null)
                return null;

            int removedLines = 0;
            bool removed = false;

            foreach (var field in WriteTools.GetContentArguments(call.Name))
            {
                var property = arguments.Property(field);
                if (property == null)
                    continue;

                removedLines += CountLines(property.Value.Type == JTokenType.String
                    ? property.Value.Value<string>()
                    : property.Value.ToString(Formatting.None));

                property.Remove();
                removed = true;
            }

            foreach (var nested in WriteTools.GetNestedContentArguments(call.Name))
            {
                var property = arguments.Property(nested.Key);
                if (property == null)
                    continue;

                JToken arrayToken = property.Value;
                if (arrayToken.Type == JTokenType.String)
                {
                    try
                    {
                        arrayToken = JToken.Parse(arrayToken.Value<string>());
                    }
                    catch (JsonException)
                    {
                        continue;
                    }
                }

                if (!(arrayToken is JArray items))
                    continue;

                bool itemPruned = false;
                foreach (var item in items.Children<JObject>())
                {
                    foreach (var field in nested.Value)
                    {
                        var itemProperty = item.Property(field);
                        if (itemProperty == null)
                            continue;

                        removedLines += CountLines(itemProperty.Value.Type == JTokenType.String
                            ? itemProperty.Value.Value<string>()
                            : itemProperty.Value.ToString(Formatting.None));

                        itemProperty.Remove();
                        itemPruned = true;
                    }
                }

                if (itemPruned)
                {
                    property.Value = items;
                    removed = true;
                }
            }

            if (!removed)
                return null;

            arguments[PrunedKey] = true;
            arguments[LinesKey] = removedLines;

            string compressed = arguments.ToString(Formatting.None);
            if (compressed.Length >= call.Arguments.Length)
                return null;

            return new ChatToolCall
            {
                Id = call.Id,
                Name = call.Name,
                Arguments = compressed,
                ExtraContentJson = call.ExtraContentJson
            };
        }

        /// <summary>
        /// Stage A: the head and the tail of the body, with a marker in place of the middle.
        /// </summary>
        private static string BuildStageA(string body, PruneOptions options)
        {
            return TrimToHeadAndTail(body, options.StageAHeadLines, options.StageATailLines);
        }

        /// <summary>
        /// Keeps the first <paramref name="headLines"/> and the last <paramref name="tailLines"/> lines and replaces the middle with a marker.
        /// </summary>
        internal static string TrimToHeadAndTail(string text, int headLines, int tailLines)
        {
            if (string.IsNullOrEmpty(text))
                return null;

            var lines = SplitLines(text);
            int head = Math.Max(0, headLines);
            int tail = Math.Max(0, tailLines);

            if (lines.Length <= head + tail + 1)
                return null;

            int omitted = lines.Length - head - tail;
            var builder = new StringBuilder(text.Length / 2 + 64);

            for (int i = 0; i < head; i++)
                builder.Append(lines[i]).Append('\n');

            builder.Append(Marker).Append(": ").Append(omitted).Append(" lines\u27E7");

            for (int i = lines.Length - tail; i < lines.Length; i++)
                builder.Append('\n').Append(lines[i]);

            return builder.ToString();
        }

        /// <summary>
        /// Stage B: the whole body becomes one trace line that says which tool ran, on what, and with what verdict.
        /// </summary>
        private static string BuildStageB(string body, ChatToolCall call)
        {
            return DescribeTrace(call?.Name, call?.Arguments, body);
        }

        /// <summary>
        /// One trace line for a tool call and its result; a result that already is a trace is returned as it is, so its verdict survives.
        /// </summary>
        internal static string DescribeTrace(string toolName, string argumentsJson, string body)
        {
            if (body != null && body.StartsWith(TraceMarker, StringComparison.Ordinal))
                return body;

            if (string.IsNullOrEmpty(toolName))
                toolName = "tool";

            var builder = new StringBuilder(TraceMarker.Length + 64);
            builder.Append(TraceMarker).Append(toolName);

            string arguments = DescribeArguments(argumentsJson);
            if (!string.IsNullOrEmpty(arguments))
                builder.Append(' ').Append(arguments);

            builder.Append(" \u2192 ").Append(DescribeVerdict(body));
            return builder.ToString();
        }

        /// <summary>
        /// Short argument summary for a trace line: the file path with its line range when the arguments carry one.
        /// </summary>
        private static string DescribeArguments(string argumentsJson)
        {
            if (string.IsNullOrWhiteSpace(argumentsJson))
                return null;

            JObject arguments;
            try
            {
                arguments = JObject.Parse(argumentsJson);
            }
            catch (JsonException)
            {
                return null;
            }

            string filePath = TryGetString(arguments, "file_path") ?? TryGetString(arguments, "path");
            if (string.IsNullOrEmpty(filePath))
            {
                string query = TryGetString(arguments, "query") ?? TryGetString(arguments, "symbol");
                return string.IsNullOrEmpty(query) ? null : Quote(query);
            }

            int? startLine = TryGetInt(arguments, "start_line");
            if (startLine.HasValue)
            {
                int? endLine = TryGetInt(arguments, "end_line");
                return endLine.HasValue
                    ? $"{filePath}:{startLine}-{endLine}"
                    : $"{filePath}:{startLine}";
            }

            return filePath;
        }

        /// <summary>
        /// One-line verdict for a trace: the first error when the tool reported failure, otherwise the size of the result; "ok" only when the tool itself reported success.
        /// </summary>
        private static string DescribeVerdict(string body)
        {
            if (string.IsNullOrEmpty(body))
                return "no result";

            bool reportedSuccess = false;
            JObject parsed = null;
            try
            {
                parsed = JObject.Parse(body);
            }
            catch (JsonException)
            {
                // Not JSON - fall through to the line count.
            }

            if (parsed != null)
            {
                string perFile = DescribeFileStatuses(parsed);
                if (perFile != null)
                    return perFile;

                bool? success = TryGetBool(parsed, "success");
                if (success == false)
                {
                    string error = TryGetString(parsed, "error_message")
                                   ?? TryGetString(parsed, "error")
                                   ?? TryGetString(parsed, "message");
                    return "FAILED" + (string.IsNullOrEmpty(error) ? string.Empty : ": " + Shorten(error, 160));
                }

                reportedSuccess = success == true;

                string content = TryGetString(parsed, "content");
                if (!string.IsNullOrEmpty(content))
                    body = content;
            }

            return (reportedSuccess ? "ok, " : string.Empty) + CountLines(body) + " lines";
        }

        /// <summary>
        /// Reads a string field, returning null when the value is missing or is not a string.
        /// </summary>
        private static string TryGetString(JObject obj, string name)
        {
            var token = obj?[name];
            if (token == null || token.Type != JTokenType.String)
                return null;

            return token.Value<string>();
        }

        /// <summary>
        /// Reads an integer field, returning null when the value is missing or cannot be read as an integer.
        /// </summary>
        private static int? TryGetInt(JObject obj, string name)
        {
            var token = obj?[name];
            if (token == null || token.Type == JTokenType.Null)
                return null;

            try
            {
                return token.Value<int?>();
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>
        /// Reads a boolean field, returning null when the value is missing or cannot be read as a boolean.
        /// </summary>
        private static bool? TryGetBool(JObject obj, string name)
        {
            var token = obj?[name];
            if (token == null || token.Type == JTokenType.Null)
                return null;

            try
            {
                return token.Value<bool?>();
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>
        /// Verdict of a bulk write whose files[] carry a status (written, failed, not_attempted): the written files, so a
        /// partial answer does not read as a plain failure. Null when the result has no such files or wrote none.
        /// </summary>
        private static string DescribeFileStatuses(JObject parsed)
        {
            if (!(parsed["files"] is JArray files) || files.Count == 0)
                return null;

            var written = new List<string>();
            var failed = new List<string>();
            var notAttempted = new List<string>();

            foreach (JToken token in files)
            {
                if (!(token is JObject file))
                    return null;

                string path = TryGetString(file, "file_path") ?? "?";
                switch (TryGetString(file, "status"))
                {
                    case "written":
                        written.Add(path);
                        break;
                    case "failed":
                        string error = TryGetString(file, "error_message");
                        failed.Add(string.IsNullOrEmpty(error) ? path : path + ": " + Shorten(error, 160));
                        break;
                    case "not_attempted":
                        notAttempted.Add(path);
                        break;
                    default:
                        return null;
                }
            }

            if (written.Count == 0)
                return null;

            if (written.Count == files.Count)
                return "ok: written " + string.Join(", ", written);

            var parts = new List<string> { "written " + string.Join(", ", written) };
            if (failed.Count > 0)
                parts.Add("failed " + string.Join(", ", failed));
            if (notAttempted.Count > 0)
                parts.Add("not attempted " + string.Join(", ", notAttempted));

            return "PARTIAL: " + string.Join("; ", parts);
        }

        private static string Quote(string value)
        {
            return "\"" + Shorten(value, 60) + "\"";
        }

        private static string Shorten(string value, int maxLength)
        {
            if (string.IsNullOrEmpty(value) || value.Length <= maxLength)
                return value ?? string.Empty;

            return value.Substring(0, maxLength) + "\u2026";
        }

        /// <summary>
        /// Replaces the content of a message while keeping its role, tool call id and tool calls.
        /// </summary>
        private static ChatMessage Rebuild(ChatMessage message, string content)
        {
            return message.CopyWith(content, message.ToolCalls);
        }

        private static string[] SplitLines(string text)
        {
            return text.Split(new[] { "\r\n", "\r", "\n" }, StringSplitOptions.None);
        }

        private static int CountLines(string text)
        {
            if (string.IsNullOrEmpty(text))
                return 0;

            return SplitLines(text).Length;
        }
    }
}
