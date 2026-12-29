using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;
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
        /// <summary>Opens the snapshot batch the writes go into; <paramref name="requestId"/> is the request that changes the files (null for an edit outside a chat request), <paramref name="keepLastRequestOnly"/> accepts the changes of earlier requests once this one changes a file.</summary>
        Task BeginBatchAsync(string requestId, bool keepLastRequestOnly, CancellationToken cancellationToken = default);
        /// <summary>Opens the snapshot batch for a write that belongs to no chat request: earlier changes are not accepted and these cannot be rolled back by request.</summary>
        Task BeginBatchAsync(CancellationToken cancellationToken = default);
        Task EndBatchAsync(CancellationToken cancellationToken = default);
        /// <summary>Returns the files changed by <paramref name="requestId"/> to their state before it, so a replaced answer can discard them; the ones that fail keep their copies and their request, so the call can be repeated.</summary>
        Task RollbackRequestAsync(string requestId, CancellationToken cancellationToken = default);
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
        private readonly List<string> _supersededBackups = new List<string>();
        private string _batchRequestId;
        private bool _keepLastRequestOnly;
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
                UpdatePendingStatus(entry);

            return true;
        }

        public async Task<IReadOnlyList<string>> GetChangedFilesAsync(CancellationToken ct = default)
        {
            using (await _lock.LockAsync(ct).ConfigureAwait(false))
            {
                var files = _manifest?.Files?.Where(f => !f.ReturnedToOriginal).Select(f => f.RelativePath).ToList() ?? new List<string>();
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
                if (entry == null || entry.ReturnedToOriginal)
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

                // A file that left the list starts over with its present text, which the user may have edited since.
                SnapshotFileEntry entryToReplace = null;
                if (existingEntry != null && existingEntry.ReturnedToOriginal && !string.Equals(existingEntry.RequestId, _batchRequestId, StringComparison.Ordinal))
                {
                    entryToReplace = existingEntry;
                    existingEntry = null;
                }

                if (existingEntry == null)
                {
                    var entry = new SnapshotFileEntry
                    {
                        RelativePath = relativePath,
                        BackupId = Guid.NewGuid(),
                        ExistedAtSnapshot = _fileSystem.FileExists(absolutePath),
                        RequestId = _batchRequestId
                    };

                    if (entry.ExistedAtSnapshot)
                    {
                        await CopyToBackupAsync(absolutePath, entry.BackupId, ct).ConfigureAwait(false);
                        (entry.FileSize, entry.LastWriteTimeUtc) = _fileSystem.GetFileInfo(absolutePath);
                    }

                    if (entryToReplace != null)
                        DropEntry(entryToReplace, _supersededBackups);

                    _manifest.Files.Add(entry);
                    _manifestDirty = true;
                }
                else if (!string.IsNullOrEmpty(_batchRequestId) && !string.Equals(existingEntry.RequestId, _batchRequestId, StringComparison.Ordinal))
                {
                    await BeginRequestForEntryAsync(existingEntry, absolutePath, ct).ConfigureAwait(false);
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

        /// <summary>Opens the batch for a write that belongs to no chat request.</summary>
        public Task BeginBatchAsync(CancellationToken ct = default)
        {
            return BeginBatchAsync(null, false, ct);
        }

        public async Task BeginBatchAsync(string requestId, bool keepLastRequestOnly, CancellationToken ct = default)
        {
            IReadOnlyList<SnapshotFileChange> filesToNotify = null;

            // One lock for both: an accept or a rollback in between would drop the manifest and leave the batch without one.
            using (await _lock.LockAsync(ct).ConfigureAwait(false))
            {
                if (await SwitchToCurrentWorkspaceAsync(ct).ConfigureAwait(false))
                    filesToNotify = _pendingChanges.Values.ToList().AsReadOnly();

                _batchPaths.Clear();
                _supersededBackups.Clear();
                _batchRequestId = string.IsNullOrEmpty(requestId) ? null : requestId;
                _keepLastRequestOnly = keepLastRequestOnly;
                _isBatching = true;
            }

            if (filesToNotify != null)
                NotifyChanged(filesToNotify);
        }

        /// <summary>Closes the batch: drops the files the request did not change, accepts the changes of earlier requests when only the last one is kept, and saves the manifest before a copy is deleted; a manifest that cannot be saved leaves the earlier records and the new edits as they were, together with the copies.</summary>
        public async Task EndBatchAsync(CancellationToken ct = default)
        {
            IReadOnlyList<SnapshotFileChange> filesToNotify;
            ExceptionDispatchInfo saveError = null;

            using (await _lock.LockAsync(ct).ConfigureAwait(false))
            {
                var unusedBackups = new List<string>();
                bool manifestSaved = false;

                try
                {
                    if (_manifest != null && _paths != null)
                    {
                        var previousEntries = CloneEntries(_manifest.Files);

                        try
                        {
                            await CollectBatchAsync(unusedBackups).ConfigureAwait(false);

                            // The manifest goes first: the one on disk must not name a copy that is already deleted.
                            await SaveManifestIfDirtyAsync(ct).ConfigureAwait(false);
                            manifestSaved = true;
                        }
                        catch (Exception ex)
                        {
                            InternalLogger.Error("EndBatch: cannot save the snapshot manifest; the changes of the earlier requests stay", ex);
                            RestoreEntries(previousEntries);
                            saveError = ExceptionDispatchInfo.Capture(ex);
                        }
                    }
                }
                finally
                {
                    _batchPaths.Clear();
                    _supersededBackups.Clear();
                    _batchRequestId = null;
                    _keepLastRequestOnly = false;
                    _isBatching = false;

                    if (manifestSaved)
                        DeleteBackups(unusedBackups);
                }

                filesToNotify = _pendingChanges.Values.ToList().AsReadOnly();
            }

            NotifyChanged(filesToNotify);
            saveError?.Throw();
        }

        /// <summary>Applies the outcome of the batch to the manifest: drops the files the request did not change, accepts the changes of earlier requests when only the last one is kept, and frees the copies no longer needed.</summary>
        private async Task CollectBatchAsync(List<string> unusedBackups)
        {
            unusedBackups.AddRange(_supersededBackups);

            if (_manifest == null || _paths == null)
                return;

            string requestId = _batchRequestId;
            bool keepLastOnly = _keepLastRequestOnly && !string.IsNullOrEmpty(requestId);

            bool changedByRequest = false;

            foreach (string relPath in _batchPaths)
            {
                var entry = _manifest.Files.Find(f => string.Equals(f.RelativePath, relPath, StringComparison.OrdinalIgnoreCase));
                if (entry == null)
                    continue;

                string absolutePath = Path.Combine(_manifest.SolutionRoot, relPath);
                bool ofThisRequest = !string.IsNullOrEmpty(requestId) && string.Equals(entry.RequestId, requestId, StringComparison.Ordinal);

                if (ofThisRequest && entry.ExistedBeforeRequest.HasValue)
                {
                    var sinceRequest = await CompareWithCopyAsync(absolutePath, entry.ExistedBeforeRequest.Value, entry.PreviousBackupId).ConfigureAwait(false);
                    if (sinceRequest == CopyComparison.Same)
                    {
                        RevertRequestMark(entry, unusedBackups);
                        continue;
                    }

                    var sinceRollbackPoint = await CompareWithCopyAsync(absolutePath, entry.ExistedAtSnapshot, entry.BackupId).ConfigureAwait(false);
                    entry.ReturnedToOriginal = sinceRollbackPoint == CopyComparison.Same;
                    UpdatePendingStatus(entry);
                    _manifestDirty = true;
                    changedByRequest |= sinceRequest == CopyComparison.Different;
                    continue;
                }

                var comparison = await CompareWithCopyAsync(absolutePath, entry.ExistedAtSnapshot, entry.BackupId).ConfigureAwait(false);
                if (comparison == CopyComparison.Same)
                {
                    DropEntry(entry, unusedBackups);
                    continue;
                }

                UpdatePendingStatus(entry);
                changedByRequest |= ofThisRequest && comparison == CopyComparison.Different;
            }

            if (!changedByRequest)
                return;

            if (keepLastOnly)
            {
                foreach (var entry in _manifest.Files.ToList())
                {
                    if (!string.Equals(entry.RequestId, requestId, StringComparison.Ordinal))
                        DropEntry(entry, unusedBackups);
                }

                foreach (var entry in _manifest.Files)
                {
                    if (!entry.ExistedBeforeRequest.HasValue)
                        continue;

                    unusedBackups.Add(_paths.GetBackupPath(entry.BackupId));
                    entry.BackupId = entry.PreviousBackupId;
                    entry.ExistedAtSnapshot = entry.ExistedBeforeRequest.Value;
                    entry.PreviousBackupId = Guid.Empty;
                    entry.ExistedBeforeRequest = null;
                    entry.ReturnedToOriginal = false;
                    UpdatePendingStatus(entry);
                    _manifestDirty = true;
                }

                return;
            }

            foreach (var entry in _manifest.Files.ToList())
            {
                if (!entry.ExistedBeforeRequest.HasValue || string.Equals(entry.RequestId, requestId, StringComparison.Ordinal))
                    continue;

                if (entry.ReturnedToOriginal)
                    DropEntry(entry, unusedBackups);
                else
                    RevertRequestMark(entry, unusedBackups);
            }
        }

        /// <summary>Copies the file as it is before the first change of a new request; the record of the earlier request and its copy stay.</summary>
        private async Task BeginRequestForEntryAsync(SnapshotFileEntry entry, string absolutePath, CancellationToken ct)
        {
            bool fileExists = _fileSystem.FileExists(absolutePath);
            Guid previousBackupId = Guid.Empty;

            if (fileExists)
            {
                previousBackupId = Guid.NewGuid();
                await CopyToBackupAsync(absolutePath, previousBackupId, ct).ConfigureAwait(false);
            }

            if (entry.PreviousBackupId != Guid.Empty)
                _supersededBackups.Add(_paths.GetBackupPath(entry.PreviousBackupId));

            entry.PreviousBackupId = previousBackupId;
            entry.ExistedBeforeRequest = fileExists;
            entry.RequestId = _batchRequestId;
            _manifestDirty = true;
        }

        /// <summary>Copies the file into the snapshot directory under the given id.</summary>
        private async Task CopyToBackupAsync(string absolutePath, Guid backupId, CancellationToken ct)
        {
            string bakPath = _paths.GetBackupPath(backupId);
            _fileSystem.EnsureDirectoryExistsForFile(bakPath);
            await _fileSystem.CopyFileAsync(absolutePath, bakPath, ct).ConfigureAwait(false);
        }

        private enum CopyComparison
        {
            Same,
            Different,

            /// <summary>The file or its copy cannot be read: the file keeps its copy, but does not count as changed by the request.</summary>
            Unknown
        }

        /// <summary>Compares the file with the state its copy was made of.</summary>
        private async Task<CopyComparison> CompareWithCopyAsync(string absolutePath, bool existed, Guid backupId)
        {
            bool exists = _fileSystem.FileExists(absolutePath);
            if (!existed || !exists)
                return existed == exists ? CopyComparison.Same : CopyComparison.Different;

            string bakPath = _paths.GetBackupPath(backupId);
            if (!_fileSystem.FileExists(bakPath))
                return CopyComparison.Unknown;

            try
            {
                bool same = await _fileSystem.HasSameContentAsync(absolutePath, bakPath, CancellationToken.None).ConfigureAwait(false);
                return same ? CopyComparison.Same : CopyComparison.Different;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                InternalLogger.Warn($"Cannot compare '{absolutePath}' with its copy; it stays in the list of changes", ex);
                return CopyComparison.Unknown;
            }
        }

        /// <summary>Drops the mark of a request together with the copy made before it; the file stays in the list with its rollback point.</summary>
        private void RevertRequestMark(SnapshotFileEntry entry, List<string> unusedBackups)
        {
            if (entry.PreviousBackupId != Guid.Empty)
                unusedBackups.Add(_paths.GetBackupPath(entry.PreviousBackupId));

            entry.PreviousBackupId = Guid.Empty;
            entry.ExistedBeforeRequest = null;
            entry.RequestId = null;
            entry.ReturnedToOriginal = false;
            UpdatePendingStatus(entry);
            _manifestDirty = true;
        }

        /// <summary>Removes the record of a file and schedules its copies for deletion.</summary>
        private void DropEntry(SnapshotFileEntry entry, List<string> unusedBackups)
        {
            if (entry.PreviousBackupId != Guid.Empty)
                unusedBackups.Add(_paths.GetBackupPath(entry.PreviousBackupId));

            unusedBackups.Add(_paths.GetBackupPath(entry.BackupId));

            _manifest.Files.Remove(entry);
            _pendingChanges.Remove(entry.RelativePath);
            _manifestDirty = true;
        }

        /// <summary>Recomputes the status of the change of a file from its record and the file on disk; a file returned to its rollback point leaves the list.</summary>
        private void UpdatePendingStatus(SnapshotFileEntry entry)
        {
            if (entry.ReturnedToOriginal)
            {
                _pendingChanges.Remove(entry.RelativePath);
                return;
            }

            _pendingChanges[entry.RelativePath] = new SnapshotFileChange
            {
                RelativePath = entry.RelativePath,
                Status = ComputeStatus(entry, _manifest.SolutionRoot)
            };
        }

        /// <summary>Status of a tracked file: created when it did not exist at the rollback point, deleted when it is gone now, modified otherwise.</summary>
        private string ComputeStatus(SnapshotFileEntry entry, string solutionRoot)
        {
            if (!entry.ExistedAtSnapshot)
                return "created";

            string absolutePath = Path.Combine(solutionRoot, entry.RelativePath);
            return _fileSystem.FileExists(absolutePath) ? "modified" : "deleted";
        }

        /// <summary>Puts the records back to an earlier state after the manifest could not be saved.</summary>
        private void RestoreEntries(List<SnapshotFileEntry> previousEntries)
        {
            _manifest.Files.Clear();
            _manifest.Files.AddRange(previousEntries);
            RebuildPendingChangesLocked();
            _manifestDirty = true;
        }

        /// <summary>Rebuilds the list of changes from the manifest, after the manifest was put back to its earlier state.</summary>
        private void RebuildPendingChangesLocked()
        {
            _pendingChanges.Clear();
            if (_manifest == null)
                return;

            foreach (var entry in _manifest.Files)
                UpdatePendingStatus(entry);
        }

        /// <summary>Copies the records of the manifest, so a failed save can put them back.</summary>
        private static List<SnapshotFileEntry> CloneEntries(List<SnapshotFileEntry> entries)
        {
            var copy = new List<SnapshotFileEntry>();
            if (entries == null)
                return copy;

            foreach (var entry in entries)
            {
                if (entry == null) continue;

                copy.Add(new SnapshotFileEntry
                {
                    RelativePath = entry.RelativePath,
                    BackupId = entry.BackupId,
                    ExistedAtSnapshot = entry.ExistedAtSnapshot,
                    FileSize = entry.FileSize,
                    LastWriteTimeUtc = entry.LastWriteTimeUtc,
                    RequestId = entry.RequestId,
                    PreviousBackupId = entry.PreviousBackupId,
                    ExistedBeforeRequest = entry.ExistedBeforeRequest,
                    ReturnedToOriginal = entry.ReturnedToOriginal
                });
            }

            return copy;
        }

        /// <summary>Deletes backups no entry uses any more; one that cannot be deleted is only logged.</summary>
        private void DeleteBackups(List<string> bakPaths)
        {
            foreach (string bakPath in bakPaths)
            {
                try
                {
                    if (_fileSystem.FileExists(bakPath))
                        _fileSystem.Delete(bakPath);
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    InternalLogger.Warn($"Cannot delete the unused backup '{bakPath}'", ex);
                }
            }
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
            ExceptionDispatchInfo saveError;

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

                var previousEntries = CloneEntries(_manifest.Files);
                var processed = new List<SnapshotFileEntry>();
                foreach (var (entry, bakPath) in entriesWithBak)
                {
                    try
                    {
                        if (!entry.ReturnedToOriginal)
                            await RestoreFileAsync(entry.RelativePath, solutionDir, bakPath, entry.ExistedAtSnapshot, ct).ConfigureAwait(false);

                        processed.Add(entry);
                    }
                    catch (Exception ex)
                    {
                        InternalLogger.Error($"RollbackAll error for '{entry.RelativePath}'", ex);
                        errors.Add(new Exception($"Failed to rollback '{entry.RelativePath}': {ex.Message}", ex));
                    }
                }

                _searchCache.Clear();
                saveError = await FinishFilesAsync(processed, new List<string>(), previousEntries).ConfigureAwait(false);
                remaining = _pendingChanges.Values.ToList().AsReadOnly();
            }

            NotifyChanged(remaining);
            saveError?.Throw();

            if (errors.Count > 0)
                throw new AggregateException("RollbackAll completed with errors.", errors);
        }

        public async Task RollbackFilesAsync(IEnumerable<string> relativePaths, CancellationToken ct = default)
        {
            List<Exception> errors;
            IReadOnlyList<SnapshotFileChange> remaining = null;
            ExceptionDispatchInfo saveError;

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
                    .Where(e => e != null && !e.ReturnedToOriginal)
                    .Select(e => (e, _paths.GetBackupPath(e.BackupId)))
                    .ToList();

                var previousEntries = CloneEntries(_manifest.Files);
                var processed = new List<SnapshotFileEntry>();
                foreach (var (entry, bakPath) in entriesToRollback)
                {
                    try
                    {
                        await RestoreFileAsync(entry.RelativePath, solutionDir, bakPath, entry.ExistedAtSnapshot, ct).ConfigureAwait(false);
                        processed.Add(entry);
                    }
                    catch (Exception ex)
                    {
                        InternalLogger.Error($"RollbackFiles error for '{entry.RelativePath}'", ex);
                        errors.Add(new Exception($"Failed to rollback '{entry.RelativePath}': {ex.Message}", ex));
                    }
                }

                _searchCache.Clear();
                saveError = await FinishFilesAsync(processed, new List<string>(), previousEntries).ConfigureAwait(false);
                remaining = _pendingChanges.Values.ToList().AsReadOnly();
            }

            NotifyChanged(remaining);
            saveError?.Throw();

            if (errors.Count > 0)
                throw new AggregateException("RollbackFiles completed with errors.", errors);
        }

        /// <summary>Returns the files changed by one request to their state before it; a file changed earlier goes back to that earlier change and stays in the list.</summary>
        public async Task RollbackRequestAsync(string requestId, CancellationToken ct = default)
        {
            if (string.IsNullOrEmpty(requestId))
                return;

            List<Exception> errors;
            IReadOnlyList<SnapshotFileChange> remaining = null;
            ExceptionDispatchInfo saveError;

            using (await _lock.LockAsync(ct).ConfigureAwait(false))
            {
                if (_isBatching)
                    throw new InvalidOperationException("Cannot perform rollback while a batch is active. Call EndBatchAsync first.");

                if (_manifest == null || _paths == null || _manifest.Files.Count == 0)
                    return;

                var entries = _manifest.Files
                    .Where(e => string.Equals(e.RequestId, requestId, StringComparison.Ordinal))
                    .ToList();
                if (entries.Count == 0)
                    return;

                string solutionDir = _manifest.SolutionRoot;
                errors = new List<Exception>();
                var previousEntries = CloneEntries(_manifest.Files);
                var processed = new List<SnapshotFileEntry>();
                var unusedBackups = new List<string>();

                foreach (var entry in entries)
                {
                    try
                    {
                        bool changedEarlier = entry.ExistedBeforeRequest.HasValue;
                        string bakPath = _paths.GetBackupPath(changedEarlier ? entry.PreviousBackupId : entry.BackupId);

                        await RestoreFileAsync(entry.RelativePath, solutionDir, bakPath, entry.ExistedBeforeRequest ?? entry.ExistedAtSnapshot, ct).ConfigureAwait(false);

                        if (changedEarlier)
                            RevertRequestMark(entry, unusedBackups);
                        else
                            processed.Add(entry);
                    }
                    catch (Exception ex)
                    {
                        InternalLogger.Error($"RollbackRequest error for '{entry.RelativePath}'", ex);
                        errors.Add(new Exception($"Failed to rollback '{entry.RelativePath}': {ex.Message}", ex));
                    }
                }

                _searchCache.Clear();
                saveError = await FinishFilesAsync(processed, unusedBackups, previousEntries).ConfigureAwait(false);
                remaining = _pendingChanges.Values.ToList().AsReadOnly();
            }

            NotifyChanged(remaining);
            saveError?.Throw();

            if (errors.Count > 0)
                throw new AggregateException("RollbackRequest completed with errors.", errors);
        }

        /// <summary>Ends an accept or a rollback: takes the finished files off the list, saves the manifest and then deletes the copies; when the manifest cannot be saved the list and the copies stay, so the operation can be repeated. That error is returned, not thrown: the caller first announces the list outside the lock, because the panel empties its own on a click.</summary>
        private async Task<ExceptionDispatchInfo> FinishFilesAsync(List<SnapshotFileEntry> processed, List<string> unusedBackups, List<SnapshotFileEntry> previousEntries)
        {
            unusedBackups.AddRange(CollectBackups(processed));

            try
            {
                RemoveEntries(processed);
                await CleanupAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                InternalLogger.Error("Cannot save the snapshot manifest; the list of changes stays as it was", ex);
                RestoreEntries(previousEntries);
                return ExceptionDispatchInfo.Capture(ex);
            }

            DeleteBackups(unusedBackups);
            return null;
        }

        /// <summary>Copies of the finished records; they are deleted after the manifest is saved, because the one on disk must not name a copy that is gone.</summary>
        private List<string> CollectBackups(List<SnapshotFileEntry> processed)
        {
            var paths = new List<string>();
            foreach (var entry in processed)
            {
                paths.Add(_paths.GetBackupPath(entry.BackupId));

                if (entry.PreviousBackupId != Guid.Empty)
                    paths.Add(_paths.GetBackupPath(entry.PreviousBackupId));
            }

            return paths;
        }

        public async Task CommitAllAsync(CancellationToken ct = default)
        {
            IReadOnlyList<SnapshotFileChange> remaining;
            ExceptionDispatchInfo saveError;

            using (await _lock.LockAsync(ct).ConfigureAwait(false))
            {
                if (_isBatching)
                    throw new InvalidOperationException("Cannot perform commit while a batch is active. Call EndBatchAsync first.");

                if (_manifest == null || _paths == null || _manifest.Files.Count == 0)
                    return;

                saveError = await FinishFilesAsync(_manifest.Files.ToList(), new List<string>(), CloneEntries(_manifest.Files)).ConfigureAwait(false);
                remaining = _pendingChanges.Values.ToList().AsReadOnly();
            }

            NotifyChanged(remaining);
            saveError?.Throw();
        }

        public async Task CommitFilesAsync(IEnumerable<string> relativePaths, CancellationToken ct = default)
        {
            List<Exception> errors;
            IReadOnlyList<SnapshotFileChange> remaining = null;
            ExceptionDispatchInfo saveError;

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
                    .Where(e => e != null && !e.ReturnedToOriginal)
                    .ToList();

                saveError = await FinishFilesAsync(entriesToCommit, new List<string>(), CloneEntries(_manifest.Files)).ConfigureAwait(false);
                remaining = _pendingChanges.Values.ToList().AsReadOnly();
            }

            NotifyChanged(remaining);
            saveError?.Throw();

            if (errors.Count > 0)
                throw new AggregateException("CommitFiles completed with errors.", errors);
        }

        /// <summary>Puts the file back to the state its copy was made of: its text, or no file when it did not exist then; the copy stays. A stop is checked before the file, not during the copy: a copy cut in the middle leaves a broken file.</summary>
        private async Task RestoreFileAsync(string relativePath, string solutionDir, string bakPath, bool existed, CancellationToken ct)
        {
            string originalPath = Path.Combine(solutionDir, relativePath);

            await _lockManager.WaitAsync(originalPath, ct).ConfigureAwait(false);
            try
            {
                if (existed)
                {
                    if (!_fileSystem.FileExists(bakPath))
                        throw new InvalidOperationException($"Backup missing for '{relativePath}', cannot rollback.");

                    await _fileSystem.CopyFileAsync(bakPath, originalPath, CancellationToken.None).ConfigureAwait(false);
                }
                else if (_fileSystem.FileExists(originalPath))
                {
                    _fileSystem.Delete(originalPath);
                }
            }
            finally
            {
                _lockManager.Release(originalPath);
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

        /// <summary>Saves the manifest; when no files are left, then removes the snapshot directory and drops the state. The empty manifest is saved first, so a directory that cannot be removed does not bring the files back. Not cancellable, because the files are already changed.</summary>
        private async Task CleanupAsync()
        {
            await SaveManifestIfDirtyAsync(CancellationToken.None).ConfigureAwait(false);

            if (_manifest.Files.Count > 0)
                return;

            var paths = _paths;
            ClearState();

            try
            {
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
            _supersededBackups.Clear();
            _batchRequestId = null;
            _keepLastRequestOnly = false;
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
