using System;
using System.Collections.Generic;
using System.IO;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Core.Common;
using LMLocal.Infrastructure.Persistence;

namespace LMLocal.Infrastructure.Skills
{
    /// <summary>Finds the skills of the solution folder and caches the scan until the solution or the mode changes.</summary>
    internal sealed class SkillCatalog : ISkillCatalog
    {
        /// <summary>Most skills that are used; the rest are skipped.</summary>
        internal const int MaxSkills = 50;

        /// <summary>Longest description kept, in characters (the limit of the specification).</summary>
        internal const int MaxDescriptionLength = 1024;

        /// <summary>Size above which a skill is marked as large (about 5000 tokens).</summary>
        internal const int LargeSkillCharacters = 20000;

        /// <summary>File that makes a folder a skill.</summary>
        internal const string SkillFileName = "SKILL.md";

        /// <summary>Modes of <see cref="FolderPaths"/>, in the same order: the first folder wins a duplicate name.</summary>
        private static readonly string[] FolderModes =
        {
            SkillsMode.LmLocal,
            SkillsMode.Claude,
            SkillsMode.Copilot,
            SkillsMode.Agents
        };

        /// <summary>Folders scanned, relative to the solution folder.</summary>
        private static readonly string[] FolderPaths =
        {
            ".lmlocal/skills",
            ".claude/skills",
            ".github/skills",
            ".agents/skills"
        };

        private readonly Func<string> _solutionDirectory;
        private readonly ISettingsManager _settingsManager;
        private readonly IFileSystem _fileSystem;
        private readonly object _lock = new object();

        private string _cacheKey;
        private SkillsInfo _cache;

        public SkillCatalog(Func<string> solutionDirectory, ISettingsManager settingsManager, IFileSystem fileSystem)
        {
            _solutionDirectory = solutionDirectory ?? throw new ArgumentNullException(nameof(solutionDirectory));
            _settingsManager = settingsManager ?? throw new ArgumentNullException(nameof(settingsManager));
            _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
        }

        /// <inheritdoc />
        public SkillsInfo GetSkills()
        {
            string mode = GetMode();
            string solutionDirectory = GetSolutionDirectory();
            string key = (solutionDirectory ?? string.Empty) + "|" + mode;

            lock (_lock)
            {
                if (_cache != null && string.Equals(_cacheKey, key, StringComparison.OrdinalIgnoreCase))
                    return _cache;
            }

            SkillsInfo scanned = Scan(mode, solutionDirectory);

            lock (_lock)
            {
                _cacheKey = key;
                _cache = scanned;
            }

            return scanned;
        }

        /// <inheritdoc />
        public void Refresh()
        {
            lock (_lock)
            {
                _cacheKey = null;
                _cache = null;
            }
        }

        /// <summary>Reads the folders of the mode; only the solution folder itself is scanned.</summary>
        private SkillsInfo Scan(string mode, string solutionDirectory)
        {
            var skills = new List<SkillInfo>();
            var skipped = new List<SkippedSkill>();

            if (solutionDirectory == null || string.Equals(mode, SkillsMode.Off, StringComparison.Ordinal))
                return new SkillsInfo(mode, skills, skipped);

            foreach (string folderMode in GetFolderModes(mode))
            {
                string root = Path.Combine(solutionDirectory, FolderPathOf(folderMode).Replace('/', Path.DirectorySeparatorChar));

                try
                {
                    if (!_fileSystem.DirectoryExists(root))
                        continue;

                    string[] directories = _fileSystem.GetDirectories(root) ?? Array.Empty<string>();
                    Array.Sort(directories, StringComparer.OrdinalIgnoreCase);

                    foreach (string directory in directories)
                        AddSkill(root, directory, skills, skipped);
                }
                catch (Exception ex)
                {
                    InternalLogger.Warn($"Skills: cannot scan '{root}'", ex);
                    skipped.Add(new SkippedSkill(null, root, ex.Message));
                }
            }

            return new SkillsInfo(mode, skills, skipped);
        }

        /// <summary>Reads one skill folder; a broken or duplicate skill is reported instead of being used.</summary>
        private void AddSkill(string root, string directory, List<SkillInfo> skills, List<SkippedSkill> skipped)
        {
            string folderName = Path.GetFileName(directory);
            string file = Path.Combine(directory, SkillFileName);

            try
            {
                if (!_fileSystem.FileExists(file))
                    return;

                if (skills.Count >= MaxSkills)
                {
                    InternalLogger.Warn($"Skills: '{folderName}' is over the limit of {MaxSkills} skills");
                    skipped.Add(new SkippedSkill(folderName, directory, $"limit of {MaxSkills} skills reached"));
                    return;
                }

                string text = _fileSystem.ReadAllText(file) ?? string.Empty;
                SkillFrontmatter frontmatter = SkillFrontmatterParser.Parse(text);

                if (frontmatter.Error != null)
                {
                    InternalLogger.Warn($"Skills: '{folderName}' in '{directory}' is skipped: {frontmatter.Error}");
                    skipped.Add(new SkippedSkill(folderName, directory, frontmatter.Error));
                    return;
                }

                string name = string.IsNullOrWhiteSpace(frontmatter.Name) ? folderName : frontmatter.Name.Trim();

                foreach (var existing in skills)
                {
                    if (!string.Equals(existing.Name, name, StringComparison.OrdinalIgnoreCase))
                        continue;

                    InternalLogger.Warn($"Skills: '{name}' in '{directory}' is skipped, the one in '{existing.Folder}' is used");
                    skipped.Add(new SkippedSkill(name, directory, $"duplicate of {existing.Folder}"));
                    return;
                }

                string description = frontmatter.Description;

                if (description != null && description.Length > MaxDescriptionLength)
                {
                    InternalLogger.Warn($"Skills: the description of '{name}' is cut to {MaxDescriptionLength} characters");
                    description = description.Substring(0, MaxDescriptionLength);
                }

                bool large = text.Length > LargeSkillCharacters;

                if (large)
                    InternalLogger.Warn($"Skills: '{name}' is large ({text.Length} characters), its whole text is sent on every call");

                skills.Add(new SkillInfo(name, description, directory, frontmatter.Body, text.Length, large));
            }
            catch (Exception ex)
            {
                InternalLogger.Warn($"Skills: cannot read '{file}'", ex);
                skipped.Add(new SkippedSkill(folderName, directory, ex.Message));
            }
        }

        /// <summary>Folders of a mode; Auto gets every folder, so a skill of another tool is not lost.</summary>
        private static IEnumerable<string> GetFolderModes(string mode)
        {
            if (!string.Equals(mode, SkillsMode.Auto, StringComparison.Ordinal))
            {
                for (int index = 0; index < FolderModes.Length; index++)
                {
                    if (string.Equals(mode, FolderModes[index], StringComparison.Ordinal))
                        return new[] { FolderModes[index] };
                }

                return Array.Empty<string>();
            }

            return FolderModes;
        }

        /// <summary>Relative folder of a mode.</summary>
        private static string FolderPathOf(string mode)
        {
            for (int index = 0; index < FolderModes.Length; index++)
            {
                if (string.Equals(mode, FolderModes[index], StringComparison.Ordinal))
                    return FolderPaths[index];
            }

            return FolderPaths[0];
        }

        /// <summary>Folder of the open solution; null when none is open.</summary>
        private string GetSolutionDirectory()
        {
            try
            {
                string directory = _solutionDirectory();
                return string.IsNullOrWhiteSpace(directory) ? null : directory;
            }
            catch (Exception ex)
            {
                InternalLogger.Warn("Skills: cannot read the solution directory", ex);
                return null;
            }
        }

        /// <summary>Normalized mode from the settings; Off when they cannot be read.</summary>
        private string GetMode()
        {
            try
            {
                return SkillsMode.Normalize(_settingsManager.Current?.Skills);
            }
            catch (Exception ex)
            {
                InternalLogger.Warn("Skills: cannot read the skills setting", ex);
                return SkillsMode.Off;
            }
        }
    }
}
