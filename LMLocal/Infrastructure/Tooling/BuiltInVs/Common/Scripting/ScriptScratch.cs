using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using LMLocal.Core.Common;

namespace LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Scripting
{
    /// <summary>
    /// The scratch folders of scripts: one per chat session in <c>LMLocalChat\Scratch</c>, the only place a script writes to.
    /// </summary>
    internal static class ScriptScratch
    {
        /// <summary>Prefix of a scratch path in the read tools: <c>scratch:groups.txt</c>.</summary>
        internal const string PathPrefix = "scratch:";

        internal const string FolderName = "Scratch";

        internal const int MaxNameLength = 120;

        /// <summary>Scratch folders not written for this long are removed by the sandbox check.</summary>
        internal static readonly TimeSpan Retention = TimeSpan.FromDays(7);

        /// <summary>Folder for runs without a chat session: one per Visual Studio process.</summary>
        private static readonly string ProcessFolderName = "vs-" +
            Process.GetCurrentProcess().Id.ToString(CultureInfo.InvariantCulture) + "-" +
            DateTime.UtcNow.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);

        internal static string GetRoot(string chatFolder) => Path.Combine(chatFolder, FolderName);

        /// <summary>The scratch folder of a session; <paramref name="sessionId"/> is null before the first message of a chat.</summary>
        internal static string GetSessionFolder(string chatFolder, Guid? sessionId)
        {
            return Path.Combine(GetRoot(chatFolder), sessionId.HasValue ? sessionId.Value.ToString("D") : ProcessFolderName);
        }

        /// <summary>
        /// A plain file name: no folders, no <c>..</c>, no characters Windows rejects; returns the problem or null.
        /// </summary>
        internal static string ValidateName(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
                return "A scratch file needs a name.";

            if (name.Length > MaxNameLength)
                return $"A scratch file name is limited to {MaxNameLength} characters.";

            if (name.IndexOf('\\') >= 0 || name.IndexOf('/') >= 0 || name.IndexOf(':') >= 0)
                return $"'{name}' is not a plain file name: scratch has no folders.";

            if (name == "." || name == ".." || name.Trim() != name || name.EndsWith(".", StringComparison.Ordinal))
                return $"'{name}' is not a valid scratch file name.";

            if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                return $"'{name}' contains characters a file name cannot have.";

            if (IsTemporaryName(name))
                return $"'{name}' is reserved for the temporary files of scratch writes.";

            return null;
        }

        /// <summary>Name for the temporary file of an atomic write: <c>.{32 hex digits}.tmp</c>.</summary>
        internal static string NewTemporaryName() => "." + Guid.NewGuid().ToString("N") + ".tmp";

        /// <summary>True for a name of <see cref="NewTemporaryName"/>: listings hide such a file and the file limit does not count it.</summary>
        internal static bool IsTemporaryName(string name)
        {
            const int HexDigits = 32;
            if (name == null || name.Length != HexDigits + 5 || name[0] != '.' || !name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase))
                return false;

            for (int i = 1; i <= HexDigits; i++)
            {
                if (!Uri.IsHexDigit(name[i]))
                    return false;
            }

            return true;
        }

        /// <summary>Strips <c>scratch:</c>; null when the path does not start with it.</summary>
        internal static string TryGetName(string path)
        {
            if (path == null || !path.StartsWith(PathPrefix, StringComparison.OrdinalIgnoreCase))
                return null;

            return path.Substring(PathPrefix.Length);
        }

        /// <summary>Removes the scratch folders nothing was written to for <see cref="Retention"/>.</summary>
        internal static void DeleteExpired(string chatFolder, DateTime utcNow)
        {
            string root = GetRoot(chatFolder);
            if (!Directory.Exists(root))
                return;

            foreach (string folder in Directory.GetDirectories(root))
            {
                try
                {
                    if (utcNow - LastWriteUtc(folder) > Retention)
                        Directory.Delete(folder, true);
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    InternalLogger.Warn($"Scratch folder '{folder}' could not be removed: {ex.Message}");
                }
            }
        }

        /// <summary>Removes every scratch folder (the reset button of the Scripts dialog).</summary>
        internal static void DeleteAll(string chatFolder)
        {
            string root = GetRoot(chatFolder);
            if (Directory.Exists(root))
                Directory.Delete(root, true);
        }

        private static DateTime LastWriteUtc(string folder)
        {
            DateTime latest = Directory.GetLastWriteTimeUtc(folder);

            foreach (string file in Directory.GetFiles(folder))
            {
                DateTime written = File.GetLastWriteTimeUtc(file);
                if (written > latest)
                    latest = written;
            }

            return latest;
        }
    }
}
