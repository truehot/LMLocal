using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Core.Common;
using LMLocal.Infrastructure.Persistence;

namespace LMLocal.Infrastructure.Tooling.BuiltInVs.Common
{
    /// <summary>
    /// Opens files that were created or modified by a built-in tool directly in the Visual Studio editor,
    /// when the corresponding setting (OpenToolFilesInEditor) is enabled.
    /// </summary>
    internal interface IToolFileOpener
    {
        /// <summary>
        /// Tries to open the file affected by the tool result in the editor. Never throws.
        /// </summary>
        Task TryOpenEditedFileAsync(string toolName, object result);
    }

    /// <summary>
    /// Opt-in: only results implementing <see cref="IToolFileOpenResult"/> can open a file, and only when they report that the file was written.
    /// </summary>
    internal class ToolFileOpener : IToolFileOpener
    {
        private readonly ISettingsManager _settingsManager;
        private readonly IWorkspaceContext _workspace;
        private readonly IPathResolver _pathResolver;
        private readonly IFileSystem _fileSystem;
        private readonly Func<string, Task> _openFile;

        /// <summary>
        /// Opens each file through <paramref name="openFile"/>: the editor is the caller's choice, so this class holds no Visual Studio dependency.
        /// </summary>
        public ToolFileOpener(
            ISettingsManager settingsManager,
            IWorkspaceContext workspace,
            IPathResolver pathResolver,
            IFileSystem fileSystem,
            Func<string, Task> openFile)
        {
            _settingsManager = settingsManager ?? throw new ArgumentNullException(nameof(settingsManager));
            _workspace = workspace ?? throw new ArgumentNullException(nameof(workspace));
            _pathResolver = pathResolver ?? throw new ArgumentNullException(nameof(pathResolver));
            _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
            _openFile = openFile ?? throw new ArgumentNullException(nameof(openFile));
        }

        public async Task TryOpenEditedFileAsync(string toolName, object result)
        {
            try
            {
                IReadOnlyList<string> files = FilesToOpen(result);
                if (files.Count == 0 || !IsOpenInEditorEnabled())
                    return;

                string solutionDir = _workspace.Current.RootDirectory;
                if (string.IsNullOrEmpty(solutionDir))
                    return;

                foreach (string filePath in files)
                {
                    if (!_pathResolver.TryResolveFilePath(filePath, solutionDir, out string absolutePath))
                        continue;

                    if (!_fileSystem.FileExists(absolutePath))
                        continue;

                    await _openFile(absolutePath).ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                InternalLogger.Warn($"Failed to open file of tool '{toolName}' in the editor", ex);
            }
        }

        /// <summary>
        /// The files the result says it wrote: several for a bulk write, one for the single contract, none otherwise.
        /// </summary>
        private static IReadOnlyList<string> FilesToOpen(object result)
        {
            if (result is IToolFilesOpenResult many)
                return many.FilesToOpen ?? (IReadOnlyList<string>)Array.Empty<string>();

            if (result is IToolFileOpenResult single && single.WroteFile && !string.IsNullOrEmpty(single.FileToOpen))
                return new[] { single.FileToOpen };

            return Array.Empty<string>();
        }

        private bool IsOpenInEditorEnabled()
        {
            try
            {
                return _settingsManager?.Current?.OpenToolFilesInEditor ?? false;
            }
            catch (InvalidOperationException)
            {
                return false;
            }
        }
    }
}
