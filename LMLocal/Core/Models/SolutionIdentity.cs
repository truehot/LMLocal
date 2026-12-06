namespace LMLocal.Core.Models
{
    /// <summary>
    /// A solution a log entry belongs to: named after its file when the file was recorded, after its folder otherwise.
    /// </summary>
    public sealed class SolutionIdentity
    {
        /// <summary>Value the solution is grouped by: the full file path when known, the folder path otherwise.</summary>
        public string Key { get; set; }

        /// <summary>Name shown on the card and in the row: the file name without extension, or the folder name.</summary>
        public string Name { get; set; }

        /// <summary>Full path shown in the tooltip: the file when known, the folder otherwise.</summary>
        public string Path { get; set; }

        /// <summary>Folder the solution lives in, used to tell two clones that share a file name apart.</summary>
        public string Folder { get; set; }
    }
}
