using System;
using System.Collections.Generic;

namespace LMLocal.Application.Abstractions.Ports
{
    /// <summary>Values of the "Skills" setting.</summary>
    public static class SkillsMode
    {
        /// <summary>No skills.</summary>
        public const string Off = "off";

        /// <summary>Every folder found: lmlocal, claude, copilot and agents.</summary>
        public const string Auto = "auto";

        /// <summary><c>.lmlocal/skills</c>.</summary>
        public const string LmLocal = "lmlocal";

        /// <summary><c>.claude/skills</c> of Claude Code.</summary>
        public const string Claude = "claude";

        /// <summary><c>.github/skills</c> of Copilot.</summary>
        public const string Copilot = "copilot";

        /// <summary><c>.agents/skills</c> of Codex.</summary>
        public const string Agents = "agents";

        /// <summary>Every known value.</summary>
        public static readonly string[] Known = { Off, Auto, LmLocal, Claude, Copilot, Agents };

        /// <summary>Returns a known value; unknown or empty becomes <see cref="Auto"/>.</summary>
        public static string Normalize(string value)
        {
            string mode = value?.Trim().ToLowerInvariant();
            if (string.IsNullOrEmpty(mode))
                return Auto;

            foreach (var known in Known)
            {
                if (string.Equals(mode, known, StringComparison.Ordinal))
                    return known;
            }

            return Auto;
        }
    }

    /// <summary>One skill found: the folder that holds SKILL.md and the text the model receives for it.</summary>
    public sealed class SkillInfo
    {
        /// <summary>Creates the description of a skill; <paramref name="body"/> is the SKILL.md text without its frontmatter.</summary>
        public SkillInfo(string name, string description, string folder, string body, int size, bool large)
        {
            Name = name ?? string.Empty;
            Description = description;
            Folder = folder;
            Body = body ?? string.Empty;
            Size = size;
            Large = large;
        }

        /// <summary>Name the user types after "/"; the frontmatter name or, when it is missing, the folder name.</summary>
        public string Name { get; }

        /// <summary>Short description for the "/" list; null when the file has none.</summary>
        public string Description { get; }

        /// <summary>Full path of the skill folder; the model reads the files next to SKILL.md from it.</summary>
        public string Folder { get; }

        /// <summary>Text of SKILL.md without the frontmatter; never truncated.</summary>
        public string Body { get; }

        /// <summary>Characters of the whole SKILL.md file.</summary>
        public int Size { get; }

        /// <summary>True when the file is longer than the size the specification recommends, so it costs context.</summary>
        public bool Large { get; }
    }

    /// <summary>A folder that looks like a skill but cannot be used, and why.</summary>
    public sealed class SkippedSkill
    {
        /// <summary>Creates the description of a skipped folder.</summary>
        public SkippedSkill(string name, string folder, string reason)
        {
            Name = name;
            Folder = folder;
            Reason = reason ?? string.Empty;
        }

        /// <summary>Folder name, or the frontmatter name when the file could be read that far.</summary>
        public string Name { get; }

        /// <summary>Full path of the folder.</summary>
        public string Folder { get; }

        /// <summary>Why the folder is not used, e.g. the position of a YAML error.</summary>
        public string Reason { get; }
    }

    /// <summary>Skills found for the open solution: the list, the skipped folders and the setting that was used.</summary>
    public sealed class SkillsInfo
    {
        /// <summary>Creates the result of a scan.</summary>
        public SkillsInfo(string mode, IReadOnlyList<SkillInfo> skills, IReadOnlyList<SkippedSkill> skipped)
        {
            Mode = mode;
            Skills = skills ?? Array.Empty<SkillInfo>();
            Skipped = skipped ?? Array.Empty<SkippedSkill>();
        }

        /// <summary>Normalized value of the setting the scan used.</summary>
        public string Mode { get; }

        /// <summary>Usable skills, in folder order; the first of two equal names wins.</summary>
        public IReadOnlyList<SkillInfo> Skills { get; }

        /// <summary>Folders that hold SKILL.md but could not be used.</summary>
        public IReadOnlyList<SkippedSkill> Skipped { get; }
    }

    /// <summary>Finds the skills of the open solution in the folders of the setting.</summary>
    public interface ISkillCatalog
    {
        /// <summary>Skills of the solution folder and of the mode; rescans when the solution or the mode changed.</summary>
        SkillsInfo GetSkills();

        /// <summary>Drops the cached scan, so the next <see cref="GetSkills"/> reads the folders again.</summary>
        void Refresh();
    }
}
