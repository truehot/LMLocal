namespace LMLocal.Application.Abstractions.Ports
{
    /// <summary>Values of the "Project instructions" setting.</summary>
    public static class ProjectInstructionsMode
    {
        /// <summary>No file.</summary>
        public const string Off = "off";

        /// <summary>First file found, in the order lmlocal, agents, claude, copilot.</summary>
        public const string Auto = "auto";

        /// <summary><c>.lmlocal/instructions.md</c>.</summary>
        public const string LmLocal = "lmlocal";

        /// <summary><c>AGENTS.md</c>.</summary>
        public const string Agents = "agents";

        /// <summary><c>CLAUDE.md</c>, else <c>.claude/CLAUDE.md</c>.</summary>
        public const string Claude = "claude";

        /// <summary><c>.github/copilot-instructions.md</c>.</summary>
        public const string Copilot = "copilot";

        /// <summary>Every known value.</summary>
        public static readonly string[] Known = { Off, Auto, LmLocal, Agents, Claude, Copilot };

        /// <summary>Returns a known value; unknown or empty becomes <see cref="Auto"/>.</summary>
        public static string Normalize(string value)
        {
            string mode = value?.Trim().ToLowerInvariant();
            if (string.IsNullOrEmpty(mode))
                return Auto;

            foreach (var known in Known)
            {
                if (string.Equals(mode, known, System.StringComparison.Ordinal))
                    return known;
            }

            return Auto;
        }
    }

    /// <summary>Project instruction file found for the open solution and its text for the prompt.</summary>
    public sealed class ProjectInstructions
    {
        /// <summary>Creates the description; <paramref name="text"/> is null when <paramref name="error"/> is set.</summary>
        public ProjectInstructions(
            string fileName,
            string text,
            int originalLength,
            bool truncated,
            string error = null)
        {
            FileName = fileName;
            Text = text;
            OriginalLength = originalLength;
            Truncated = truncated;
            Error = error;
        }

        /// <summary>File name, e.g. <c>AGENTS.md</c>.</summary>
        public string FileName { get; }

        /// <summary>Text that goes into the prompt; null when the file cannot be used.</summary>
        public string Text { get; }

        /// <summary>Length of the file text before truncation.</summary>
        public int OriginalLength { get; }

        /// <summary>True when only the first part of the file is used.</summary>
        public bool Truncated { get; }

        /// <summary>Read error; null when the file was read.</summary>
        public string Error { get; }

        /// <summary>True when there is text to add to the prompt.</summary>
        public bool HasText => !string.IsNullOrEmpty(Text);
    }

    /// <summary>Finds and reads the project instruction file of the open solution.</summary>
    public interface IProjectInstructionsProvider
    {
        /// <summary>"Solution directory + mode" key; reads no files.</summary>
        string GetCurrentKey();

        /// <summary>Reads the file; null when there is nothing to add, never throws.</summary>
        ProjectInstructions Read();
    }
}
