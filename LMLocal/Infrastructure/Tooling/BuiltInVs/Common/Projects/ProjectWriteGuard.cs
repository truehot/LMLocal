using System;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Core.Common;
using LMLocal.Core.Models;
using Microsoft.VisualStudio.Threading;

namespace LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Projects
{
    /// <summary>
    /// Project-file protocol of the write tools: after a write the project is reloaded in Visual Studio, like
    /// set_file_project_status does, and the answer says what Visual Studio sees.
    /// </summary>
    internal static class ProjectWriteGuard
    {
        internal const string ReloadedMessage = "Project reloaded in Visual Studio.";

        internal const string DiscardedChangesMessage =
            "The project had unsaved changes in Visual Studio; they were discarded because the project was reloaded from disk after this edit.";

        internal const string ReloadFailedMessage =
            "Visual Studio still uses the old project. Use set_file_project_status to add or remove files.";

        internal const string CancelledBeforeReloadMessage =
            "The edit was written, but the request was cancelled before the project was reloaded; Visual Studio may still use the old project.";

        internal const string SolutionNotReloadedMessage =
            "Visual Studio sees solution file edits only after the user reloads the solution; builds use the loaded solution until then.";

        internal const string NewFileNotInSolutionMessage =
            "Visual Studio does not see this file until the user adds it to the solution.";

        /// <summary>Reloads the project of a written file, unsaved changes or not, and returns the note for the answer; null when Visual Studio holds no copy of the file or the workspace is an open folder, which has no project to reload.</summary>
        public static async Task<string> NoteAfterWriteAsync(IProjectReloader projectReloader, string absolutePath, WorkspaceKind workspaceKind, CancellationToken cancellationToken)
        {
            if (projectReloader == null || workspaceKind == WorkspaceKind.Folder)
                return null;

            // The file is already written: neither a cancel nor a failure here may turn the answer into an error.
            try
            {
                return await ReloadAndDescribeAsync(projectReloader, absolutePath, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return CancelledBeforeReloadMessage;
            }
            catch (Exception ex)
            {
                InternalLogger.Warn($"ProjectWriteGuard: could not reload the project of '{absolutePath}' after the write", ex);
                return ReloadFailedMessage;
            }
            finally
            {
                // The project checks run on the UI thread and the awaits resume there; the rest of the tool and the chat must not.
                await TaskScheduler.Default;
            }
        }

        private static async Task<string> ReloadAndDescribeAsync(IProjectReloader projectReloader, string absolutePath, CancellationToken cancellationToken)
        {
            ProjectReloadCheck check = await projectReloader.CheckAsync(absolutePath, cancellationToken).ConfigureAwait(false);

            if (check == ProjectReloadCheck.Solution)
                return SolutionNotReloadedMessage;

            if (check != ProjectReloadCheck.Loaded && check != ProjectReloadCheck.HasUnsavedChanges)
                return null;

            bool reloaded = await projectReloader.ReloadAsync(absolutePath, cancellationToken).ConfigureAwait(false);
            if (!reloaded)
                return ReloadFailedMessage;

            return check == ProjectReloadCheck.HasUnsavedChanges ? Append(ReloadedMessage, DiscardedChangesMessage) : ReloadedMessage;
        }

        /// <summary>Note for a newly created project or solution file, which no build can see yet; null for any other file and for an open folder, where no solution exists.</summary>
        public static string DescribeNewFile(string absolutePath, WorkspaceKind workspaceKind)
        {
            if (workspaceKind == WorkspaceKind.Folder)
                return null;

            return ProjectFileKinds.Resolve(absolutePath) == ProjectFileKind.None ? null : NewFileNotInSolutionMessage;
        }

        /// <summary>Appends a note to the text the response already carries.</summary>
        public static string Append(string note, string text)
        {
            if (string.IsNullOrEmpty(text))
                return note;

            return string.IsNullOrEmpty(note) ? text : note + " " + text;
        }
    }
}
