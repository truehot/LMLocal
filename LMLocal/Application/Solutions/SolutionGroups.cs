using System;
using System.Collections.Generic;
using System.IO;
using LMLocal.Core.Models;

namespace LMLocal.Application.Solutions
{
    /// <summary>Solution of one log entry: its solution file, or only its folder for an older entry.</summary>
    internal sealed class SolutionReference
    {
        internal SolutionReference(string directory, string file)
        {
            Directory = directory;
            File = file;
        }

        /// <summary>Folder of the solution as the entry recorded it; null or empty when it recorded none.</summary>
        internal string Directory { get; }

        /// <summary>Full path of the solution file; null or empty when the entry knows only the folder.</summary>
        internal string File { get; }
    }

    /// <summary>Folds the solution references of one selection into solutions told apart by full path, case aside.</summary>
    internal sealed class SolutionGroups
    {
        private readonly Dictionary<string, SolutionIdentity> _byFile =
            new Dictionary<string, SolutionIdentity>(StringComparer.OrdinalIgnoreCase);

        private readonly Dictionary<string, SolutionIdentity> _byFolder =
            new Dictionary<string, SolutionIdentity>(StringComparer.OrdinalIgnoreCase);

        private readonly Dictionary<string, SolutionIdentity> _byFolderAlone =
            new Dictionary<string, SolutionIdentity>(StringComparer.OrdinalIgnoreCase);

        private SolutionGroups()
        {
        }

        /// <summary>Indexes a selection so a folder-only entry joins the single solution recorded in that folder.</summary>
        internal static SolutionGroups Create(IEnumerable<SolutionReference> references)
        {
            var groups = new SolutionGroups();

            if (references == null)
                return groups;

            var solutionsOfFolder = new Dictionary<string, List<SolutionIdentity>>(StringComparer.OrdinalIgnoreCase);

            foreach (SolutionReference reference in references)
            {
                if (reference == null)
                    continue;

                string file = CleanPath(reference.File);

                if (file.Length == 0)
                    continue;

                SolutionIdentity identity = groups.GetOrAddFile(file);

                foreach (string folder in FoldersOf(reference.Directory, file))
                {
                    List<SolutionIdentity> known;

                    if (!solutionsOfFolder.TryGetValue(folder, out known))
                    {
                        known = new List<SolutionIdentity>();
                        solutionsOfFolder.Add(folder, known);
                    }

                    if (IndexOf(known, identity.Key) < 0)
                        known.Add(identity);
                }
            }

            // Two solutions in one folder: a folder-only entry cannot pick one, so it stays apart.
            foreach (KeyValuePair<string, List<SolutionIdentity>> pair in solutionsOfFolder)
            {
                if (pair.Value.Count == 1)
                    groups._byFolder[pair.Key] = pair.Value[0];
            }

            return groups;
        }

        /// <summary>Solution of one entry; null when the entry knows neither a file nor a folder.</summary>
        internal SolutionIdentity Resolve(string directory, string file)
        {
            string path = CleanPath(file);

            if (path.Length > 0)
                return GetOrAddFile(path);

            string folder = CleanPath(directory);

            if (folder.Length == 0)
                return null;

            SolutionIdentity known;

            if (_byFolder.TryGetValue(folder, out known))
                return known;

            if (!_byFolderAlone.TryGetValue(folder, out known))
            {
                known = new SolutionIdentity { Key = folder, Name = NameOfFolder(folder), Path = folder, Folder = folder };
                _byFolderAlone.Add(folder, known);
            }

            return known;
        }

        /// <summary>Solution of one entry; null when the entry knows neither a file nor a folder.</summary>
        internal SolutionIdentity Resolve(SolutionReference reference)
        {
            return reference == null ? null : Resolve(reference.Directory, reference.File);
        }

        /// <summary>Solutions of the references, in order of first appearance.</summary>
        internal List<SolutionIdentity> Distinct(IEnumerable<SolutionReference> references)
        {
            var solutions = new List<SolutionIdentity>();

            if (references == null)
                return solutions;

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (SolutionReference reference in references)
            {
                SolutionIdentity identity = Resolve(reference);

                if (identity != null && seen.Add(identity.Key))
                    solutions.Add(identity);
            }

            return solutions;
        }

        private SolutionIdentity GetOrAddFile(string file)
        {
            SolutionIdentity identity;

            if (_byFile.TryGetValue(file, out identity))
                return identity;

            identity = new SolutionIdentity { Key = file, Name = NameOfFile(file), Path = file, Folder = CleanPath(FolderOf(file)) };
            _byFile.Add(file, identity);

            return identity;
        }

        /// <summary>Folders the solution of the file belongs to: the one recorded with it and the one the file lives in.</summary>
        private static List<string> FoldersOf(string directory, string file)
        {
            var folders = new List<string>(2);

            string recorded = CleanPath(directory);

            if (recorded.Length > 0)
                folders.Add(recorded);

            string derived = CleanPath(FolderOf(file));

            if (derived.Length > 0 && !folders.Exists(folder => string.Equals(folder, derived, StringComparison.OrdinalIgnoreCase)))
                folders.Add(derived);

            return folders;
        }

        private static int IndexOf(List<SolutionIdentity> identities, string key)
        {
            for (int i = 0; i < identities.Count; i++)
            {
                if (string.Equals(identities[i].Key, key, StringComparison.OrdinalIgnoreCase))
                    return i;
            }

            return -1;
        }

        /// <summary>Trims a path and drops trailing separators, so a folder recorded with and without one stays one folder.</summary>
        private static string CleanPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return string.Empty;

            return path.Trim().TrimEnd('\\', '/');
        }

        private static string NameOfFile(string file)
        {
            string name = TryGetName(file, Path.GetFileNameWithoutExtension);

            if (name.Length == 0)
                name = TryGetName(file, Path.GetFileName);

            return name.Length > 0 ? name : file;
        }

        private static string NameOfFolder(string folder)
        {
            string name = TryGetName(folder, Path.GetFileName);

            return name.Length > 0 ? name : folder;
        }

        private static string FolderOf(string file)
        {
            try
            {
                return Path.GetDirectoryName(file);
            }
            catch (ArgumentException)
            {
                return null;
            }
        }

        private static string TryGetName(string path, Func<string, string> selector)
        {
            try
            {
                return selector(path) ?? string.Empty;
            }
            catch (ArgumentException)
            {
                return string.Empty;
            }
        }
    }
}
