using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace LMLocal.Infrastructure.Tooling.Mcp
{
    /// <summary>Name the model sees for an MCP tool: a server prefix that no built-in tool, agent or other server can take.</summary>
    internal static class McpToolNames
    {
        /// <summary>Start of every MCP tool name offered to the model.</summary>
        internal const string Prefix = "mcp__";

        /// <summary>Why a server whose name differs from an enabled one only in letter case is not connected; clients and tools are kept without case.</summary>
        internal const string NameCaseConflictMessage = "The name differs from another server only in letter case.";

        /// <summary>Longest name the chat API accepts.</summary>
        private const int MaxLength = 64;

        private const string Separator = "__";
        private const int ServerLimit = 24;
        private const int BodyLimit = 55;
        private const int HashLength = 8;

        /// <summary>A name that already ends like one with a hash; compared without case, as the tools are looked up.</summary>
        private static readonly Regex HashEnding = new Regex("_[0-9a-fA-F]{8}$", RegexOptions.CultureInvariant);

        /// <summary>
        /// Builds the model-facing name of a tool; the name never depends on the order of connection. <paramref name="sharesName"/> is
        /// true when the server has another tool whose name differs only in case, which the lookup cannot tell apart without a hash.
        /// </summary>
        public static string Build(string serverName, string toolName, bool sharesName = false)
        {
            string server = Sanitize(serverName);
            string tool = Sanitize(toolName);
            string body = Prefix + server + Separator + tool;

            bool replaced = !string.Equals(server, serverName ?? string.Empty, StringComparison.Ordinal)
                || !string.Equals(tool, toolName ?? string.Empty, StringComparison.Ordinal);

            bool needsHash = replaced
                || sharesName
                || HashEnding.IsMatch(body)
                || body.Length > MaxLength
                || server.IndexOf(Separator, StringComparison.Ordinal) >= 0
                || server.EndsWith("_", StringComparison.Ordinal);

            if (!needsHash)
                return body;

            string hash = ShortHash(serverName, toolName);
            string head = body;

            if (head.Length + 1 + HashLength > MaxLength)
            {
                server = server.Length > ServerLimit ? server.Substring(0, ServerLimit) : server;
                head = Prefix + server + Separator + tool;

                if (head.Length + 1 + HashLength > MaxLength)
                    head = head.Substring(0, BodyLimit);
            }

            return head + "_" + hash;
        }

        /// <summary>Names one server gives to several tools that differ only in case, such as Search and search.</summary>
        internal static HashSet<string> FindNamesDifferingInCase(IEnumerable<string> names)
        {
            return new HashSet<string>(
                names.Distinct(StringComparer.Ordinal)
                    .GroupBy(name => name, StringComparer.OrdinalIgnoreCase)
                    .Where(group => group.Count() > 1)
                    .SelectMany(group => group),
                StringComparer.Ordinal);
        }

        /// <summary>Replaces every character the chat API rejects with an underscore, keeping the length of the name.</summary>
        private static string Sanitize(string name)
        {
            if (string.IsNullOrEmpty(name))
                return string.Empty;

            var builder = new StringBuilder(name.Length);
            foreach (char c in name)
                builder.Append(IsAllowed(c) ? c : '_');

            return builder.ToString();
        }

        /// <summary>True for the characters allowed in a tool name: letters, digits, underscore and hyphen.</summary>
        private static bool IsAllowed(char c)
        {
            return (c >= 'A' && c <= 'Z')
                || (c >= 'a' && c <= 'z')
                || (c >= '0' && c <= '9')
                || c == '_'
                || c == '-';
        }

        /// <summary>First 8 hex digits of the SHA-256 of the original server and tool names, telling two similar pairs apart.</summary>
        private static string ShortHash(string serverName, string toolName)
        {
            string original = (serverName ?? string.Empty) + "\n" + (toolName ?? string.Empty);

            using (SHA256 sha = SHA256.Create())
            {
                byte[] digest = sha.ComputeHash(Encoding.UTF8.GetBytes(original));
                var hex = new StringBuilder(HashLength);
                for (int i = 0; i < HashLength / 2; i++)
                    hex.Append(digest[i].ToString("x2", CultureInfo.InvariantCulture));

                return hex.ToString();
            }
        }
    }
}
