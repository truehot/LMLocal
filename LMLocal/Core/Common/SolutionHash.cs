using System;
using System.Security.Cryptography;
using System.Text;

namespace LMLocal.Core.Common
{
    /// <summary>
    /// Name a solution folder gets in the per-solution data folders: the hex SHA-256 of its path, so the name does not depend on the solution's own name or the depth of its folder.
    /// </summary>
    internal static class SolutionHash
    {
        /// <summary>Characters of the digest used to name a chat history folder: 64 bits, far more than the number of solutions one machine holds.</summary>
        internal const int FolderNameLength = 16;

        /// <summary>
        /// Lowercase hex SHA-256 of the solution folder without its trailing separator; empty when the folder is unknown, so callers never build a folder name out of nothing.
        /// </summary>
        internal static string Compute(string solutionDirectory)
        {
            if (string.IsNullOrWhiteSpace(solutionDirectory))
                return string.Empty;

            using (var sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(solutionDirectory.TrimEnd('\\')));
                return BitConverter.ToString(hash).Replace("-", "").ToLowerInvariant();
            }
        }

        /// <summary>
        /// First <see cref="FolderNameLength"/> characters of <see cref="Compute"/>, the name of the chat history folder of that solution.
        /// </summary>
        internal static string ComputeFolderName(string solutionDirectory)
        {
            string hash = Compute(solutionDirectory);

            return hash.Length <= FolderNameLength ? hash : hash.Substring(0, FolderNameLength);
        }
    }
}
