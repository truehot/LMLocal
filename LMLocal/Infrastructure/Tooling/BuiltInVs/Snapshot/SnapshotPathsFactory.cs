using System;
using System.IO;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Core.Common;
using LMLocal.Core.Models;

namespace LMLocal.Infrastructure.Tooling.BuiltInVs.Snapshot.Infrastructure
{
    /// <summary>
    /// Creates <see cref="SnapshotPaths"/> for a workspace.
    /// Paths are derived from <see cref="ISettingsManager"/> settings and a hash
    /// of the workspace root, guaranteeing stable isolation per workspace.
    /// </summary>
    internal interface ISnapshotPathsFactory
    {
        SnapshotPaths Create(WorkspaceInfo workspace);
        string ComputeSolutionHash(WorkspaceInfo workspace);
    }

    internal sealed class SnapshotPathsFactory : ISnapshotPathsFactory
    {
        private readonly ISettingsManager _settingsManager;

        public SnapshotPathsFactory(ISettingsManager settingsManager)
        {
            _settingsManager = settingsManager ?? throw new ArgumentNullException(nameof(settingsManager));
        }

        public SnapshotPaths Create(WorkspaceInfo workspace)
        {
            if (workspace == null || !workspace.IsOpen)
                return null;

            string solutionHash = ComputeSolutionHash(workspace);
            if (string.IsNullOrEmpty(solutionHash))
                return null;

            string appDataFolder = _settingsManager.LocalAppDataFolder ?? "LMLocal";
            string snapshotFolder = _settingsManager.SnapshotFolder ?? "Snapshots";
            string manifestFileName = _settingsManager.LocalSnapshotsFileName ?? "manifest.json";

            string snapshotDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                appDataFolder,
                snapshotFolder,
                solutionHash);

            string filesDirectory = Path.Combine(snapshotDir, "files");
            string tmpDirectory = Path.Combine(snapshotDir, "tmp");
            string manifestPath = Path.Combine(snapshotDir, manifestFileName);

            return new SnapshotPaths(snapshotDir, filesDirectory, tmpDirectory, manifestPath);
        }

        public string ComputeSolutionHash(WorkspaceInfo workspace)
        {
            if (workspace == null || !workspace.IsOpen || string.IsNullOrEmpty(workspace.RootDirectory))
                return string.Empty;

            return SolutionHash.Compute(workspace.RootDirectory);
        }
    }
}
