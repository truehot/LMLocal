using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Core.Common;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.Persistence;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Snapshot.Infrastructure;
using Newtonsoft.Json;

namespace LMLocal.Infrastructure.Tooling.BuiltInVs.Snapshot
{
    internal interface ISnapshotManager
    {
        event Func<IReadOnlyList<SnapshotFileChange>, Task> SnapshotChangedAsync;

        /// <summary>Brings the loaded manifest to the current workspace: loads the one of that workspace, or clears the state when nothing is open; always announces the current list of changes.</summary>
        Task LoadSnapshotAsync(CancellationToken cancellationToken = default);
        Task<IReadOnlyList<string>> GetChangedFilesAsync(CancellationToken cancellationToken = default);
        Task<IReadOnlyList<SnapshotFileChange>> GetChangedFilesWithStatusAsync(CancellationToken cancellationToken = default);
        Task SnapshotFileAsync(string absolutePath, SnapshotChangeStatus changeStatus, CancellationToken cancellationToken = default);
        Task RollbackAllAsync(CancellationToken cancellationToken = default);
        Task RollbackFilesAsync(IEnumerable<string> relativePaths, CancellationToken cancellationToken = default);
        Task CommitAllAsync(CancellationToken cancellationToken = default);
        Task CommitFilesAsync(IEnumerable<string> relativePaths, CancellationToken cancellationToken = default);
        /// <summary>Both sides of one changed file, always of the same workspace; null when it is not a pending change of the open workspace.</summary>
        Task<SnapshotFilePaths> GetFilePathsAsync(string relativePath, CancellationToken cancellationToken = default);
        string GetCurrentFilePath(string relativePath);
        string GetTmpDirectoryPath();
        Task BeginBatchAsync(CancellationToken cancellationToken = default);
        Task EndBatchAsync(CancellationToken cancellationToken = default);
        Task CancelBatchAsync(CancellationToken cancellationToken = default);
        bool IsBatchActive { get; }
    }

    internal sealed class SnapshotManager : ISnapshotManager, IDisposable
    {
        private readonly IWorkspaceContext _workspace;
        private readonly IPathResolver _pathResolver;
        private readonly IFileSystem _fileSystem;
        private readonly ISnapshotPathsFactory _pathsFactory;
        private readonly IFileLockManager _lockManager;
        private readonly ISearchResultCache _searchCache;

        private readonly AsyncLock _lock = new AsyncLock();

        // The workspace the loaded manifest belongs to: the manifest of another workspace is never written or cleared as the current one.
        private WorkspaceInfo _manifestWorkspace;
        private SnapshotPaths _paths;
        private SnapshotManifestInfo _manifest;
        private bool _manifestDirty;

        private readonly Dictionary<string, SnapshotFileChange> _pendingChanges = new Dictionary<string, SnapshotFileChange>(StringComparer.OrdinalIgnoreCase);

        private readonly HashSet<string> _batchPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private bool _isBatching;

        public event Func<IReadOnlyList<SnapshotFileChange>, Task> SnapshotChangedAsync;

        public SnapshotManager(
            IWorkspaceContext workspace,
            IPathResolver pathResolver,
            IFileSystem fileSystem,
            ISnapshotPathsFactory pathsFactory,
            IFileLockManager lockManager,
            ISearchResultCache searchCache)
        {
            _workspace = workspace ?? throw new ArgumentNullException(nameof(workspace));
            _pathResolver = pathResolver ?? throw new ArgumentNullException(nameof(pathResolver));
            _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
            _pathsFactory = pathsFactory ?? throw new ArgumentNullException(nameof(pathsFactory));
            _lockManager = lockManager ?? throw new ArgumentNullException(nameof(lockManager));
            _searchCache = searchCache ?? throw new ArgumentNullException(nameof(searchCache));
        }

        public async Task LoadSnapshotAsync(CancellationToken ct = default)
        {
            IReadOnlyList<SnapshotFileChange> filesToNotify;

            using (await _lock.LockAsync(ct).ConfigureAwait(false))
            {
                await SwitchToCurrentWorkspaceAsync(ct).ConfigureAwait(false);

                filesToNotify = _pendingChanges.Values.ToList().AsReadOnly();
            }

            NotifyChanged(filesToNotify);
        }

        /// <summary>Saves the unwritten changes of the previous workspace and loads the current one; false when its manifest is already loaded. The caller holds the lock.</summary>
        private async Task<bool> SwitchToCurrentWorkspaceAsync(CancellationToken ct)
        {
            var workspace = _workspace.Current;

            if (_manifest != null && ReferenceEquals(_manifestWorkspace, workspace))
                return false;

            if (_manifest != null)
                await SaveManifestIfDirtyAsync(ct).ConfigureAwait(false);

            ClearState();

            if (!workspace.IsOpen)
                return true;

            var paths = _pathsFactory.Create(workspace);
            if (paths == null)
                return true;

            EnsureDirectories(paths);

            SnapshotManifestInfo manifest = null;

            if (_fileSystem.FileExists(paths.ManifestPath))
            {
                try
                {
                    manifest = await LoadManifestFromDiskAsync(paths.ManifestPath, ct).ConfigureAwait(false);

                    // The manifest is found by the hash of this root; an old one may still hold a drive root as "D:", the current folder of that drive.
                    manifest.SolutionRoot = workspace.RootDirectory;
                }
                catch (Exception ex) when (ex is JsonException || ex is InvalidDataException)
                {
                    InternalLogger.Error("Failed to parse snapshot manifest. Archiving corrupted data.", ex);
                    ArchiveCorrupted(paths.SnapshotDir);
                    paths = _pathsFactory.Create(workspace);
                    if (paths == null)
                        return true;
                    EnsureDirectories(paths);
                }
            }

            if (manifest == null)
            {
                manifest = CreateNewManifest(workspace);
                await SaveManifestAsync(paths.ManifestPath, manifest, ct).ConfigureAwait(false);
            }

            _paths = paths;
            _manifest = manifest;
            _manifestWorkspace = workspace;

            foreach (var entry in manifest.Files)
            {
                string status;
                if (entry.ExistedAtSnapshot)
                {
                    string absPath = Path.Combine(manifest.SolutionRoot, entry.RelativePath);
                    status = _fileSystem.FileExists(absPath) ? "modified" : "deleted";
                }
                else
                {
                    status = "created";
                }

                _pendingChanges[entry.RelativePath] = new SnapshotFileChange
                {
                    RelativePath = entry.RelativePath,
                    Status = status
                };
            }

            return true;
        }

        public async Task<IReadOnlyList<string>> GetChangedFilesAsync(CancellationToken ct = default)
        {
            using (await _lock.LockAsync(ct).ConfigureAwait(false))
            {
                var files = _manifest?.Files?.Select(f => f.RelativePath).ToList() ?? new List<string>();
                return files.AsReadOnly();
            }
        }

        public async Task<IReadOnlyList<SnapshotFileChange>> GetChangedFilesWithStatusAsync(CancellationToken ct = default)
        {
            using (await _lock.LockAsync(ct).ConfigureAwait(false))
            {
                return _pendingChanges.Values.ToList().AsReadOnly();
            }
        }

        public async Task<SnapshotFilePaths> GetFilePathsAsync(string relativePath, CancellationToken ct = default)
        {
            using (await _lock.LockAsync(ct).ConfigureAwait(false))
            {
                if (string.IsNullOrEmpty(relativePath) || _paths == null || _manifest == null)
                    return null;

                if (!ReferenceEquals(_manifestWorkspace, _workspace.Current))
                    return null;

                if (!IsValidRelativePath(relativePath, _manifest.SolutionRoot))
                    return null;

                var entry = _manifest.Files.Find(f => string.Equals(f.RelativePath, relativePath, StringComparison.OrdinalIgnoreCase));
                if (entry == null)
                    return null;

                string bakPath = _paths.GetBackupPath(entry.BackupId);
                return new SnapshotFilePaths(
                    _fileSystem.FileExists(bakPath) ? bakPath : null,
                    ResolveExistingFile(relativePath, _manifest.SolutionRoot));
            }
        }

        public string GetCurrentFilePath(string relativePath)
        {
            if (string.IsNullOrEmpty(relativePath))
                return null;

            var workspace = _workspace.Current;
            if (!workspace.IsOpen)
                return null;

            return ResolveExistingFile(relativePath, workspace.RootDirectory);
        }

        /// <summary>The absolute path of an existing file under <paramref name="rootDirectory"/>, otherwise null.</summary>
        private string ResolveExistingFile(string relativePath, string rootDirectory)
        {
            if (!_pathResolver.TryResolveFilePath(relativePath, rootDirectory, out string absolutePath))
                return null;
            if (!_pathResolver.IsPathInsideDirectory(absolutePath, rootDirectory))
                return null;
            if (!_fileSystem.FileExists(absolutePath))
                return null;

            return absolutePath;
        }

        public string GetTmpDirectoryPath()
        {
            using (_lock.Lock())
                return _paths?.TmpDirectory;
        }

        /// <summary>
        /// True while a snapshot batch is open.
        /// </summary>
        public bool IsBatchActive
        {
            get
            {
                using (_lock.Lock())
                    return _isBatching;
            }
        }

        public async Task SnapshotFileAsync(string absolutePath, SnapshotChangeStatus changeStatus, CancellationToken ct = default)
        {
            using (await _lock.LockAsync(ct).ConfigureAwait(false))
            {
                if (!_isBatching)
                    throw new InvalidOperationException("Cannot perform snapshot while a batch is not active.");

                if (_paths == null || _manifest == null || _manifestWorkspace == null || !ReferenceEquals(_manifestWorkspace, _workspace.Current))
                    throw new InvalidOperationException($"Cannot snapshot '{absolutePath}': no snapshot manifest is loaded for the current workspace.");

                string solutionDir = _manifest.SolutionRoot;

                if (!_pathResolver.IsPathInsideDirectory(absolutePath, solutionDir))
                    throw new InvalidOperationException($"File '{absolutePath}' is outside the workspace directory.");

                if (!_pathResolver.TryGetRelativePath(absolutePath, solutionDir, out string relativePath))
                    throw new InvalidOperationException($"Cannot compute relative path for '{absolutePath}'.");

                var existingEntry = _manifest.Files.Find(f => string.Equals(f.RelativePath, relativePath, StringComparison.OrdinalIgnoreCase));
                if (existingEntry == null)
                {
                    bool fileExists = _fileSystem.FileExists(absolutePath);

                    if (fileExists)
                    {
                        var backupId = Guid.NewGuid();
                        string bakPath = _paths.GetBackupPath(backupId);
                        _fileSystem.EnsureDirectoryExistsForFile(bakPath);
                        await _fileSystem.CopyFileAsync(absolutePath, bakPath, ct).ConfigureAwait(false);

                        var (Length, LastWriteTimeUtc) = _fileSystem.GetFileInfo(absolutePath);
                        _manifest.Files.Add(new SnapshotFileEntry
                        {
                            RelativePath = relativePath,
                            BackupId = backupId,
                            ExistedAtSnapshot = true,
                            FileSize = Length,
                            LastWriteTimeUtc = LastWriteTimeUtc
                        });
                    }
                    else
                    {
                        _manifest.Files.Add(new SnapshotFileEntry
                        {
                            RelativePath = relativePath,
                            BackupId = Guid.NewGuid(),
                            ExistedAtSnapshot = false,
                            FileSize = 0,
                            LastWriteTimeUtc = DateTime.MinValue
                        });
                    }

                    _manifestDirty = true;
                }

                string statusStr;
                switch (changeStatus)
                {
                    case SnapshotChangeStatus.BeforeCreate:
                        statusStr = "created";
                        break;
                    case SnapshotChangeStatus.BeforeDelete:
                        statusStr = "deleted";
                        break;
                    case SnapshotChangeStatus.BeforeModify:
                        if (existingEntry != null && !existingEntry.ExistedAtSnapshot)
                            statusStr = "created";
                        else
                            statusStr = "modified";
                        break;
                    default:
                        statusStr = "modified";
                        break;
                }

                _pendingChanges[relativePath] = new SnapshotFileChange
                {
                    RelativePath = relativePath,
                    Status = statusStr
                };

                _batchPaths.Add(relativePath);
            }
        }

        public async Task BeginBatchAsync(CancellationToken ct = default)
        {
            IReadOnlyList<SnapshotFileChange> filesToNotify = null;

            // One lock for both: an accept or a rollback in between would drop the manifest and leave the batch without one.
            using (await _lock.LockAsync(ct).ConfigureAwait(false))
            {
                if (await SwitchToCurrentWorkspaceAsync(ct).ConfigureAwait(false))
                    filesToNotify = _pendingChanges.Values.ToList().AsReadOnly();

                _batchPaths.Clear();
                _isBatching = true;
            }

            if (filesToNotify != null)
                NotifyChanged(filesToNotify);
        }

        public async Task EndBatchAsync(CancellationToken ct = default)
        {
            IReadOnlyList<SnapshotFileChange> filesToNotify;

            using (await _lock.LockAsync(ct).ConfigureAwait(false))
            {
                if (_manifest != null && _paths != null)
                {
                    var toRemove = new List<SnapshotFileEntry>();
                    foreach (string relPath in _batchPaths)
                    {
                        var entry = _manifest.Files.Find(f => string.Equals(f.RelativePath, relPath, StringComparison.OrdinalIgnoreCase));
                        if (entry == null) continue;

                        string absolutePath = Path.Combine(_manifest.SolutionRoot, relPath);

                        if (!entry.ExistedAtSnapshot && !_fileSystem.FileExists(absolutePath))
                        {
                            string bakPath = _paths.GetBackupPath(entry.BackupId);
                            if (_fileSystem.FileExists(bakPath))
                                _fileSystem.Delete(bakPath);
                            toRemove.Add(entry);
                            _pendingChanges.Remove(relPath);
                            continue;
                        }

                        if (entry.ExistedAtSnapshot && _fileSystem.FileExists(absolutePath))
                        {
                            string bakPath = _paths.GetBackupPath(entry.BackupId);
                            if (_fileSystem.FileExists(bakPath))
                            {
                                var (Length, LastWriteTimeUtc) = _fileSystem.GetFileInfo(absolutePath);
                                var bakFi = _fileSystem.GetFileInfo(bakPath);
                                if (Length == bakFi.Length && LastWriteTimeUtc == bakFi.LastWriteTimeUtc)
                                {
                                    _fileSystem.Delete(bakPath);
                                    toRemove.Add(entry);
                                    _pendingChanges.Remove(relPath);
                                    continue;
                                }
                            }
                        }
                    }

                    foreach (var entry in toRemove)
                        _manifest.Files.Remove(entry);

                    if (toRemove.Count > 0)
                        _manifestDirty = true;
                }

                _batchPaths.Clear();
                _isBatching = false;

                await SaveManifestIfDirtyAsync(ct).ConfigureAwait(false);
                filesToNotify = _pendingChanges.Values.ToList().AsReadOnly();
            }

            NotifyChanged(filesToNotify);
        }

        public async Task CancelBatchAsync(CancellationToken ct = default)
        {
            using (await _lock.LockAsync(ct).ConfigureAwait(false))
            {
                if (!_isBatching)
                    return;

                _batchPaths.Clear();
                _isBatching = false;
            }
        }

        public async Task RollbackAllAsync(CancellationToken ct = default)
        {
            List<Exception> errors;
            IReadOnlyList<SnapshotFileChange> remaining;

            using (await _lock.LockAsync(ct).ConfigureAwait(false))
            {
                if (_isBatching)
                    throw new InvalidOperationException("Cannot perform rollback while a batch is active. Call EndBatchAsync first.");

                if (_manifest == null || _paths == null || _manifest.Files.Count == 0)
                    return;

                string solutionDir = _manifest.SolutionRoot;
                var entriesWithBak = _manifest.Files
                    .Select(entry => (entry, _paths.GetBackupPath(entry.BackupId)))
                    .ToList();

                errors = new List<Exception>();

                var processed = new List<SnapshotFileEntry>();
                foreach (var (entry, bakPath) in entriesWithBak)
                {
                    try
                    {
                        await RollbackOneAsync(entry, solutionDir, bakPath, ct).ConfigureAwait(false);
                        processed.Add(entry);
                    }
                    catch (Exception ex)
                    {
                        InternalLogger.Error($"RollbackAll error for '{entry.RelativePath}'", ex);
                        errors.Add(new Exception($"Failed to rollback '{entry.RelativePath}': {ex.Message}", ex));
                    }
                }

                _searchCache.Clear();
                RemoveEntries(processed);
                await CleanupAsync().ConfigureAwait(false);
                remaining = _pendingChanges.Values.ToList().AsReadOnly();
            }

            NotifyChanged(remaining);

            if (errors.Count > 0)
                throw new AggregateException("RollbackAll completed with errors.", errors);
        }

        public async Task RollbackFilesAsync(IEnumerable<string> relativePaths, CancellationToken ct = default)
        {
            List<Exception> errors;
            IReadOnlyList<SnapshotFileChange> remaining = null;

            using (await _lock.LockAsync(ct).ConfigureAwait(false))
            {
                if (_isBatching)
                    throw new InvalidOperationException("Cannot perform rollback while a batch is active. Call EndBatchAsync first.");

                string solutionDir = _manifest?.SolutionRoot;
                errors = new List<Exception>();
                var validPaths = new List<string>();

                foreach (string rel in relativePaths)
                {
                    if (IsValidRelativePath(rel, solutionDir))
                        validPaths.Add(rel);
                    else
                        errors.Add(new ArgumentException($"Path '{rel}' is not inside the workspace."));
                }

                if (validPaths.Count == 0)
                {
                    if (errors.Count > 0)
                        throw new AggregateException("RollbackFiles completed with errors.", errors);

                    return;
                }

                if (_manifest == null || _paths == null || _manifest.Files.Count == 0)
                    return;

                var entriesToRollback = validPaths
                    .Select(p => _manifest.Files.Find(f => string.Equals(f.RelativePath, p, StringComparison.OrdinalIgnoreCase)))
                    .Where(e => e != null)
                    .Select(e => (e, _paths.GetBackupPath(e.BackupId)))
                    .ToList();

                var processed = new List<SnapshotFileEntry>();
                foreach (var (entry, bakPath) in entriesToRollback)
                {
                    try
                    {
                        await RollbackOneAsync(entry, solutionDir, bakPath, ct).ConfigureAwait(false);
                        processed.Add(entry);
                    }
                    catch (Exception ex)
                    {
                        InternalLogger.Error($"RollbackFiles error for '{entry.RelativePath}'", ex);
                        errors.Add(new Exception($"Failed to rollback '{entry.RelativePath}': {ex.Message}", ex));
                    }
                }

                _searchCache.Clear();
                RemoveEntries(processed);
                await CleanupAsync().ConfigureAwait(false);
                remaining = _pendingChanges.Values.ToList().AsReadOnly();
            }

            NotifyChanged(remaining);

            if (errors.Count > 0)
                throw new AggregateException("RollbackFiles completed with errors.", errors);
        }

        public async Task CommitAllAsync(CancellationToken ct = default)
        {
            List<Exception> errors;
            IReadOnlyList<SnapshotFileChange> remaining;

            using (await _lock.LockAsync(ct).ConfigureAwait(false))
            {
                if (_isBatching)
                    throw new InvalidOperationException("Cannot perform commit while a batch is active. Call EndBatchAsync first.");

                if (_manifest == null || _paths == null || _manifest.Files.Count == 0)
                    return;

                var entriesWithBak = _manifest.Files
                    .Select(entry => (entry, _paths.GetBackupPath(entry.BackupId)))
                    .ToList();

                errors = new List<Exception>();

                var processed = new List<SnapshotFileEntry>();
                foreach (var (entry, bakPath) in entriesWithBak)
                {
                    try
                    {
                        await CommitOneAsync(bakPath, ct).ConfigureAwait(false);
                        processed.Add(entry);
                    }
                    catch (Exception ex)
                    {
                        InternalLogger.Error($"CommitAll error for '{entry.RelativePath}'", ex);
                        errors.Add(new Exception($"Failed to commit '{entry.RelativePath}': {ex.Message}", ex));
                    }
                }

                RemoveEntries(processed);
                await CleanupAsync().ConfigureAwait(false);
                remaining = _pendingChanges.Values.ToList().AsReadOnly();
            }

            NotifyChanged(remaining);

            if (errors.Count > 0)
                throw new AggregateException("CommitAll completed with errors.", errors);
        }

        public async Task CommitFilesAsync(IEnumerable<string> relativePaths, CancellationToken ct = default)
        {
            List<Exception> errors;
            IReadOnlyList<SnapshotFileChange> remaining = null;

            using (await _lock.LockAsync(ct).ConfigureAwait(false))
            {
                if (_isBatching)
                    throw new InvalidOperationException("Cannot perform commit while a batch is active. Call EndBatchAsync first.");

                string solutionDir = _manifest?.SolutionRoot;
                errors = new List<Exception>();
                var validPaths = new List<string>();

                foreach (string rel in relativePaths)
                {
                    if (IsValidRelativePath(rel, solutionDir))
                        validPaths.Add(rel);
                    else
                        errors.Add(new ArgumentException($"Path '{rel}' is not inside the workspace."));
                }

                if (validPaths.Count == 0)
                {
                    if (errors.Count > 0)
                        throw new AggregateException("CommitFiles completed with errors.", errors);

                    return;
                }

                if (_manifest == null || _paths == null || _manifest.Files.Count == 0)
                    return;

                var entriesToCommit = validPaths
                    .Select(p => _manifest.Files.Find(f => string.Equals(f.RelativePath, p, StringComparison.OrdinalIgnoreCase)))
                    .Where(e => e != null)
                    .Select(e => (e, _paths.GetBackupPath(e.BackupId)))
                    .ToList();

                var processed = new List<SnapshotFileEntry>();
                foreach (var (entry, bakPath) in entriesToCommit)
                {
                    try
                    {
                        await CommitOneAsync(bakPath, ct).ConfigureAwait(false);
                        processed.Add(entry);
                    }
                    catch (Exception ex)
                    {
                        InternalLogger.Error($"CommitFiles error for '{entry.RelativePath}'", ex);
                        errors.Add(new Exception($"Failed to commit '{entry.RelativePath}': {ex.Message}", ex));
                    }
                }

                RemoveEntries(processed);
                await CleanupAsync().ConfigureAwait(false);
                remaining = _pendingChanges.Values.ToList().AsReadOnly();
            }

            NotifyChanged(remaining);

            if (errors.Count > 0)
                throw new AggregateException("CommitFiles completed with errors.", errors);
        }

        private async Task RollbackOneAsync(SnapshotFileEntry entry, string solutionDir, string bakPath, CancellationToken ct)
        {
            string originalPath = Path.Combine(solutionDir, entry.RelativePath);

            await _lockManager.WaitAsync(originalPath, ct).ConfigureAwait(false);
            try
            {
                if (entry.ExistedAtSnapshot)
                {
                    if (!_fileSystem.FileExists(bakPath))
                        throw new InvalidOperationException($"Backup missing for '{entry.RelativePath}', cannot rollback.");

                    await _fileSystem.CopyFileAsync(bakPath, originalPath, ct).ConfigureAwait(false);
                    if (_fileSystem.FileExists(bakPath))
                        _fileSystem.Delete(bakPath);
                }
                else
                {
                    if (_fileSystem.FileExists(originalPath))
                        _fileSystem.Delete(originalPath);

                    if (_fileSystem.FileExists(bakPath))
                        _fileSystem.Delete(bakPath);
                }
            }
            finally
            {
                _lockManager.Release(originalPath);
            }
        }

        private async Task CommitOneAsync(string bakPath, CancellationToken ct)
        {
            await _lockManager.WaitAsync(bakPath, ct).ConfigureAwait(false);
            try
            {
                if (_fileSystem.FileExists(bakPath))
                    _fileSystem.Delete(bakPath);
            }
            finally
            {
                _lockManager.Release(bakPath);
            }
        }

        private async Task<SnapshotManifestInfo> LoadManifestFromDiskAsync(string manifestPath, CancellationToken ct)
        {
            string json = await _fileSystem.ReadAllTextAsync(manifestPath, ct).ConfigureAwait(false);
            return json.FromJson<SnapshotManifestInfo>() ?? throw new InvalidDataException("Manifest deserialized to null");
        }

        private async Task SaveManifestAsync(string manifestPath, SnapshotManifestInfo manifest, CancellationToken ct)
        {
            string json = JsonConvert.SerializeObject(manifest, Formatting.Indented);
            byte[] data = Encoding.UTF8.GetBytes(json);
            string tmpPath = manifestPath + ".tmp";

            await _fileSystem.WriteAllBytesAsync(tmpPath, data, ct).ConfigureAwait(false);
            _fileSystem.ReplaceOrCreate(tmpPath, manifestPath);
        }

        private async Task SaveManifestIfDirtyAsync(CancellationToken ct)
        {
            if (!_manifestDirty || _manifest == null || _paths == null)
                return;
            await SaveManifestAsync(_paths.ManifestPath, _manifest, ct).ConfigureAwait(false);
            _manifestDirty = false;
        }

        /// <summary>Manifest of a workspace that has none yet: its root is the workspace root the manifest is found by.</summary>
        private static SnapshotManifestInfo CreateNewManifest(WorkspaceInfo workspace)
        {
            return new SnapshotManifestInfo
            {
                SolutionRoot = workspace.RootDirectory,
                CreatedAt = DateTime.UtcNow,
                Files = new List<SnapshotFileEntry>()
            };
        }

        private void ArchiveCorrupted(string snapshotDir)
        {
            if (!Directory.Exists(snapshotDir))
                return;

            string timestamp = DateTime.UtcNow.ToString("yyyyMMdd_HHmmss");
            string archiveDir = snapshotDir + "_corrupted_" + timestamp;
            Directory.Move(snapshotDir, archiveDir);
            InternalLogger.Info($"Archived corrupted snapshot to {archiveDir}");
        }

        /// <summary>Drops the entries an operation finished with; one that failed stays with its backup, so the operation can be repeated.</summary>
        private void RemoveEntries(List<SnapshotFileEntry> processed)
        {
            foreach (var entry in processed)
            {
                _manifest.Files.Remove(entry);
                _pendingChanges.Remove(entry.RelativePath);
            }

            if (processed.Count > 0)
                _manifestDirty = true;
        }

        /// <summary>Saves the manifest, or removes the snapshot directory and drops the state when no files are left; not cancellable, because the files are already changed.</summary>
        private async Task CleanupAsync()
        {
            if (_manifest.Files.Count > 0)
            {
                await SaveManifestIfDirtyAsync(CancellationToken.None).ConfigureAwait(false);
                return;
            }

            var paths = _paths;
            ClearState();

            try
            {
                // The manifest goes first: a directory that is only partly removed must not bring its entries back.
                _fileSystem.Delete(paths.ManifestPath);
                await Task.Run(() => Directory.Delete(paths.SnapshotDir, recursive: true)).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                InternalLogger.Warn($"Cannot remove the snapshot directory '{paths.SnapshotDir}'", ex);
            }
        }

        private void ClearState()
        {
            _manifest = null;
            _manifestWorkspace = null;
            _paths = null;
            _manifestDirty = false;
            _pendingChanges.Clear();
            _batchPaths.Clear();
            _isBatching = false;
        }

        private void NotifyChanged(IReadOnlyList<SnapshotFileChange> changes)
        {
            var handlers = SnapshotChangedAsync;
            if (handlers != null)
                _ = handlers.Invoke(changes ?? Array.Empty<SnapshotFileChange>());
        }

        private void EnsureDirectories(SnapshotPaths paths)
        {
            if (!Directory.Exists(paths.SnapshotDir))
                Directory.CreateDirectory(paths.SnapshotDir);
            if (!Directory.Exists(paths.FilesDirectory))
                Directory.CreateDirectory(paths.FilesDirectory);
            if (!Directory.Exists(paths.TmpDirectory))
                Directory.CreateDirectory(paths.TmpDirectory);
        }

        private bool IsValidRelativePath(string relativePath, string rootDirectory)
        {
            if (string.IsNullOrEmpty(relativePath)) return false;
            if (Path.IsPathRooted(relativePath)) return false;
            if (relativePath.Contains("..")) return false;
            if (relativePath.Contains(':')) return false;

            if (string.IsNullOrEmpty(rootDirectory))
                return true;

            if (!_pathResolver.TryResolveFilePath(relativePath, rootDirectory, out string absolutePath))
                return false;
            if (!_pathResolver.IsPathInsideDirectory(absolutePath, rootDirectory))
                return false;

            return true;
        }

        public void Dispose()
        {
            _lock?.Dispose();
        }
    }
}
