using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Core.Common;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.Persistence;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace LMLocal.Infrastructure.Security
{
    /// <summary>
    /// Encrypts the API key values of a JSON configuration text with Windows DPAPI, so a copied file cannot be read on another computer or Windows account.
    /// </summary>
    internal static class ApiKeyProtection
    {
        /// <summary>Prefix of an encrypted value; the rest is the base64 DPAPI payload.</summary>
        public const string ValuePrefix = "dpapi:v1:";

        /// <summary>Text shown under an API key field whose stored value cannot be decrypted here.</summary>
        public const string UnreadableKeyMessage = "This key cannot be decrypted on this computer or Windows account. Enter it again.";

        private const string ModePropertyName = "ProtectApiKeysOnDisk";
        private const string HeadersPropertyName = "headers";

        private static readonly string[] KeyPropertyNames = { "ApiKey", "customApiKey" };

        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

        /// <summary>True when the value is already encrypted with this protection.</summary>
        public static bool IsProtected(string value)
        {
            return !string.IsNullOrEmpty(value) && value.StartsWith(ValuePrefix, StringComparison.Ordinal);
        }

        /// <summary>Encrypts every plain API key value of the JSON text; the text comes back unchanged when nothing has to change or it cannot be parsed.</summary>
        public static string ProtectJson(string json) => Transform(json, protect: true);

        /// <summary>Decrypts every encrypted API key value of the JSON text; a value that cannot be decrypted here is left as it is.</summary>
        public static string UnprotectJson(string json) => Transform(json, protect: false);

        /// <summary>Encrypts one API key value with DPAPI of the current Windows user; the base64 form is stored in the file.</summary>
        public static string Protect(string value)
        {
            byte[] encrypted = ProtectedData.Protect(Utf8.GetBytes(value), null, DataProtectionScope.CurrentUser);
            return ValuePrefix + Convert.ToBase64String(encrypted);
        }

        /// <summary>Decrypts one API key value; false when the value is not encrypted or cannot be decrypted here.</summary>
        public static bool TryUnprotect(string value, out string plainText)
        {
            plainText = null;

            if (!IsProtected(value))
                return false;

            try
            {
                byte[] encrypted = Convert.FromBase64String(value.Substring(ValuePrefix.Length));
                plainText = Utf8.GetString(ProtectedData.Unprotect(encrypted, null, DataProtectionScope.CurrentUser));
                return true;
            }
            catch (Exception ex)
            {
                InternalLogger.Warn("An API key cannot be decrypted on this computer: " + ex.Message);
                return false;
            }
        }

        /// <summary>True when the text parses as JSON; comments are allowed because subagents.json is edited by hand.</summary>
        public static bool IsValidJson(string json) => TryParse(json, out _);

        /// <summary>Reads the ProtectApiKeysOnDisk flag of the settings JSON text; null when the text cannot be parsed.</summary>
        public static bool? ReadModeFromJson(string json)
        {
            if (!TryParse(json, out var root) || !(root is JObject settings))
                return null;

            var flag = settings[ModePropertyName];
            return flag != null && flag.Type == JTokenType.Boolean ? (bool)flag : false;
        }

        /// <summary>Writes the ProtectApiKeysOnDisk flag into the settings JSON text; null when the text cannot be parsed.</summary>
        public static string SetModeFlag(string json, bool protect)
        {
            if (!TryParse(json, out var root) || !(root is JObject settings))
                return null;

            settings[ModePropertyName] = protect;
            return settings.ToString(Formatting.Indented);
        }

        /// <summary>Reads the mode from settings.json: a missing file means plain text, an unparsable file means protected; null when the file cannot be read at all.</summary>
        public static async Task<bool?> TryReadModeAsync(IFileSystem fileSystem, string settingsPath, CancellationToken cancellationToken = default)
        {
            if (fileSystem == null) throw new ArgumentNullException(nameof(fileSystem));

            try
            {
                if (string.IsNullOrEmpty(settingsPath) || !fileSystem.FileExists(settingsPath))
                    return false;

                string content = await fileSystem.ReadAllTextAsync(settingsPath, cancellationToken).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(content))
                    return true;

                bool? mode = ReadModeFromJson(content);
                if (mode == null)
                    InternalLogger.Warn("settings.json is not valid JSON; the API keys are written protected.");

                return mode ?? true;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                InternalLogger.Error("Failed to read the API key protection mode from settings.json.", ex);
                return null;
            }
        }

        /// <summary>Mode for writing a file: an unreadable settings.json fails the write, because the keys must not be stored in an unknown mode.</summary>
        public static async Task<bool> ResolveWriteModeAsync(IFileSystem fileSystem, string settingsPath, CancellationToken cancellationToken = default)
        {
            bool? mode = await TryReadModeAsync(fileSystem, settingsPath, cancellationToken).ConfigureAwait(false);
            if (mode == null)
                throw new IOException("The API key protection mode cannot be read from settings.json.");

            return mode.Value;
        }

        /// <summary>Counts the API key values that do not match the mode and the encrypted ones that cannot be decrypted here; false when the text cannot be parsed.</summary>
        public static bool TryAnalyze(string json, bool protectMode, out int mismatchedKeys, out int unreadableKeys)
        {
            mismatchedKeys = 0;
            unreadableKeys = 0;

            if (!TryParse(json, out var root))
                return false;

            AnalyzeToken(root, protectMode, ref mismatchedKeys, ref unreadableKeys);
            return true;
        }

        /// <summary>
        /// Replaces only the value spans of the API key properties, so indentation, line endings and comments of a hand-edited file survive.
        /// </summary>
        private static string Transform(string json, bool protect)
        {
            if (string.IsNullOrWhiteSpace(json))
                return json;

            List<KeyEdit> edits = CollectKeyEdits(json, protect);
            if (edits == null || edits.Count == 0)
                return json;

            var result = new StringBuilder(json);
            for (int i = edits.Count - 1; i >= 0; i--)
            {
                KeyEdit edit = edits[i];
                result.Remove(edit.Start, edit.End - edit.Start);
                result.Insert(edit.Start, edit.Replacement);
            }

            return result.ToString();
        }

        private static List<KeyEdit> CollectKeyEdits(string json, bool protect)
        {
            var edits = new List<KeyEdit>();
            int[] lineStarts = BuildLineStarts(json);

            try
            {
                using (var reader = new JsonTextReader(new StringReader(json)) { DateParseHandling = DateParseHandling.None })
                {
                    while (reader.Read())
                    {
                        if (reader.TokenType != JsonToken.PropertyName)
                            continue;

                        string name = reader.Value as string;
                        if (string.Equals(name, HeadersPropertyName, StringComparison.OrdinalIgnoreCase))
                        {
                            if (ReadPastComments(reader) && reader.TokenType == JsonToken.StartObject)
                                reader.Skip();

                            continue;
                        }

                        if (!IsKeyProperty(name))
                            continue;

                        int scanFrom = OffsetOf(reader, lineStarts);
                        if (!ReadPastComments(reader) || reader.TokenType != JsonToken.String)
                            continue;

                        string replacement = GetKeyReplacement((string)reader.Value, protect);
                        if (replacement == null)
                            continue;

                        if (TryFindStringSpan(json, scanFrom, out int start, out int end))
                            edits.Add(new KeyEdit(start, end, replacement));
                        else
                            InternalLogger.Warn("An API key value was not found in the configuration text and is left as it is.");
                    }
                }
            }
            catch (JsonException ex)
            {
                InternalLogger.Warn("A configuration text with API keys is not valid JSON: " + ex.Message);
                return null;
            }

            return edits;
        }

        private static bool ReadPastComments(JsonTextReader reader)
        {
            while (reader.Read())
            {
                if (reader.TokenType != JsonToken.Comment)
                    return true;
            }

            return false;
        }

        private static string GetKeyReplacement(string value, bool protect)
        {
            if (string.IsNullOrEmpty(value))
                return null;

            if (protect)
                return IsProtected(value) ? null : Quote(Protect(value));

            return IsProtected(value) && TryUnprotect(value, out string plainText) ? Quote(plainText) : null;
        }

        private static string Quote(string value)
        {
            return JsonConvert.ToString(value);
        }

        private static int[] BuildLineStarts(string json)
        {
            var starts = new List<int> { 0 };
            for (int i = 0; i < json.Length; i++)
            {
                if (json[i] == '\n')
                    starts.Add(i + 1);
            }

            return starts.ToArray();
        }

        private static int OffsetOf(JsonTextReader reader, int[] lineStarts)
        {
            int line = reader.LineNumber;
            if (line < 1 || line > lineStarts.Length)
                return -1;

            return lineStarts[line - 1] + Math.Max(0, reader.LinePosition - 1);
        }

        private static bool TryFindStringSpan(string json, int from, out int start, out int end)
        {
            start = -1;
            end = -1;

            if (from < 0 || from >= json.Length)
                return false;

            int index = from;
            while (index < json.Length && json[index] != ':')
                index++;

            if (index >= json.Length)
                return false;

            index = SkipWhitespaceAndComments(json, index + 1);

            if (index >= json.Length || (json[index] != '"' && json[index] != '\''))
                return false;

            char quote = json[index];
            start = index;
            index++;

            while (index < json.Length)
            {
                if (json[index] == '\\')
                {
                    index += 2;
                    continue;
                }

                if (json[index] == quote)
                {
                    end = index + 1;
                    return true;
                }

                index++;
            }

            return false;
        }

        private static int SkipWhitespaceAndComments(string json, int index)
        {
            while (index < json.Length)
            {
                if (char.IsWhiteSpace(json[index]))
                {
                    index++;
                    continue;
                }

                if (json[index] != '/' || index + 1 >= json.Length)
                    return index;

                bool isBlock = json[index + 1] == '*';
                int end = isBlock
                    ? json.IndexOf("*/", index + 2, StringComparison.Ordinal)
                    : json.IndexOfAny(new[] { '\r', '\n' }, index);

                if (end < 0)
                    return json.Length;

                index = isBlock ? end + 2 : end;
            }

            return index;
        }

        private static void AnalyzeToken(JToken token, bool protectMode, ref int mismatchedKeys, ref int unreadableKeys)
        {
            if (token is JObject obj)
            {
                foreach (var property in obj.Properties())
                {
                    if (IsKeyProperty(property.Name))
                    {
                        if (property.Value is JValue value && value.Type == JTokenType.String)
                        {
                            string text = (string)value.Value;
                            if (!string.IsNullOrEmpty(text))
                            {
                                bool isProtected = IsProtected(text);
                                if (isProtected && !TryUnprotect(text, out _))
                                    unreadableKeys++;
                                else if (isProtected != protectMode)
                                    mismatchedKeys++;
                            }
                        }

                        continue;
                    }

                    if (string.Equals(property.Name, HeadersPropertyName, StringComparison.OrdinalIgnoreCase))
                        continue;

                    AnalyzeToken(property.Value, protectMode, ref mismatchedKeys, ref unreadableKeys);
                }
            }
            else if (token is JArray array)
            {
                foreach (var item in array)
                {
                    AnalyzeToken(item, protectMode, ref mismatchedKeys, ref unreadableKeys);
                }
            }
        }

        private static bool IsKeyProperty(string name)
        {
            if (string.IsNullOrEmpty(name))
                return false;

            foreach (string keyName in KeyPropertyNames)
            {
                if (string.Equals(name, keyName, StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            return false;
        }

        private static bool TryParse(string json, out JToken root)
        {
            root = null;

            if (string.IsNullOrWhiteSpace(json))
                return false;

            try
            {
                using (var reader = new JsonTextReader(new StringReader(json)) { DateParseHandling = DateParseHandling.None })
                {
                    if (!ReadPastComments(reader))
                        return false;

                    root = JToken.ReadFrom(reader, new JsonLoadSettings
                    {
                        CommentHandling = CommentHandling.Load,
                        LineInfoHandling = LineInfoHandling.Ignore
                    });

                    // Throws on extra text after the root value, like the managers that load the file.
                    while (reader.Read())
                    {
                    }
                }

                return true;
            }
            catch (JsonException ex)
            {
                InternalLogger.Warn("A configuration text with API keys is not valid JSON: " + ex.Message);
                root = null;
                return false;
            }
        }

        private readonly struct KeyEdit
        {
            public KeyEdit(int start, int end, string replacement)
            {
                Start = start;
                End = end;
                Replacement = replacement;
            }

            public int Start { get; }

            public int End { get; }

            public string Replacement { get; }
        }
    }
}
