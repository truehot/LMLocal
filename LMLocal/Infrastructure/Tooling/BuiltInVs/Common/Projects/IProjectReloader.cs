using System.Threading;
using System.Threading.Tasks;

namespace LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Projects
{
    /// <summary>What Visual Studio holds for a file written on disk by a tool.</summary>
    internal enum ProjectReloadCheck
    {
        NotAProject,
        Solution,
        NotLoaded,
        HasUnsavedChanges,
        Loaded
    }

    /// <summary>Keeps the project Visual Studio keeps in memory in step with a write to its file on disk.</summary>
    internal interface IProjectReloader
    {
        /// <summary>What Visual Studio holds for the file: a loaded project, with or without unsaved changes, the solution, or nothing.</summary>
        Task<ProjectReloadCheck> CheckAsync(string absolutePath, CancellationToken cancellationToken);

        /// <summary>Unsaved changes of the loaded project whatever its file extension; false when it is not loaded.</summary>
        Task<bool> HasUnsavedChangesAsync(string absolutePath, CancellationToken cancellationToken);

        /// <summary>Reloads the project from disk; false when it is not loaded or the reload failed.</summary>
        Task<bool> ReloadAsync(string absolutePath, CancellationToken cancellationToken);
    }
}
