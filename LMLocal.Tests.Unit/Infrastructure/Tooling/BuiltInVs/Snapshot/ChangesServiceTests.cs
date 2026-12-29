using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Application.Changes.Models;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.Persistence;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Snapshot;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Snapshot.Infrastructure;
using LMLocal.Tests.Unit.Internal.TestHelpers;
using Moq;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Tooling.BuiltInVs.Snapshot
{
    [TestFixture]
    public class ChangesServiceTests
    {
        private const string BackupPath = @"C:\snapshots\a.bak";
        private const string CurrentPath = @"C:\solution\src\Foo.cs";
        private const string RelativePath = @"src\Foo.cs";

        private readonly List<SnapshotFileChange> _changes = new List<SnapshotFileChange>();

        private Mock<ISnapshotManager> _snapshotMock;
        private Mock<IFileSystem> _fileSystemMock;
        private ChangesService _service;

        [SetUp]
        public void SetUp()
        {
            _changes.Clear();

            _snapshotMock = new Mock<ISnapshotManager>();
            _fileSystemMock = new Mock<IFileSystem>();

            _snapshotMock
                .Setup(s => s.GetChangedFilesWithStatusAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync(() => (IReadOnlyList<SnapshotFileChange>)_changes.ToArray());

            _service = new ChangesService(_snapshotMock.Object, _fileSystemMock.Object);
        }

        // ── Empty change set ─────────────────────────────────────────────────

        [Test]
        public async Task GetChangesAsync_NoPendingChanges_ReturnsEmptySuccess()
        {
            ChangesResult result = await _service.GetChangesAsync(null, false, 50, 2000);

            Assert.That(result.Success, Is.True);
            Assert.That(result.TotalFiles, Is.EqualTo(0));
            Assert.That(result.TotalAdded, Is.EqualTo(0));
            Assert.That(result.TotalRemoved, Is.EqualTo(0));
            Assert.That(result.Files, Is.Empty);
            Assert.That(result.HasMoreResults, Is.False);
            Assert.That(result.Outcome, Is.EqualTo(ChangesOutcome.NoPendingChanges));
        }

        // ── Status mapping ───────────────────────────────────────────────────

        [Test]
        public async Task GetChangesAsync_ModifiedFile_ReturnsCountsWithoutHunks()
        {
            SetupModified(RelativePath, BackupPath, CurrentPath, "a\nb\nc\n", "a\nB\nc\n");

            ChangesResult result = await _service.GetChangesAsync(null, false, 50, 2000);

            Assert.That(result.Success, Is.True);
            Assert.That(result.TotalFiles, Is.EqualTo(1));
            Assert.That(result.TotalAdded, Is.EqualTo(1));
            Assert.That(result.TotalRemoved, Is.EqualTo(1));
            Assert.That(result.Files.Count, Is.EqualTo(1));
            Assert.That(result.Files[0].FilePath, Is.EqualTo(RelativePath));
            Assert.That(result.Files[0].Status, Is.EqualTo("modified"));
            Assert.That(result.Files[0].Added, Is.EqualTo(1));
            Assert.That(result.Files[0].Removed, Is.EqualTo(1));
            Assert.That(result.Files[0].Hunks, Is.Null);
            Assert.That(result.HasMoreResults, Is.False);
            Assert.That(result.Outcome, Is.EqualTo(ChangesOutcome.Success));
            Assert.That(result.Note, Is.Null);
        }

        [Test]
        public async Task GetChangesAsync_IncludeDiff_ReturnsHunkText()
        {
            SetupModified(RelativePath, BackupPath, CurrentPath, "a\nb\nc\n", "a\nB\nc\n");

            ChangesResult result = await _service.GetChangesAsync(null, true, 50, 2000);

            Assert.That(result.Files[0].Hunks, Is.Not.Null);
            Assert.That(result.Files[0].Hunks.Count, Is.EqualTo(1));
            Assert.That(result.Files[0].Hunks[0], Is.EqualTo("@@ -1,3 +1,3 @@\n a\n-b\n+B\n c\n"));
        }

        [Test]
        public async Task GetChangesAsync_CreatedFile_DiffsFromEmpty()
        {
            _changes.Add(new SnapshotFileChange { RelativePath = RelativePath, Status = "created" });
            SetupPaths(RelativePath, null, CurrentPath);
            SetupFile(CurrentPath, "one\ntwo\n");

            ChangesResult result = await _service.GetChangesAsync(null, true, 50, 2000);

            Assert.That(result.TotalAdded, Is.EqualTo(2));
            Assert.That(result.TotalRemoved, Is.EqualTo(0));
            Assert.That(result.Files[0].Status, Is.EqualTo("created"));
            Assert.That(result.Files[0].Hunks[0], Does.StartWith("@@ -0,0 +1,2 @@"));
        }

        [Test]
        public async Task GetChangesAsync_DeletedFile_DiffsToEmpty()
        {
            _changes.Add(new SnapshotFileChange { RelativePath = RelativePath, Status = "deleted" });
            SetupPaths(RelativePath, BackupPath, null);
            SetupFile(BackupPath, "one\ntwo\n");

            ChangesResult result = await _service.GetChangesAsync(null, true, 50, 2000);

            Assert.That(result.TotalAdded, Is.EqualTo(0));
            Assert.That(result.TotalRemoved, Is.EqualTo(2));
            Assert.That(result.Files[0].Status, Is.EqualTo("deleted"));
            Assert.That(result.Files[0].Hunks[0], Does.StartWith("@@ -1,2 +0,0 @@"));
        }

        // ── Skipped files ────────────────────────────────────────────────────

        [Test]
        public async Task GetChangesAsync_MissingBackup_SkipsFileAndReportsUnavailable()
        {
            _changes.Add(new SnapshotFileChange { RelativePath = RelativePath, Status = "modified" });
            SetupPaths(RelativePath, null, CurrentPath);
            SetupFile(CurrentPath, "a\n");

            ChangesResult result = await _service.GetChangesAsync(null, true, 50, 2000);

            Assert.That(result.Success, Is.True);
            Assert.That(result.TotalFiles, Is.EqualTo(0));
            Assert.That(result.Files, Is.Empty);
            Assert.That(result.HasMoreResults, Is.False);
            Assert.That(result.Outcome, Is.EqualTo(ChangesOutcome.SnapshotHistoryUnavailable));
            Assert.That(result.Note, Does.Contain(@"'src\Foo.cs' (its pre-change copy is missing)"));
        }

        [Test]
        public async Task GetChangesAsync_FileIsNotAChangeOfTheOpenWorkspace_SkipsFile()
        {
            _changes.Add(new SnapshotFileChange { RelativePath = RelativePath, Status = "modified" });
            _snapshotMock
                .Setup(s => s.GetFilePathsAsync(RelativePath, It.IsAny<CancellationToken>()))
                .ReturnsAsync((SnapshotFilePaths)null);

            ChangesResult result = await _service.GetChangesAsync(null, true, 50, 2000);

            Assert.That(result.Files, Is.Empty);
            Assert.That(result.Outcome, Is.EqualTo(ChangesOutcome.SnapshotHistoryUnavailable));
            Assert.That(result.Note, Is.Null, "the file is not a pending change any more, so nothing is missing");
        }

        [Test]
        public async Task GetChangesAsync_SomeFilesSkipped_ShowsTheOthersAndNamesTheSkippedOnes()
        {
            SetupModified(RelativePath, BackupPath, CurrentPath, "a\n", "b\n");
            _changes.Add(new SnapshotFileChange { RelativePath = @"src\Gone.cs", Status = "created" });
            SetupPaths(@"src\Gone.cs", null, null);

            ChangesResult result = await _service.GetChangesAsync(null, false, 50, 2000);

            Assert.That(result.TotalFiles, Is.EqualTo(1));
            Assert.That(result.Outcome, Is.EqualTo(ChangesOutcome.Success));
            Assert.That(result.Note, Is.EqualTo(@"Not all changes are shown. Changed files without a diff, not counted in the totals (1): 'src\Gone.cs' (the file no longer exists)."));
        }

        [Test]
        public async Task GetChangesAsync_ManyFilesSkipped_NamesOnlyTheFirstOnes()
        {
            for (int i = 0; i < ChangesService.MaxNamedSkippedFiles + 3; i++)
            {
                string path = $"f{i:D2}.cs";
                _changes.Add(new SnapshotFileChange { RelativePath = path, Status = "modified" });
                SetupPaths(path, null, null);
            }

            ChangesResult result = await _service.GetChangesAsync(null, false, 50, 2000);

            Assert.That(result.Note, Does.Contain("totals (13)"));
            Assert.That(result.Note, Does.Contain("'f09.cs'"));
            Assert.That(result.Note, Does.Not.Contain("'f10.cs'"));
            Assert.That(result.Note, Does.EndWith(" and 3 more."));
        }

        [Test]
        public async Task GetChangesAsync_BackupReadFails_SkipsFile()
        {
            _changes.Add(new SnapshotFileChange { RelativePath = RelativePath, Status = "modified" });
            SetupPaths(RelativePath, BackupPath, CurrentPath);

            // The backup "exists" and has a size, but reading yields nothing: an I/O failure.
            _fileSystemMock.Setup(f => f.FileExists(BackupPath)).Returns(true);
            _fileSystemMock.Setup(f => f.GetFileInfo(BackupPath)).Returns((100L, DateTime.UtcNow));
            _fileSystemMock
                .Setup(f => f.ReadAllTextWithSharedReadAsync(BackupPath, It.IsAny<CancellationToken>()))
                .ReturnsAsync(string.Empty);

            SetupFile(CurrentPath, "a\n");

            ChangesResult result = await _service.GetChangesAsync(null, true, 50, 2000);

            Assert.That(result.Success, Is.True);
            Assert.That(result.TotalFiles, Is.EqualTo(0));
            Assert.That(result.Outcome, Is.EqualTo(ChangesOutcome.SnapshotHistoryUnavailable));
            Assert.That(result.Note, Does.Contain("(could not be read)"));
        }

        [Test]
        public async Task GetChangesAsync_OversizedFile_SkipsFile()
        {
            _changes.Add(new SnapshotFileChange { RelativePath = RelativePath, Status = "modified" });
            SetupPaths(RelativePath, BackupPath, CurrentPath);

            _fileSystemMock.Setup(f => f.FileExists(BackupPath)).Returns(true);
            _fileSystemMock.Setup(f => f.GetFileInfo(BackupPath)).Returns((ChangesService.MaxFileBytes + 1, DateTime.UtcNow));

            ChangesResult result = await _service.GetChangesAsync(null, false, 50, 2000);

            Assert.That(result.TotalFiles, Is.EqualTo(0));
            Assert.That(result.Files, Is.Empty);
            Assert.That(result.Note, Does.Contain("(too large to diff)"));
            _fileSystemMock.Verify(
                f => f.ReadAllTextWithSharedReadAsync(BackupPath, It.IsAny<CancellationToken>()),
                Times.Never);
        }

        [Test]
        public async Task GetChangesAsync_NoLineDifferences_SkipsFile()
        {
            SetupModified(RelativePath, BackupPath, CurrentPath, "a\nb\n", "a\nb\n");

            ChangesResult result = await _service.GetChangesAsync(null, true, 50, 2000);

            Assert.That(result.Note, Is.Null, "a file without differences hides nothing");
            Assert.That(result.Success, Is.True);
            Assert.That(result.TotalFiles, Is.EqualTo(0));
            Assert.That(result.Files, Is.Empty);
        }

        // ── Caps ─────────────────────────────────────────────────────────────

        [Test]
        public async Task GetChangesAsync_MaxFilesCapsResponseButNotTotals()
        {
            SetupModified(@"src\A.cs", @"C:\snapshots\a.bak", @"C:\solution\src\A.cs", "a\n", "b\n");
            SetupModified(@"src\B.cs", @"C:\snapshots\b.bak", @"C:\solution\src\B.cs", "a\n", "b\n");

            ChangesResult result = await _service.GetChangesAsync(null, false, 1, 2000);

            Assert.That(result.TotalFiles, Is.EqualTo(2));
            Assert.That(result.TotalAdded, Is.EqualTo(2));
            Assert.That(result.TotalRemoved, Is.EqualTo(2));
            Assert.That(result.Files.Count, Is.EqualTo(1));
            Assert.That(result.Files[0].FilePath, Is.EqualTo(@"src\A.cs"));
            Assert.That(result.HasMoreResults, Is.True);
        }

        [Test]
        public async Task GetChangesAsync_MaxLinesBudget_OmitsWholeFilesOnly()
        {
            SetupModified(@"src\A.cs", @"C:\snapshots\a.bak", @"C:\solution\src\A.cs", "a\nb\nc\n", "a\nB\nc\n");
            SetupModified(@"src\B.cs", @"C:\snapshots\b.bak", @"C:\solution\src\B.cs", "a\nb\nc\n", "a\nB\nc\n");

            // Each diff renders 5 lines (header + 4 hunk lines); only the first one fits.
            ChangesResult result = await _service.GetChangesAsync(null, true, 50, 6);

            Assert.That(result.TotalFiles, Is.EqualTo(2));
            Assert.That(result.Files.Count, Is.EqualTo(1));
            Assert.That(result.Files[0].Hunks, Is.Not.Null);
            Assert.That(result.Files[0].Hunks.Count, Is.EqualTo(1));
            Assert.That(result.HasMoreResults, Is.True);
        }

        [Test]
        public async Task GetChangesAsync_IncludeDiffFalse_IgnoresMaxLines()
        {
            SetupModified(@"src\A.cs", @"C:\snapshots\a.bak", @"C:\solution\src\A.cs", "a\nb\nc\n", "a\nB\nc\n");
            SetupModified(@"src\B.cs", @"C:\snapshots\b.bak", @"C:\solution\src\B.cs", "a\nb\nc\n", "a\nB\nc\n");

            ChangesResult result = await _service.GetChangesAsync(null, false, 50, 1);

            Assert.That(result.Files.Count, Is.EqualTo(2));
            Assert.That(result.HasMoreResults, Is.False);
        }

        // ── Path filter ──────────────────────────────────────────────────────

        [Test]
        public async Task GetChangesAsync_FilesFilter_MatchesSeparatorAndCaseInsensitive()
        {
            SetupModified(@"src\A.cs", @"C:\snapshots\a.bak", @"C:\solution\src\A.cs", "a\n", "b\n");
            SetupModified(@"src\B.cs", @"C:\snapshots\b.bak", @"C:\solution\src\B.cs", "a\n", "b\n");

            ChangesResult result = await _service.GetChangesAsync(new[] { "src/a.cs", "./SRC/A.CS" }, false, 50, 2000);

            Assert.That(result.TotalFiles, Is.EqualTo(1));
            Assert.That(result.Files.Count, Is.EqualTo(1));
            Assert.That(result.Files[0].FilePath, Is.EqualTo(@"src\A.cs"));
            Assert.That(result.HasMoreResults, Is.False);
            _snapshotMock.Verify(
                s => s.GetFilePathsAsync(@"src\B.cs", It.IsAny<CancellationToken>()),
                Times.Never);
        }

        [Test]
        public async Task GetChangesAsync_FilesFilterWithoutMatches_ReturnsEmptySuccess()
        {
            SetupModified(@"src\A.cs", @"C:\snapshots\a.bak", @"C:\solution\src\A.cs", "a\n", "b\n");

            ChangesResult result = await _service.GetChangesAsync(new[] { @"src\Missing.cs" }, true, 50, 2000);

            Assert.That(result.Success, Is.True);
            Assert.That(result.TotalFiles, Is.EqualTo(0));
            Assert.That(result.Files, Is.Empty);
            Assert.That(result.Outcome, Is.EqualTo(ChangesOutcome.NoPendingChanges));
        }

        [Test]
        public async Task GetChangesAsync_EmptyFilter_TreatsAllFilesAsSelected()
        {
            SetupModified(@"src\A.cs", @"C:\snapshots\a.bak", @"C:\solution\src\A.cs", "a\n", "b\n");

            ChangesResult result = await _service.GetChangesAsync(new string[0], false, 50, 2000);

            Assert.That(result.TotalFiles, Is.EqualTo(1));
        }

        // ── Ordering ─────────────────────────────────────────────────────────

        [Test]
        public async Task GetChangesAsync_OrdersFilesByPath()
        {
            SetupModified(@"src\B.cs", @"C:\snapshots\b.bak", @"C:\solution\src\B.cs", "a\n", "b\n");
            SetupModified(@"src\A.cs", @"C:\snapshots\a.bak", @"C:\solution\src\A.cs", "a\n", "b\n");

            ChangesResult result = await _service.GetChangesAsync(null, false, 50, 2000);

            Assert.That(result.Files.Count, Is.EqualTo(2));
            Assert.That(result.Files[0].FilePath, Is.EqualTo(@"src\A.cs"));
            Assert.That(result.Files[1].FilePath, Is.EqualTo(@"src\B.cs"));
        }

        // ── Read failures: one bad file must not fail the call ───────────────

        [Test]
        public async Task GetChangesAsync_MetadataReadThrows_SkipsOnlyThatFile()
        {
            SetupModified(@"src\A.cs", @"C:\snapshots\a.bak", @"C:\solution\src\A.cs", "a\n", "b\n");
            SetupModified(@"src\B.cs", @"C:\snapshots\b.bak", @"C:\solution\src\B.cs", "a\n", "b\n");

            // The ".bak" vanished between the existence check and the metadata read (snapshot commit
            // running concurrently), or the path is locked by another process.
            _fileSystemMock
                .Setup(f => f.GetFileInfo(@"C:\snapshots\b.bak"))
                .Throws(new System.IO.IOException("The process cannot access the file because it is being used by another process."));

            ChangesResult result = await _service.GetChangesAsync(null, false, 50, 2000);

            Assert.That(result.Success, Is.True);
            Assert.That(result.TotalFiles, Is.EqualTo(1));
            Assert.That(result.Files.Count, Is.EqualTo(1));
            Assert.That(result.Files[0].FilePath, Is.EqualTo(@"src\A.cs"));
            Assert.That(result.HasMoreResults, Is.False);
            Assert.That(result.Outcome, Is.EqualTo(ChangesOutcome.Success));
        }

        [Test]
        public async Task GetChangesAsync_UnauthorizedAccess_SkipsOnlyThatFile()
        {
            SetupModified(@"src\A.cs", @"C:\snapshots\a.bak", @"C:\solution\src\A.cs", "a\n", "b\n");
            SetupModified(@"src\B.cs", @"C:\snapshots\b.bak", @"C:\solution\src\B.cs", "a\n", "b\n");

            _fileSystemMock
                .Setup(f => f.GetFileInfo(@"C:\solution\src\B.cs"))
                .Throws(new UnauthorizedAccessException("Access to the path is denied."));

            ChangesResult result = await _service.GetChangesAsync(null, true, 50, 2000);

            Assert.That(result.Success, Is.True);
            Assert.That(result.TotalFiles, Is.EqualTo(1));
            Assert.That(result.Files[0].FilePath, Is.EqualTo(@"src\A.cs"));
            Assert.That(result.HasMoreResults, Is.False);
        }

        [Test]
        public async Task GetChangesAsync_EveryFileFails_ReportsUnavailableWithoutFailing()
        {
            SetupModified(RelativePath, BackupPath, CurrentPath, "a\n", "b\n");

            _fileSystemMock
                .Setup(f => f.GetFileInfo(BackupPath))
                .Throws(new UnauthorizedAccessException("Access to the path is denied."));

            ChangesResult result = await _service.GetChangesAsync(null, true, 50, 2000);

            Assert.That(result.Success, Is.True);
            Assert.That(result.TotalFiles, Is.EqualTo(0));
            Assert.That(result.Files, Is.Empty);
            Assert.That(result.HasMoreResults, Is.False);
            Assert.That(result.Outcome, Is.EqualTo(ChangesOutcome.SnapshotHistoryUnavailable));
        }

        [Test]
        public void GetChangesAsync_CancellationDuringFileRead_IsNotSwallowed()
        {
            SetupModified(RelativePath, BackupPath, CurrentPath, "a\n", "b\n");

            _fileSystemMock
                .Setup(f => f.ReadAllTextWithSharedReadAsync(BackupPath, It.IsAny<CancellationToken>()))
                .ThrowsAsync(new OperationCanceledException());

            Assert.ThrowsAsync<OperationCanceledException>(
                async () => await _service.GetChangesAsync(null, true, 50, 2000));
        }

        [Test]
        public void GetChangesAsync_OutOfMemoryDuringFileRead_IsNotSwallowedAsSkip()
        {
            SetupModified(RelativePath, BackupPath, CurrentPath, "a\n", "b\n");

            _fileSystemMock
                .Setup(f => f.ReadAllTextWithSharedReadAsync(BackupPath, It.IsAny<CancellationToken>()))
                .ThrowsAsync(new OutOfMemoryException());

            // A process-level failure must not be downgraded to "this file was skipped".
            Assert.ThrowsAsync<OutOfMemoryException>(
                async () => await _service.GetChangesAsync(null, true, 50, 2000));
        }

        // ── Requests without edits ───────────────────────────────────────────

        [Test]
        public async Task GetChangesAsync_AfterARequestWithoutEdits_StillShowsTheChangesOfTheEarlierRequest()
        {
            string root = Path.Combine(Path.GetTempPath(), "LMLocalChangesServiceTests", Guid.NewGuid().ToString("N"));
            try
            {
                string solutionRoot = Path.Combine(root, "solution");
                Directory.CreateDirectory(solutionRoot);
                string file = Path.Combine(solutionRoot, "a.cs");
                File.WriteAllText(file, "original");

                var workspace = TestWorkspaceContext.ForSolution(solutionRoot);
                var pathResolver = new PathResolver();

                string snapshotDir = Path.Combine(root, "snapshot");
                var paths = new SnapshotPaths(
                    snapshotDir,
                    Path.Combine(snapshotDir, "files"),
                    Path.Combine(snapshotDir, "tmp"),
                    Path.Combine(snapshotDir, "manifest.json"));
                var pathsFactory = new Mock<ISnapshotPathsFactory>();
                pathsFactory.Setup(f => f.Create(It.IsAny<WorkspaceInfo>())).Returns(paths);

                var manager = new SnapshotManager(
                    workspace,
                    pathResolver,
                    new DefaultFileSystem(),
                    pathsFactory.Object,
                    new Mock<IFileLockManager>().Object,
                    new Mock<ISearchResultCache>().Object);
                var service = new ChangesService(manager, new DefaultFileSystem());

                await manager.BeginBatchAsync("request-1", false, CancellationToken.None);
                await manager.SnapshotFileAsync(file, SnapshotChangeStatus.BeforeModify, CancellationToken.None);
                File.WriteAllText(file, "changed");
                await manager.EndBatchAsync(CancellationToken.None);

                await manager.BeginBatchAsync("request-2", true, CancellationToken.None);
                await manager.EndBatchAsync(CancellationToken.None);

                ChangesResult result = await service.GetChangesAsync(null, true, 50, 2000);

                Assert.That(result.Success, Is.True);
                Assert.That(result.TotalFiles, Is.EqualTo(1), "a request that changed no files accepts nothing");
                Assert.That(result.Files[0].FilePath, Is.EqualTo("a.cs"));
                Assert.That(result.Files[0].Hunks, Is.Not.Null, "the diff of the earlier request is still available");
            }
            finally
            {
                try
                {
                    if (Directory.Exists(root))
                        Directory.Delete(root, recursive: true);
                }
                catch (IOException)
                {
                }
            }
        }

        // ── Helpers ──────────────────────────────────────────────────────────

        private void SetupModified(string relativePath, string backupPath, string currentPath, string before, string after)
        {
            _changes.Add(new SnapshotFileChange { RelativePath = relativePath, Status = "modified" });
            SetupPaths(relativePath, backupPath, currentPath);

            SetupFile(backupPath, before);
            SetupFile(currentPath, after);
        }

        private void SetupPaths(string relativePath, string backupPath, string currentPath)
        {
            _snapshotMock
                .Setup(s => s.GetFilePathsAsync(relativePath, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new SnapshotFilePaths(backupPath, currentPath));
        }

        private void SetupFile(string path, string content)
        {
            _fileSystemMock.Setup(f => f.FileExists(path)).Returns(true);
            _fileSystemMock.Setup(f => f.GetFileInfo(path)).Returns(((long)content.Length, DateTime.UtcNow));
            _fileSystemMock
                .Setup(f => f.ReadAllTextWithSharedReadAsync(path, It.IsAny<CancellationToken>()))
                .ReturnsAsync(content);
        }
    }
}
