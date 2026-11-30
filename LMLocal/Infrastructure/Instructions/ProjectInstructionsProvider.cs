using System;
using System.Collections.Generic;
using System.IO;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Core.Common;
using LMLocal.Infrastructure.Persistence;

namespace LMLocal.Infrastructure.Instructions
{
    /// <summary>Reads the instruction file, searching from the solution folder up to the folder with <c>.git</c>.</summary>
    internal sealed class ProjectInstructionsProvider : IProjectInstructionsProvider
    {
        /// <summary>Characters of the file that go into the prompt (about 10k tokens).</summary>
        internal const int MaxCharacters = 40000;

        /// <summary>Candidate files of each mode, in Auto priority order.</summary>
        private static readonly string[][] Candidates =
        {
            new[] { ".lmlocal/instructions.md" },
            new[] { "AGENTS.md" },
            new[] { "CLAUDE.md", ".claude/CLAUDE.md" },
            new[] { ".github/copilot-instructions.md" }
        };

        /// <summary>Modes of <see cref="Candidates"/>, in the same order.</summary>
        private static readonly string[] Modes =
        {
            ProjectInstructionsMode.LmLocal,
            ProjectInstructionsMode.Agents,
            ProjectInstructionsMode.Claude,
            ProjectInstructionsMode.Copilot
        };

        private readonly Func<string> _solutionDirectory;
        private readonly ISettingsManager _settingsManager;
        private readonly IFileSystem _fileSystem;

        public ProjectInstructionsProvider(
            Func<string> solutionDirectory,
            ISettingsManager settingsManager,
            IFileSystem fileSystem)
        {
            _solutionDirectory = solutionDirectory ?? throw new ArgumentNullException(nameof(solutionDirectory));
            _settingsManager = settingsManager ?? throw new ArgumentNullException(nameof(settingsManager));
            _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
        }

        /// <inheritdoc />
        public string GetCurrentKey()
        {
            return GetSolutionDirectory() + "|" + GetMode();
        }

        /// <inheritdoc />
        public ProjectInstructions Read()
        {
            string mode = GetMode();
            if (string.Equals(mode, ProjectInstructionsMode.Off, StringComparison.Ordinal))
                return null;

            string solutionDirectory = GetSolutionDirectory();
            if (string.IsNullOrEmpty(solutionDirectory))
                return null;

            string fullPath = null;

            try
            {
                fullPath = FindFile(solutionDirectory, mode);
                if (fullPath == null)
                    return null;

                string text = _fileSystem.ReadAllText(fullPath) ?? string.Empty;

                if (text.Length > 0 && text[0] == '\uFEFF')
                    text = text.Substring(1);

                text = text.Trim();
                if (text.Length == 0)
                    return null;

                int originalLength = text.Length;
                bool truncated = originalLength > MaxCharacters;

                if (truncated)
                    text = CutAtLineBoundary(text, MaxCharacters);

                return new ProjectInstructions(Path.GetFileName(fullPath), text, originalLength, truncated);
            }
            catch (Exception ex)
            {
                InternalLogger.Warn($"ProjectInstructions: cannot read '{fullPath ?? solutionDirectory}'", ex);
                return new ProjectInstructions(Path.GetFileName(fullPath), null, 0, false, ex.Message);
            }
        }

        /// <summary>First existing candidate; mode priority beats folder nearness in Auto.</summary>
        private string FindFile(string solutionDirectory, string mode)
        {
            List<string> roots = GetSearchRoots(solutionDirectory);

            foreach (var candidates in GetCandidates(mode))
            {
                foreach (var root in roots)
                {
                    foreach (var candidate in candidates)
                    {
                        string path = Path.Combine(root, candidate.Replace('/', Path.DirectorySeparatorChar));

                        if (_fileSystem.FileExists(path))
                            return path;
                    }
                }
            }

            return null;
        }

        /// <summary>Candidate files of a mode; Auto gets all of them.</summary>
        private static IEnumerable<string[]> GetCandidates(string mode)
        {
            if (!string.Equals(mode, ProjectInstructionsMode.Auto, StringComparison.Ordinal))
            {
                for (int index = 0; index < Modes.Length; index++)
                {
                    if (string.Equals(mode, Modes[index], StringComparison.Ordinal))
                        return new[] { Candidates[index] };
                }
            }

            return Candidates;
        }

        /// <summary>Solution folder and its parents up to the repository root; only the solution folder without one.</summary>
        private List<string> GetSearchRoots(string solutionDirectory)
        {
            var roots = new List<string> { solutionDirectory };
            string current = solutionDirectory;

            while (!IsRepositoryRoot(current))
            {
                string parent = Path.GetDirectoryName(current);

                if (string.IsNullOrEmpty(parent) || string.Equals(parent, current, StringComparison.OrdinalIgnoreCase))
                    return new List<string> { solutionDirectory };

                roots.Add(parent);
                current = parent;
            }

            return roots;
        }

        /// <summary>True when the folder holds <c>.git</c> (folder, or file of a worktree/submodule).</summary>
        private bool IsRepositoryRoot(string directory)
        {
            string git = Path.Combine(directory, ".git");
            return _fileSystem.FileExists(git) || _fileSystem.DirectoryExists(git);
        }

        /// <summary>Cuts the text at the last line break before the limit.</summary>
        private static string CutAtLineBoundary(string text, int limit)
        {
            int cut = limit;
            int lineBreak = text.LastIndexOf('\n', limit - 1);

            if (lineBreak > 0)
                cut = lineBreak;

            return text.Substring(0, cut).TrimEnd();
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
                InternalLogger.Warn("ProjectInstructions: cannot read the solution directory", ex);
                return null;
            }
        }

        /// <summary>Normalized mode from the settings; Off when they cannot be read.</summary>
        private string GetMode()
        {
            try
            {
                return ProjectInstructionsMode.Normalize(_settingsManager.Current?.ProjectInstructions);
            }
            catch (Exception ex)
            {
                InternalLogger.Warn("ProjectInstructions: cannot read the project instructions setting", ex);
                return ProjectInstructionsMode.Off;
            }
        }
    }
}
