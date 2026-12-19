using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Scripting
{
    /// <summary>The saved scripts folder a setting points at and the names of the scripts inside it; shared by <c>list_scripts</c> and the Show scripts button of the dialog.</summary>
    internal sealed class ScriptCatalogue
    {
        /// <summary>False when the setting is Off; nothing else is filled then.</summary>
        public bool Configured { get; private set; }

        /// <summary>The saved setting, trimmed.</summary>
        public string ConfiguredFolder { get; private set; }

        /// <summary>The folder the setting resolves to; null when nothing was found or the setting cannot be used.</summary>
        public string Folder { get; private set; }

        /// <summary>True when the setting points inside the solution and no solution is open.</summary>
        public bool SolutionRequired { get; private set; }

        /// <summary>Why the setting cannot be used; null when it can.</summary>
        public string Error { get; private set; }

        /// <summary>Relative paths of the scripts, sorted; filled by <see cref="List"/>.</summary>
        public List<string> Names { get; private set; } = new List<string>();

        /// <summary>True when the walk hit its own limit, so the catalogue itself is cut.</summary>
        public bool Truncated { get; private set; }

        /// <summary>Why the resolved folder itself could not be read; null when it was read, while a subfolder that cannot be read is skipped.</summary>
        public string ReadError { get; private set; }

        /// <summary>Turns the saved setting into a folder under the rules of <see cref="ScriptLibrary.ResolveFolder"/> without reading the folder yet.</summary>
        internal static ScriptCatalogue Resolve(string configuredFolder, string solutionDirectory)
        {
            string configured = (configuredFolder ?? string.Empty).Trim();
            var catalogue = new ScriptCatalogue { ConfiguredFolder = configured };

            if (configured.Length == 0)
                return catalogue;

            catalogue.Configured = true;
            catalogue.Folder = ScriptLibrary.ResolveFolder(configured, solutionDirectory, out string error);
            catalogue.Error = error;
            catalogue.SolutionRequired = error != null && string.IsNullOrEmpty(solutionDirectory) && !IsRooted(configured);
            return catalogue;
        }

        /// <summary>Walks the resolved folder; a folder that does not exist leaves the list empty.</summary>
        internal void List(CancellationToken cancellationToken)
        {
            Names = ScriptLibrary.ListScriptPaths(Folder, cancellationToken, out bool truncated, out string error);
            Truncated = truncated;
            ReadError = error;
        }

        /// <summary>Short description of one listed script from its limited header, opened through the folder check so a link cannot lead outside; null when it has none or cannot be read.</summary>
        internal string ReadSummary(string relativePath)
        {
            try
            {
                using (FileStream stream = ScriptLibrary.OpenScript(Folder, relativePath, out _, out _))
                {
                    if (stream == null)
                        return null;

                    ScriptHeader header = ScriptLibrary.ReadHeader(stream);
                    string summary = ScriptMetadataParser.CollapseSummary(header.Summary, ScriptLibrary.MaxSummaryChars);
                    return TrimRepeatedName(summary, relativePath);
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                return null;
            }
        }

        /// <summary>Drops a script name repeated at the start of its own summary, such as 'find-dead-code.cs — heuristic dead-code finder.', when a separator and some text follow it; any other text is returned as it is.</summary>
        internal static string TrimRepeatedName(string summary, string relativePath)
        {
            if (string.IsNullOrEmpty(summary))
                return summary;

            string path = (relativePath ?? string.Empty).Replace('\\', '/').Trim();
            if (path.Length == 0)
                return summary;

            string fileName = path.Substring(path.LastIndexOf('/') + 1);
            string bareName = fileName.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)
                ? fileName.Substring(0, fileName.Length - ".cs".Length)
                : fileName;

            foreach (string candidate in new[] { path, fileName, bareName })
            {
                if (candidate.Length == 0 || !summary.StartsWith(candidate, StringComparison.OrdinalIgnoreCase))
                    continue;

                int index = candidate.Length;
                while (index < summary.Length && summary[index] == ' ')
                    index++;

                if (index >= summary.Length)
                    continue;

                char separator = summary[index];
                if (separator != '—' && separator != '–' && separator != '-' && separator != ':')
                    continue;

                int textStart = index + 1;
                bool hasSpace = textStart < summary.Length && summary[textStart] == ' ';
                if (separator == '-' && !hasSpace)
                    continue;

                while (textStart < summary.Length && summary[textStart] == ' ')
                    textStart++;

                if (textStart < summary.Length)
                    return summary.Substring(textStart);
            }

            return summary;
        }

        /// <summary>False for 'auto' and any path relative to the solution root; an invalid path is left to the error of the resolution.</summary>
        private static bool IsRooted(string configured)
        {
            try
            {
                return Path.IsPathRooted(configured);
            }
            catch (ArgumentException)
            {
                return true;
            }
        }
    }
}
