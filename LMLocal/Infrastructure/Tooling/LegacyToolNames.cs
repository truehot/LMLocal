using System;
using System.Collections.Generic;

namespace LMLocal.Infrastructure.Tooling
{
    /// <summary>Tool names renamed between versions: a user configuration written with an old name keeps working.</summary>
    internal static class LegacyToolNames
    {
        private static readonly Dictionary<string, string> Renames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "get_solution_overview", "get_workspace_overview" }
        };

        /// <summary>The current name of a tool, or the name as given when it was never renamed.</summary>
        public static string Normalize(string toolName)
        {
            if (toolName == null)
                return null;

            return Renames.TryGetValue(toolName.Trim(), out string current) ? current : toolName;
        }

        /// <summary>Replaces renamed tool names in the list in place; keeps the order and leaves unknown names alone.</summary>
        public static void NormalizeList(List<string> names)
        {
            if (names == null)
                return;

            for (int i = 0; i < names.Count; i++)
                names[i] = Normalize(names[i]);
        }

        /// <summary>Replaces renamed tool names inside a prompt text, so an agent prompt still names the current tool.</summary>
        public static string NormalizeText(string text)
        {
            if (string.IsNullOrEmpty(text))
                return text;

            foreach (KeyValuePair<string, string> rename in Renames)
                text = text.Replace(rename.Key, rename.Value);

            return text;
        }
    }
}
