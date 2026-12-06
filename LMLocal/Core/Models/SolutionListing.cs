namespace LMLocal.Core.Models
{
    /// <summary>
    /// A solution that has sessions in the chat history: the folder its sessions live in, and the name and path its newest session recorded.
    /// </summary>
    public sealed class SolutionListing
    {
        /// <summary>Name of the folder that holds the sessions of the solution.</summary>
        public string Key { get; set; }

        /// <summary>Name the solution is shown with: the file name without extension, or the folder name when no file was recorded.</summary>
        public string Name { get; set; }

        /// <summary>Path the newest session recorded: the solution file, or the folder when the session started without one.</summary>
        public string Path { get; set; }
    }
}
