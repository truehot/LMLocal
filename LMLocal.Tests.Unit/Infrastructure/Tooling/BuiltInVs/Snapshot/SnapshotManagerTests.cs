using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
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
    public class SnapshotManagerTests
    {
        private TestWorkspaceContext _workspace;
        private Mock<IPathResolver> _pathResolverMock;
        private Mock<IFileSystem> _fileSystemMock;
        private Mock<ISnapshotPathsFactory> _pathsFactoryMock;
        private Mock<IFileLockManager> _lockManagerMock;
        private Mock<ISearchResultCache> _searchCacheMock;

        private const string SolutionDir = @"C:\Solution";
        private SnapshotPaths _testPaths;

        // SnapshotManager creates, moves and deletes snapshot folders on disk itself, so each test gets its own temp root.
        private string _snapshotRoot;

        [SetUp]
        public void SetUp()
        {
            _workspace = TestWorkspaceContext.ForSolution(SolutionDir);
            _pathResolverMock = new Mock<IPathResolver>();
            _fileSystemMock = new Mock<IFileSystem>();
            _pathsFactoryMock = new Mock<ISnapshotPathsFactory>();
            _lockManagerMock = new Mock<IFileLockManager>();
            _searchCacheMock = new Mock<ISearchResultCache>();


            _snapshotRoot = Path.Combine(Path.GetTempPath(), "LMLocalSnapshotTests", Guid.NewGuid().ToString("N"));
            string snapshotDir = Path.Combine(_snapshotRoot, "hash");
            _testPaths = new SnapshotPaths(
                snapshotDir: snapshotDir,
                filesDirectory: Path.Combine(snapshotDir, "files"),
                tmpDirectory: Path.Combine(snapshotDir, "tmp"),
                manifestPath: Path.Combine(snapshotDir, "manifest.json"));

            _pathsFactoryMock.Setup(f => f.Create(It.IsAny<WorkspaceInfo>())).Returns(_testPaths);

            _fileSystemMock.Setup(fs => fs.FileExists(It.IsAny<string>())).Returns(false);
            _fileSystemMock.Setup(fs => fs.ReadAllTextAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync("{}");
        }

        [TearDown]
        public void TearDown()
        {
            try
            {
                if (Directory.Exists(_snapshotRoot))
                    Directory.Delete(_snapshotRoot, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        #region Constructor Tests

        [Test]
        public void Constructor_ThrowsArgumentNullException_WhenVsDependenciesIsNull()
        {
            Assert.Throws<ArgumentNullException>(() =>
                new SnapshotManager(null, _pathResolverMock.Object, _fileSystemMock.Object,
                    _pathsFactoryMock.Object, _lockManagerMock.Object, _searchCacheMock.Object));
        }

        [Test]
        public void Constructor_ThrowsArgumentNullException_WhenPathResolverIsNull()
        {
            Assert.Throws<ArgumentNullException>(() =>
                new SnapshotManager(_workspace, null, _fileSystemMock.Object,
                    _pathsFactoryMock.Object, _lockManagerMock.Object, _searchCacheMock.Object));
        }

        [Test]
        public void Constructor_ThrowsArgumentNullException_WhenFileSystemIsNull()
        {
            Assert.Throws<ArgumentNullException>(() =>
                new SnapshotManager(_workspace, _pathResolverMock.Object, null,
                    _pathsFactoryMock.Object, _lockManagerMock.Object, _searchCacheMock.Object));
        }

        [Test]
        public void Constructor_ThrowsArgumentNullException_WhenPathsFactoryIsNull()
        {
            Assert.Throws<ArgumentNullException>(() =>
                new SnapshotManager(_workspace, _pathResolverMock.Object, _fileSystemMock.Object,
                    null, _lockManagerMock.Object, _searchCacheMock.Object));
        }

        [Test]
        public void Constructor_ThrowsArgumentNullException_WhenLockManagerIsNull()
        {
            Assert.Throws<ArgumentNullException>(() =>
                new SnapshotManager(_workspace, _pathResolverMock.Object, _fileSystemMock.Object,
                    _pathsFactoryMock.Object, null, _searchCacheMock.Object));
        }

        [Test]
        public void Constructor_DoesNotThrow_WhenAllDependenciesProvided()
        {
            Assert.DoesNotThrow(() => CreateManager());
        }

        #endregion

        #region LoadSnapshotAsync Tests

        [Test]
        public async Task LoadSnapshotAsync_WhenManifestAlreadyLoaded_AnnouncesTheListWithoutLoadingAgain()
        {
            var manifestJson = @"{""solutionRoot"":""C:\\Solution"",""createdAt"":""2024-01-01T00:00:00Z"",""files"":[
                {""relativePath"":""file1.txt"",""backupId"":""aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa"",""existedAtSnapshot"":true,""fileSize"":100,""lastWriteTimeUtc"":""2024-01-01T00:00:00Z""}]}";
            _fileSystemMock.Setup(fs => fs.FileExists(_testPaths.ManifestPath)).Returns(true);
            _fileSystemMock.Setup(fs => fs.ReadAllTextAsync(_testPaths.ManifestPath, It.IsAny<CancellationToken>()))
                .ReturnsAsync(manifestJson);

            var manager = CreateManager();
            await manager.LoadSnapshotAsync(CancellationToken.None);

            // The chat page subscribes only now: the solution was opened before its window.
            var notifications = new List<IReadOnlyList<SnapshotFileChange>>();
            manager.SnapshotChangedAsync += files => { notifications.Add(files); return Task.CompletedTask; };

            await manager.LoadSnapshotAsync(CancellationToken.None);

            Assert.That(notifications, Has.Count.EqualTo(1));
            Assert.That(notifications[0].Select(f => f.RelativePath), Is.EqualTo(new[] { "file1.txt" }));
            _pathsFactoryMock.Verify(f => f.Create(It.IsAny<WorkspaceInfo>()), Times.Once);
        }

        [Test]
        public async Task LoadSnapshotAsync_WhenSolutionNotOpen_ReturnsEarly()
        {
            _workspace.Set(WorkspaceInfo.None);

            var manager = CreateManager();
            await manager.LoadSnapshotAsync(CancellationToken.None);

            _pathsFactoryMock.Verify(f => f.Create(It.IsAny<WorkspaceInfo>()), Times.Never);
        }

        [Test]
        public async Task LoadSnapshotAsync_WhenPathsFactoryReturnsNull_ReturnsEarly()
        {
            _pathsFactoryMock.Setup(f => f.Create(It.IsAny<WorkspaceInfo>())).Returns((SnapshotPaths)null);

            var manager = CreateManager();
            await manager.LoadSnapshotAsync(CancellationToken.None);
        }

        [Test]
        public async Task LoadSnapshotAsync_WhenNoManifestOnDisk_CreatesNewManifest()
        {
            _fileSystemMock.Setup(fs => fs.FileExists(_testPaths.ManifestPath)).Returns(false);

            var manager = CreateManager();
            await manager.LoadSnapshotAsync(CancellationToken.None);

            _fileSystemMock.Verify(fs => fs.WriteAllBytesAsync(_testPaths.ManifestPath + ".tmp",
                It.IsAny<byte[]>(), It.IsAny<CancellationToken>()), Times.Once);
            _fileSystemMock.Verify(fs => fs.ReplaceOrCreate(_testPaths.ManifestPath + ".tmp",
                _testPaths.ManifestPath), Times.Once);
        }

        [Test]
        public async Task LoadSnapshotAsync_WhenManifestExists_LoadsFromDisk()
        {
            var manifestJson = @"{""solutionRoot"":""C:\\Solution"",""createdAt"":""2024-01-01T00:00:00Z"",""files"":[]}";
            _fileSystemMock.Setup(fs => fs.FileExists(_testPaths.ManifestPath)).Returns(true);
            _fileSystemMock.Setup(fs => fs.ReadAllTextAsync(_testPaths.ManifestPath, It.IsAny<CancellationToken>()))
                .ReturnsAsync(manifestJson);

            var manager = CreateManager();
            await manager.LoadSnapshotAsync(CancellationToken.None);

            _fileSystemMock.Verify(fs => fs.WriteAllBytesAsync(It.IsAny<string>(), It.IsAny<byte[]>(), It.IsAny<CancellationToken>()), Times.Never);
        }

        [Test]
        public async Task LoadSnapshotAsync_WhenManifestHasCorruptedJson_ArchivesAndCreatesNew()
        {
            _fileSystemMock.Setup(fs => fs.FileExists(_testPaths.ManifestPath)).Returns(true);
            _fileSystemMock.Setup(fs => fs.ReadAllTextAsync(_testPaths.ManifestPath, It.IsAny<CancellationToken>()))
                .ReturnsAsync("invalid json");

            _pathsFactoryMock.SetupSequence(f => f.Create(It.IsAny<WorkspaceInfo>()))
                .Returns(_testPaths)
                .Returns(_testPaths);

            var manager = CreateManager();
            await manager.LoadSnapshotAsync(CancellationToken.None);

            // Archive should have been called - the directory was moved
            // Then new manifest written
            _fileSystemMock.Verify(fs => fs.WriteAllBytesAsync(It.IsAny<string>(), It.IsAny<byte[]>(), It.IsAny<CancellationToken>()), Times.AtLeastOnce);
        }

        [Test]
        public async Task LoadSnapshotAsync_PopulatesPendingChanges_FromExistingEntries()
        {
            var manifestJson = @"{
                ""solutionRoot"":""C:\\Solution"",
                ""createdAt"":""2024-01-01T00:00:00Z"",
                ""files"":[
                    {""relativePath"":""file1.txt"",""backupId"":""aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa"",""existedAtSnapshot"":true,""fileSize"":100,""lastWriteTimeUtc"":""2024-01-01T00:00:00Z""},
                    {""relativePath"":""file2.txt"",""backupId"":""bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb"",""existedAtSnapshot"":false,""fileSize"":0,""lastWriteTimeUtc"":""0001-01-01T00:00:00Z""}
                ]
            }";

            _fileSystemMock.Setup(fs => fs.FileExists(_testPaths.ManifestPath)).Returns(true);
            _fileSystemMock.Setup(fs => fs.ReadAllTextAsync(_testPaths.ManifestPath, It.IsAny<CancellationToken>()))
                .ReturnsAsync(manifestJson);

            // file1.txt exists (modified), file2.txt doesn't exist originally (created)
            _fileSystemMock.Setup(fs => fs.FileExists(Path.Combine(SolutionDir, "file1.txt"))).Returns(true);
            _fileSystemMock.Setup(fs => fs.FileExists(Path.Combine(SolutionDir, "file2.txt"))).Returns(false);

            var manager = CreateManager();
            var changedFiles = await manager.GetChangedFilesWithStatusAsync(CancellationToken.None);

            Assert.That(changedFiles, Is.Empty);

            await manager.LoadSnapshotAsync(CancellationToken.None);
            changedFiles = await manager.GetChangedFilesWithStatusAsync(CancellationToken.None);

            Assert.That(changedFiles.Count, Is.EqualTo(2));

            var file1 = changedFiles.First(cf => cf.RelativePath == "file1.txt");
            Assert.That(file1.Status, Is.EqualTo("modified"));

            var file2 = changedFiles.First(cf => cf.RelativePath == "file2.txt");
            Assert.That(file2.Status, Is.EqualTo("created"));
        }

        [Test]
        public async Task LoadSnapshotAsync_FiresSnapshotChangedEvent_WhenManifestLoaded()
        {
            _fileSystemMock.Setup(fs => fs.FileExists(_testPaths.ManifestPath)).Returns(false);

            var manager = CreateManager();
            IReadOnlyList<SnapshotFileChange> notifiedFiles = null;
            manager.SnapshotChangedAsync += files => { notifiedFiles = files; return Task.CompletedTask; };

            await manager.LoadSnapshotAsync(CancellationToken.None);

            Assert.That(notifiedFiles, Is.Not.Null);
        }

        #endregion

        #region Workspace change Tests

        [Test]
        public async Task LoadSnapshotAsync_WhenTheWorkspaceCloses_ClearsStateAndFiresEvent()
        {
            _fileSystemMock.Setup(fs => fs.FileExists(_testPaths.ManifestPath)).Returns(false);

            var manager = CreateManager();
            await manager.LoadSnapshotAsync(CancellationToken.None);

            IReadOnlyList<SnapshotFileChange> notifiedFiles = null;
            manager.SnapshotChangedAsync += files => { notifiedFiles = files; return Task.CompletedTask; };

            _workspace.Set(WorkspaceInfo.None);
            await manager.LoadSnapshotAsync(CancellationToken.None);

            var changedFiles = await manager.GetChangedFilesWithStatusAsync(CancellationToken.None);
            Assert.That(changedFiles, Is.Empty);

            var snapshotFiles = await manager.GetChangedFilesAsync(CancellationToken.None);
            Assert.That(snapshotFiles, Is.Empty);

            Assert.That(notifiedFiles, Is.Not.Null);
            Assert.That(notifiedFiles.Count, Is.EqualTo(0));
        }

        [Test]
        public void LoadSnapshotAsync_WhenNothingIsOpenAndNeverLoaded_DoesNotThrow()
        {
            _workspace.Set(WorkspaceInfo.None);
            var manager = CreateManager();
            Assert.DoesNotThrowAsync(async () => await manager.LoadSnapshotAsync(CancellationToken.None));
        }

        #endregion

        #region GetChangedFilesAsync Tests

        [Test]
        public async Task GetChangedFilesAsync_ReturnsEmpty_WhenNotLoaded()
        {
            var manager = CreateManager();
            var files = await manager.GetChangedFilesAsync(CancellationToken.None);
            Assert.That(files, Is.Empty);
        }

        [Test]
        public async Task GetChangedFilesAsync_ReturnsFilePaths_AfterLoading()
        {
            var manifestJson = @"{
                ""solutionRoot"":""C:\\Solution"",
                ""createdAt"":""2024-01-01T00:00:00Z"",
                ""files"":[
                    {""relativePath"":""test.txt"",""backupId"":""aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa"",""existedAtSnapshot"":true,""fileSize"":100,""lastWriteTimeUtc"":""2024-01-01T00:00:00Z""}
                ]
            }";

            _fileSystemMock.Setup(fs => fs.FileExists(_testPaths.ManifestPath)).Returns(true);
            _fileSystemMock.Setup(fs => fs.ReadAllTextAsync(_testPaths.ManifestPath, It.IsAny<CancellationToken>()))
                .ReturnsAsync(manifestJson);

            var manager = CreateManager();
            await manager.LoadSnapshotAsync(CancellationToken.None);

            var files = await manager.GetChangedFilesAsync(CancellationToken.None);
            Assert.That(files, Has.Member("test.txt"));
        }

        #endregion

        #region GetChangedFilesWithStatusAsync Tests

        [Test]
        public async Task GetChangedFilesWithStatusAsync_ReturnsEmpty_WhenNotLoaded()
        {
            var manager = CreateManager();
            var files = await manager.GetChangedFilesWithStatusAsync(CancellationToken.None);
            Assert.That(files, Is.Empty);
        }

        #endregion

        #region GetFilePathsAsync Tests

        [Test]
        public async Task GetFilePathsAsync_ReturnsNull_WhenRelativePathIsNull()
        {
            var manager = CreateManager();
            var result = await manager.GetFilePathsAsync(null, CancellationToken.None);
            Assert.That(result, Is.Null);
        }

        [Test]
        public async Task GetFilePathsAsync_ReturnsNull_WhenRelativePathIsEmpty()
        {
            var manager = CreateManager();
            var result = await manager.GetFilePathsAsync(string.Empty, CancellationToken.None);
            Assert.That(result, Is.Null);
        }

        [Test]
        public async Task GetFilePathsAsync_ReturnsNull_WhenPathsNotLoaded()
        {
            var manager = CreateManager();
            var result = await manager.GetFilePathsAsync("test.txt", CancellationToken.None);
            Assert.That(result, Is.Null);
        }

        [Test]
        public async Task GetFilePathsAsync_ReturnsNull_WhenEntryNotFound()
        {
            _fileSystemMock.Setup(fs => fs.FileExists(_testPaths.ManifestPath)).Returns(false);
            SetupValidRelativePath("test.txt");

            var manager = CreateManager();
            await manager.LoadSnapshotAsync(CancellationToken.None);

            var result = await manager.GetFilePathsAsync("test.txt", CancellationToken.None);
            Assert.That(result, Is.Null);
        }

        [Test]
        public async Task GetFilePathsAsync_ReturnsBackupPath_WhenEntryExistsAndBackupFileExists()
        {
            var backupId = Guid.NewGuid();
            var manifestJson = CreateManifestJsonWithFile(backupId, "test.txt", existedAtSnapshot: true);

            _fileSystemMock.Setup(fs => fs.FileExists(_testPaths.ManifestPath)).Returns(true);
            _fileSystemMock.Setup(fs => fs.ReadAllTextAsync(_testPaths.ManifestPath, It.IsAny<CancellationToken>()))
                .ReturnsAsync(manifestJson);
            SetupValidRelativePath("test.txt");

            var expectedBakPath = _testPaths.GetBackupPath(backupId);
            _fileSystemMock.Setup(fs => fs.FileExists(expectedBakPath)).Returns(true);

            var manager = CreateManager();
            await manager.LoadSnapshotAsync(CancellationToken.None);

            var result = await manager.GetFilePathsAsync("test.txt", CancellationToken.None);
            Assert.That(result.BackupPath, Is.EqualTo(expectedBakPath));
        }

        [Test]
        public async Task GetFilePathsAsync_HasNoBackupPath_WhenBackupFileMissing()
        {
            var backupId = Guid.NewGuid();
            var manifestJson = CreateManifestJsonWithFile(backupId, "test.txt", existedAtSnapshot: true);

            _fileSystemMock.Setup(fs => fs.FileExists(_testPaths.ManifestPath)).Returns(true);
            _fileSystemMock.Setup(fs => fs.ReadAllTextAsync(_testPaths.ManifestPath, It.IsAny<CancellationToken>()))
                .ReturnsAsync(manifestJson);
            SetupValidRelativePath("test.txt");

            var expectedBakPath = _testPaths.GetBackupPath(backupId);
            _fileSystemMock.Setup(fs => fs.FileExists(expectedBakPath)).Returns(false);

            var manager = CreateManager();
            await manager.LoadSnapshotAsync(CancellationToken.None);

            var result = await manager.GetFilePathsAsync("test.txt", CancellationToken.None);
            Assert.That(result.BackupPath, Is.Null);
        }

        [Test]
        public async Task GetFilePathsAsync_WhenAnotherWorkspaceIsOpenAlready_DoesNotPairItsFileWithTheOldBackup()
        {
            const string manifest = @"{
                ""solutionRoot"":""C:\\A"",
                ""createdAt"":""2024-01-01T00:00:00Z"",
                ""files"":[
                    {""relativePath"":""a.cs"",""backupId"":""aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa"",""existedAtSnapshot"":true,""fileSize"":10,""lastWriteTimeUtc"":""2024-01-01T00:00:00Z""}
                ]
            }";

            SnapshotPaths pathsB = UsePathsPerWorkspace(@"\B").Second;
            _fileSystemMock.Setup(fs => fs.FileExists(It.IsAny<string>())).Returns(true);
            _fileSystemMock.Setup(fs => fs.FileExists(pathsB.ManifestPath)).Returns(false);
            _fileSystemMock.Setup(fs => fs.ReadAllTextAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(manifest);

            foreach (string root in new[] { @"C:\A", @"C:\B" })
            {
                string resolved = Path.Combine(root, "a.cs");
                _pathResolverMock.Setup(r => r.TryResolveFilePath("a.cs", root, out resolved)).Returns(true);
                _pathResolverMock.Setup(r => r.IsPathInsideDirectory(resolved, root)).Returns(true);
            }

            _workspace.Set(WorkspaceInfo.Folder(@"C:\A"));
            var manager = CreateManager();
            await manager.LoadSnapshotAsync(CancellationToken.None);

            var opened = await manager.GetFilePathsAsync("a.cs", CancellationToken.None);
            Assert.That(opened.BackupPath, Is.Not.Null);
            Assert.That(opened.CurrentPath, Is.EqualTo(@"C:\A\a.cs"));

            _workspace.Set(WorkspaceInfo.Folder(@"C:\B"));
            Assert.That(await manager.GetFilePathsAsync("a.cs", CancellationToken.None), Is.Null, "the manifest of B is not loaded yet");

            await manager.LoadSnapshotAsync(CancellationToken.None);
            Assert.That(await manager.GetFilePathsAsync("a.cs", CancellationToken.None), Is.Null, "a.cs is not a pending change of B");
        }

        #endregion

        #region GetCurrentFilePath Tests

        [Test]
        public void GetCurrentFilePath_ReturnsNull_WhenRelativePathIsEmpty()
        {
            var manager = CreateManager();
            Assert.That(manager.GetCurrentFilePath(string.Empty), Is.Null);
        }

        [Test]
        public void GetCurrentFilePath_ReturnsNull_WhenRelativePathIsNull()
        {
            var manager = CreateManager();
            Assert.That(manager.GetCurrentFilePath(null), Is.Null);
        }

        [Test]
        public void GetCurrentFilePath_ReturnsNull_WhenSolutionNotOpen()
        {
            _workspace.Set(WorkspaceInfo.None);
            var manager = CreateManager();
            Assert.That(manager.GetCurrentFilePath("test.txt"), Is.Null);
        }

        [Test]
        public void GetCurrentFilePath_ReturnsNull_WhenPathCannotBeResolved()
        {
            var resolved = "resolved";
            _pathResolverMock.Setup(r => r.TryResolveFilePath("test.txt", SolutionDir, out resolved))
                .Returns(false);

            var manager = CreateManager();
            Assert.That(manager.GetCurrentFilePath("test.txt"), Is.Null);
        }

        [Test]
        public void GetCurrentFilePath_ReturnsNull_WhenPathOutsideSolution()
        {
            var resolved = Path.Combine(SolutionDir, "test.txt");
            _pathResolverMock.Setup(r => r.TryResolveFilePath("test.txt", SolutionDir, out resolved))
                .Returns(true);
            _pathResolverMock.Setup(r => r.IsPathInsideDirectory(resolved, SolutionDir))
                .Returns(false);

            var manager = CreateManager();
            Assert.That(manager.GetCurrentFilePath("test.txt"), Is.Null);
        }

        [Test]
        public void GetCurrentFilePath_ReturnsNull_WhenFileDoesNotExist()
        {
            var resolved = Path.Combine(SolutionDir, "test.txt");
            _pathResolverMock.Setup(r => r.TryResolveFilePath("test.txt", SolutionDir, out resolved))
                .Returns(true);
            _pathResolverMock.Setup(r => r.IsPathInsideDirectory(resolved, SolutionDir))
                .Returns(true);
            _fileSystemMock.Setup(fs => fs.FileExists(resolved)).Returns(false);

            var manager = CreateManager();
            Assert.That(manager.GetCurrentFilePath("test.txt"), Is.Null);
        }

        [Test]
        public void GetCurrentFilePath_ReturnsAbsolutePath_WhenFileExists()
        {
            var expectedAbsPath = Path.Combine(SolutionDir, "test.txt");
            _pathResolverMock.Setup(r => r.TryResolveFilePath("test.txt", SolutionDir, out expectedAbsPath))
                .Returns(true);
            _pathResolverMock.Setup(r => r.IsPathInsideDirectory(expectedAbsPath, SolutionDir))
                .Returns(true);
            _fileSystemMock.Setup(fs => fs.FileExists(expectedAbsPath)).Returns(true);

            var manager = CreateManager();
            var result = manager.GetCurrentFilePath("test.txt");
            Assert.That(result, Is.EqualTo(expectedAbsPath));
        }

        #endregion

        #region GetTmpDirectoryPath Tests

        [Test]
        public void GetTmpDirectoryPath_ReturnsNull_WhenNotLoaded()
        {
            var manager = CreateManager();
            Assert.That(manager.GetTmpDirectoryPath(), Is.Null);
        }

        [Test]
        public async Task GetTmpDirectoryPath_ReturnsTmpPath_WhenLoaded()
        {
            _fileSystemMock.Setup(fs => fs.FileExists(_testPaths.ManifestPath)).Returns(false);

            var manager = CreateManager();
            await manager.LoadSnapshotAsync(CancellationToken.None);

            Assert.That(manager.GetTmpDirectoryPath(), Is.EqualTo(_testPaths.TmpDirectory));
        }

        #endregion

        #region SnapshotFileAsync Tests

        [Test]
        public void SnapshotFileAsync_Throws_WhenNotInBatchMode()
        {
            var manager = CreateManager();

            Assert.That(async () => await manager.SnapshotFileAsync("C:\\test.txt", SnapshotChangeStatus.BeforeModify, CancellationToken.None),
                Throws.InstanceOf<InvalidOperationException>());
        }

        [Test]
        public async Task SnapshotFileAsync_DoesNotLoadManifest_IfAlreadyLoaded()
        {
            _fileSystemMock.Setup(fs => fs.FileExists(_testPaths.ManifestPath)).Returns(false);

            var manager = CreateManager();
            await manager.LoadSnapshotAsync(CancellationToken.None);
            await manager.BeginBatchAsync(CancellationToken.None);

            var relPath = "test.txt";
            var absPath = Path.Combine(SolutionDir, relPath);
            var resolved = absPath;

            _pathResolverMock.Setup(r => r.IsPathInsideDirectory(absPath, SolutionDir)).Returns(true);
            _pathResolverMock.Setup(r => r.TryGetRelativePath(absPath, SolutionDir, out relPath)).Returns(true);
            _fileSystemMock.Setup(fs => fs.FileExists(absPath)).Returns(true);
            _fileSystemMock.Setup(fs => fs.GetFileInfo(absPath)).Returns((100L, DateTime.UtcNow));

            await manager.SnapshotFileAsync(absPath, SnapshotChangeStatus.BeforeModify, CancellationToken.None);

            // Verify we didn't try to read the manifest again
            _fileSystemMock.Verify(fs => fs.ReadAllTextAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        }

        [Test]
        public async Task SnapshotFileAsync_LoadsManifest_IfNotLoaded()
        {
            _fileSystemMock.Setup(fs => fs.FileExists(_testPaths.ManifestPath)).Returns(false);

            var manager = CreateManager();
            await manager.BeginBatchAsync(CancellationToken.None);

            var relPath = "test.txt";
            var absPath = Path.Combine(SolutionDir, relPath);

            _pathResolverMock.Setup(r => r.IsPathInsideDirectory(absPath, SolutionDir)).Returns(true);
            _pathResolverMock.Setup(r => r.TryGetRelativePath(absPath, SolutionDir, out relPath)).Returns(true);
            _fileSystemMock.Setup(fs => fs.FileExists(absPath)).Returns(true);
            _fileSystemMock.Setup(fs => fs.GetFileInfo(absPath)).Returns((100L, DateTime.UtcNow));

            await manager.SnapshotFileAsync(absPath, SnapshotChangeStatus.BeforeModify, CancellationToken.None);

            // Manifest should have been written
            _fileSystemMock.Verify(fs => fs.WriteAllBytesAsync(It.IsAny<string>(), It.IsAny<byte[]>(), It.IsAny<CancellationToken>()), Times.AtLeastOnce);
        }
        public void SnapshotFileAsync_Throws_WhenFileOutsideSolution()
        {
            _fileSystemMock.Setup(fs => fs.FileExists(_testPaths.ManifestPath)).Returns(false);

            var manager = CreateManager();
            manager.BeginBatchAsync(CancellationToken.None).GetAwaiter().GetResult();

            _pathResolverMock.Setup(r => r.IsPathInsideDirectory(@"C:\Outside\test.txt", SolutionDir)).Returns(false);

            Assert.That(async () => await manager.SnapshotFileAsync(@"C:\Outside\test.txt", SnapshotChangeStatus.BeforeModify, CancellationToken.None),
                Throws.InstanceOf<InvalidOperationException>());
        }

        [Test]
        public async Task SnapshotFileAsync_WithBeforeCreate_SetsStatusToCreated()
        {
            var manager = await SetupManagerWithManifestLoaded();

            var relPath = "newfile.txt";
            var absPath = Path.Combine(SolutionDir, relPath);

            _pathResolverMock.Setup(r => r.IsPathInsideDirectory(absPath, SolutionDir)).Returns(true);
            _pathResolverMock.Setup(r => r.TryGetRelativePath(absPath, SolutionDir, out relPath)).Returns(true);
            _fileSystemMock.Setup(fs => fs.FileExists(absPath)).Returns(false);

            await manager.SnapshotFileAsync(absPath, SnapshotChangeStatus.BeforeCreate, CancellationToken.None);

            var changes = await manager.GetChangedFilesWithStatusAsync(CancellationToken.None);
            var change = changes.FirstOrDefault(c => c.RelativePath == "newfile.txt");
            Assert.That(change, Is.Not.Null);
            Assert.That(change.Status, Is.EqualTo("created"));
        }

        [Test]
        public async Task SnapshotFileAsync_WithBeforeDelete_SetsStatusToDeleted()
        {
            var manager = await SetupManagerWithManifestLoaded();

            var relPath = "deletefile.txt";
            var absPath = Path.Combine(SolutionDir, relPath);

            _pathResolverMock.Setup(r => r.IsPathInsideDirectory(absPath, SolutionDir)).Returns(true);
            _pathResolverMock.Setup(r => r.TryGetRelativePath(absPath, SolutionDir, out relPath)).Returns(true);
            _fileSystemMock.Setup(fs => fs.FileExists(absPath)).Returns(true);
            _fileSystemMock.Setup(fs => fs.GetFileInfo(absPath)).Returns((100L, DateTime.UtcNow));

            await manager.SnapshotFileAsync(absPath, SnapshotChangeStatus.BeforeDelete, CancellationToken.None);

            var changes = await manager.GetChangedFilesWithStatusAsync(CancellationToken.None);
            var change = changes.FirstOrDefault(c => c.RelativePath == "deletefile.txt");
            Assert.That(change, Is.Not.Null);
            Assert.That(change.Status, Is.EqualTo("deleted"));
        }

        [Test]
        public async Task SnapshotFileAsync_WithBeforeModify_SetsStatusToModified()
        {
            var manager = await SetupManagerWithManifestLoaded();

            var relPath = "modifyfile.txt";
            var absPath = Path.Combine(SolutionDir, relPath);

            _pathResolverMock.Setup(r => r.IsPathInsideDirectory(absPath, SolutionDir)).Returns(true);
            _pathResolverMock.Setup(r => r.TryGetRelativePath(absPath, SolutionDir, out relPath)).Returns(true);
            _fileSystemMock.Setup(fs => fs.FileExists(absPath)).Returns(true);
            _fileSystemMock.Setup(fs => fs.GetFileInfo(absPath)).Returns((100L, DateTime.UtcNow));

            await manager.SnapshotFileAsync(absPath, SnapshotChangeStatus.BeforeModify, CancellationToken.None);

            var changes = await manager.GetChangedFilesWithStatusAsync(CancellationToken.None);
            var change = changes.FirstOrDefault(c => c.RelativePath == "modifyfile.txt");
            Assert.That(change, Is.Not.Null);
            Assert.That(change.Status, Is.EqualTo("modified"));
        }

        [Test]
        public async Task SnapshotFileAsync_CopiesBackup_ForExistingFile()
        {
            var manager = await SetupManagerWithManifestLoaded();

            var relPath = "backupfile.txt";
            var absPath = Path.Combine(SolutionDir, relPath);

            _pathResolverMock.Setup(r => r.IsPathInsideDirectory(absPath, SolutionDir)).Returns(true);
            _pathResolverMock.Setup(r => r.TryGetRelativePath(absPath, SolutionDir, out relPath)).Returns(true);
            _fileSystemMock.Setup(fs => fs.FileExists(absPath)).Returns(true);
            _fileSystemMock.Setup(fs => fs.GetFileInfo(absPath)).Returns((100L, DateTime.UtcNow));

            await manager.SnapshotFileAsync(absPath, SnapshotChangeStatus.BeforeModify, CancellationToken.None);

            _fileSystemMock.Verify(fs => fs.CopyFileAsync(absPath,
                It.Is<string>(s => s.StartsWith(_testPaths.FilesDirectory)), It.IsAny<CancellationToken>()), Times.Once);
        }

        [Test]
        public async Task SnapshotFileAsync_DoesNotCopyBackup_ForNewFile()
        {
            var manager = await SetupManagerWithManifestLoaded();

            var relPath = "newfile.txt";
            var absPath = Path.Combine(SolutionDir, relPath);

            _pathResolverMock.Setup(r => r.IsPathInsideDirectory(absPath, SolutionDir)).Returns(true);
            _pathResolverMock.Setup(r => r.TryGetRelativePath(absPath, SolutionDir, out relPath)).Returns(true);
            _fileSystemMock.Setup(fs => fs.FileExists(absPath)).Returns(false);

            await manager.SnapshotFileAsync(absPath, SnapshotChangeStatus.BeforeCreate, CancellationToken.None);

            _fileSystemMock.Verify(fs => fs.CopyFileAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        }

        #endregion

        #region BeginBatchAsync / EndBatchAsync / CancelBatchAsync Tests

        [Test]
        public async Task BeginBatchAsync_SetsBatchingMode()
        {
            _fileSystemMock.Setup(fs => fs.FileExists(_testPaths.ManifestPath)).Returns(false);

            var manager = CreateManager();
            await manager.BeginBatchAsync(CancellationToken.None);

            // Should not throw when SnapshotFileAsync is called (batch is active)
            var relPath = "batchfile.txt";
            var absPath = Path.Combine(SolutionDir, relPath);

            _pathResolverMock.Setup(r => r.IsPathInsideDirectory(absPath, SolutionDir)).Returns(true);
            _pathResolverMock.Setup(r => r.TryGetRelativePath(absPath, SolutionDir, out relPath)).Returns(true);
            _fileSystemMock.Setup(fs => fs.FileExists(absPath)).Returns(true);
            _fileSystemMock.Setup(fs => fs.GetFileInfo(absPath)).Returns((100L, DateTime.UtcNow));

            Assert.DoesNotThrowAsync(async () =>
                await manager.SnapshotFileAsync(absPath, SnapshotChangeStatus.BeforeModify, CancellationToken.None));
        }

        [Test]
        public async Task IsBatchActive_TracksBatchLifetime()
        {
            _fileSystemMock.Setup(fs => fs.FileExists(_testPaths.ManifestPath)).Returns(false);

            var manager = CreateManager();
            Assert.That(manager.IsBatchActive, Is.False, "a fresh manager has no open batch");

            await manager.BeginBatchAsync(CancellationToken.None);
            Assert.That(manager.IsBatchActive, Is.True, "BeginBatchAsync opens the batch");

            await manager.EndBatchAsync(CancellationToken.None);
            Assert.That(manager.IsBatchActive, Is.False, "EndBatchAsync closes the batch");

            await manager.BeginBatchAsync(CancellationToken.None);
            await manager.CancelBatchAsync(CancellationToken.None);
            Assert.That(manager.IsBatchActive, Is.False, "CancelBatchAsync closes the batch");
        }

        [Test]
        public async Task EndBatchAsync_RemovesUnchangedFiles_FileCreatedThenDeleted()
        {
            var backupId = Guid.NewGuid();
            var manifestJson = CreateManifestJsonWithFile(backupId, "temp.txt", existedAtSnapshot: false);

            _fileSystemMock.Setup(fs => fs.FileExists(_testPaths.ManifestPath)).Returns(true);
            _fileSystemMock.Setup(fs => fs.ReadAllTextAsync(_testPaths.ManifestPath, It.IsAny<CancellationToken>()))
                .ReturnsAsync(manifestJson);
            SetupValidRelativePath("temp.txt");

            var manager = CreateManager();
            await manager.LoadSnapshotAsync(CancellationToken.None);

            // Simulate: file was created in batch but then doesn't exist anymore
            await manager.BeginBatchAsync(CancellationToken.None);
            var absPath = Path.Combine(SolutionDir, "temp.txt");
            _fileSystemMock.Setup(fs => fs.FileExists(absPath)).Returns(true);
            _fileSystemMock.Setup(fs => fs.GetFileInfo(absPath)).Returns((100L, DateTime.UtcNow));

            var relPath = "temp.txt";
            _pathResolverMock.Setup(r => r.IsPathInsideDirectory(absPath, SolutionDir)).Returns(true);
            _pathResolverMock.Setup(r => r.TryGetRelativePath(absPath, SolutionDir, out relPath)).Returns(true);

            await manager.SnapshotFileAsync(absPath, SnapshotChangeStatus.BeforeCreate, CancellationToken.None);

            var bakPath = _testPaths.GetBackupPath(backupId);
            _fileSystemMock.Setup(fs => fs.FileExists(bakPath)).Returns(false);
            // Simulate the file was deleted after being created in batch
            _fileSystemMock.Setup(fs => fs.FileExists(absPath)).Returns(false);
            await manager.EndBatchAsync(CancellationToken.None);

            var files = await manager.GetChangedFilesAsync(CancellationToken.None);
            Assert.That(files, Does.Not.Contain("temp.txt"));
        }

        [Test]
        public async Task EndBatchAsync_SavesManifestAndFiresEvent()
        {
            _fileSystemMock.Setup(fs => fs.FileExists(_testPaths.ManifestPath)).Returns(false);

            var manager = CreateManager();
            await manager.LoadSnapshotAsync(CancellationToken.None);

            IReadOnlyList<SnapshotFileChange> notifiedFiles = null;
            manager.SnapshotChangedAsync += files => { notifiedFiles = files; return Task.CompletedTask; };

            await manager.BeginBatchAsync(CancellationToken.None);
            await manager.EndBatchAsync(CancellationToken.None);

            Assert.That(notifiedFiles, Is.Not.Null);
        }

        [Test]
        public async Task CancelBatchAsync_ClearsBatchState()
        {
            _fileSystemMock.Setup(fs => fs.FileExists(_testPaths.ManifestPath)).Returns(false);

            var manager = CreateManager();
            await manager.LoadSnapshotAsync(CancellationToken.None);
            await manager.BeginBatchAsync(CancellationToken.None);
            await manager.CancelBatchAsync(CancellationToken.None);

            // After cancel, SnapshotFileAsync should throw because batch not active
            Assert.That(async () =>
                await manager.SnapshotFileAsync(@"C:\test.txt", SnapshotChangeStatus.BeforeModify, CancellationToken.None),
                Throws.InstanceOf<InvalidOperationException>());
        }

        [Test]
        public void CancelBatchAsync_WhenNotBatching_DoesNothing()
        {
            var manager = CreateManager();
            Assert.DoesNotThrowAsync(async () => await manager.CancelBatchAsync(CancellationToken.None));
        }

        [Test]
        public async Task EndBatchAsync_WithCancellationTokenNone_ClosesBatch_AndAllowsRollback()
        {
            _fileSystemMock.Setup(fs => fs.FileExists(_testPaths.ManifestPath)).Returns(false);

            var manager = CreateManager();
            await manager.BeginBatchAsync(CancellationToken.None);
            await manager.EndBatchAsync(CancellationToken.None);

            Assert.That(manager.IsBatchActive, Is.False, "EndBatchAsync must close the batch");
            Assert.DoesNotThrowAsync(async () => await manager.RollbackAllAsync(CancellationToken.None));
        }

        [Test]
        public async Task EndBatchAsync_WithCancelledToken_Throws_AndKeepsBatchActive()
        {
            _fileSystemMock.Setup(fs => fs.FileExists(_testPaths.ManifestPath)).Returns(false);

            var manager = CreateManager();
            await manager.BeginBatchAsync(CancellationToken.None);

            using (var cts = new CancellationTokenSource())
            {
                cts.Cancel();

                Assert.That(async () => await manager.EndBatchAsync(cts.Token),
                    Throws.InstanceOf<OperationCanceledException>(),
                    "a cancelled token fails the lock acquisition before _isBatching is reset");

                Assert.That(manager.IsBatchActive, Is.True,
                    "the batch stays open: callers such as ChatSessionOrchestrator must pass CancellationToken.None");

                Assert.That(async () => await manager.RollbackAllAsync(CancellationToken.None),
                    Throws.InstanceOf<InvalidOperationException>(),
                    "this is the error the Changes panel used to hit after Stop");
            }
        }

        #endregion

        #region RollbackAllAsync Tests

        [Test]
        public void RollbackAllAsync_Throws_WhenBatchActive()
        {
            _fileSystemMock.Setup(fs => fs.FileExists(_testPaths.ManifestPath)).Returns(false);

            var manager = CreateManager();
            manager.LoadSnapshotAsync(CancellationToken.None).GetAwaiter().GetResult();
            manager.BeginBatchAsync(CancellationToken.None).GetAwaiter().GetResult();

            Assert.That(async () => await manager.RollbackAllAsync(CancellationToken.None),
                Throws.InstanceOf<InvalidOperationException>());
        }

        [Test]
        public void RollbackAllAsync_DoesNothing_WhenNoManifest()
        {
            var manager = CreateManager();
            Assert.DoesNotThrowAsync(async () => await manager.RollbackAllAsync(CancellationToken.None));
        }

        [Test]
        public void RollbackAllAsync_DoesNothing_WhenNoFiles()
        {
            _fileSystemMock.Setup(fs => fs.FileExists(_testPaths.ManifestPath)).Returns(false);

            var manager = CreateManager();
            manager.LoadSnapshotAsync(CancellationToken.None).GetAwaiter().GetResult();
            Assert.DoesNotThrowAsync(async () => await manager.RollbackAllAsync(CancellationToken.None));
        }

        [Test]
        public async Task RollbackAllAsync_RestoresExistedFilesAndDeletesCreatedFiles()
        {
            var backupIdExisting = Guid.NewGuid();
            var backupIdNew = Guid.NewGuid();
            var manifestJson = $@"{{
                ""solutionRoot"":""C:\\Solution"",
                ""createdAt"":""2024-01-01T00:00:00Z"",
                ""files"":[
                    {{""relativePath"":""existing.txt"",""backupId"":""{backupIdExisting:N}"",""existedAtSnapshot"":true,""fileSize"":100,""lastWriteTimeUtc"":""2024-01-01T00:00:00Z""}},
                    {{""relativePath"":""newly_created.txt"",""backupId"":""{backupIdNew:N}"",""existedAtSnapshot"":false,""fileSize"":0,""lastWriteTimeUtc"":""0001-01-01T00:00:00Z""}}
                ]
            }}";

            _fileSystemMock.Setup(fs => fs.FileExists(_testPaths.ManifestPath)).Returns(true);
            _fileSystemMock.Setup(fs => fs.ReadAllTextAsync(_testPaths.ManifestPath, It.IsAny<CancellationToken>()))
                .ReturnsAsync(manifestJson);
            SetupValidRelativePath("existing.txt");
            SetupValidRelativePath("newly_created.txt");

            var existingBakPath = _testPaths.GetBackupPath(backupIdExisting);
            var newBakPath = _testPaths.GetBackupPath(backupIdNew);

            _fileSystemMock.Setup(fs => fs.FileExists(existingBakPath)).Returns(true);
            _fileSystemMock.Setup(fs => fs.FileExists(Path.Combine(SolutionDir, "newly_created.txt"))).Returns(true);

            var manager = CreateManager();
            await manager.LoadSnapshotAsync(CancellationToken.None);

            await manager.RollbackAllAsync(CancellationToken.None);

            // Existing file should be restored from backup
            _fileSystemMock.Verify(fs => fs.CopyFileAsync(existingBakPath,
                Path.Combine(SolutionDir, "existing.txt"), It.IsAny<CancellationToken>()), Times.Once);

            // Newly created file should be deleted
            _fileSystemMock.Verify(fs => fs.Delete(Path.Combine(SolutionDir, "newly_created.txt")), Times.AtLeastOnce);

            // Backup files should be cleaned
            _fileSystemMock.Verify(fs => fs.Delete(existingBakPath), Times.AtLeastOnce);
        }

        [Test]
        public async Task RollbackAllAsync_FiresSnapshotChanged_WithEmptyList()
        {
            var backupId = Guid.NewGuid();
            var manifestJson = CreateManifestJsonWithFile(backupId, "rollback.txt", existedAtSnapshot: true);

            _fileSystemMock.Setup(fs => fs.FileExists(_testPaths.ManifestPath)).Returns(true);
            _fileSystemMock.Setup(fs => fs.ReadAllTextAsync(_testPaths.ManifestPath, It.IsAny<CancellationToken>()))
                .ReturnsAsync(manifestJson);
            SetupValidRelativePath("rollback.txt");

            var bakPath = _testPaths.GetBackupPath(backupId);
            _fileSystemMock.Setup(fs => fs.FileExists(bakPath)).Returns(true);

            var manager = CreateManager();
            await manager.LoadSnapshotAsync(CancellationToken.None);

            IReadOnlyList<SnapshotFileChange> notifiedFiles = null;
            manager.SnapshotChangedAsync += files => { notifiedFiles = files; return Task.CompletedTask; };

            await manager.RollbackAllAsync(CancellationToken.None);

            Assert.That(notifiedFiles, Is.Not.Null);
            Assert.That(notifiedFiles.Count, Is.EqualTo(0));
        }

        #endregion

        #region RollbackFilesAsync Tests

        [Test]
        public void RollbackFilesAsync_Throws_WhenBatchActive()
        {
            _fileSystemMock.Setup(fs => fs.FileExists(_testPaths.ManifestPath)).Returns(false);

            var manager = CreateManager();
            manager.LoadSnapshotAsync(CancellationToken.None).GetAwaiter().GetResult();
            manager.BeginBatchAsync(CancellationToken.None).GetAwaiter().GetResult();

            Assert.That(async () => await manager.RollbackFilesAsync(new[] { "file.txt" }, CancellationToken.None),
                Throws.InstanceOf<InvalidOperationException>());
        }

        [Test]
        public async Task RollbackFilesAsync_ThrowsAggregateException_WhenAllPathsInvalid()
        {
            _fileSystemMock.Setup(fs => fs.FileExists(_testPaths.ManifestPath)).Returns(false);

            var manager = CreateManager();
            await manager.LoadSnapshotAsync(CancellationToken.None);

            var resolved = (string)null;
            _pathResolverMock.Setup(r => r.TryResolveFilePath("outside.txt", SolutionDir, out resolved))
                .Returns(false);

            Assert.That(async () =>
                await manager.RollbackFilesAsync(new[] { "outside.txt" }, CancellationToken.None),
                Throws.InstanceOf<AggregateException>());
        }

        [Test]
        public void RollbackFilesAsync_DoesNothing_WhenNoManifest()
        {
            SetupValidRelativePath("file.txt");
            var manager = CreateManager();
            Assert.DoesNotThrowAsync(async () =>
                await manager.RollbackFilesAsync(new[] { "file.txt" }, CancellationToken.None));
        }

        [Test]
        public async Task RollbackFilesAsync_RestoresSpecifiedFiles()
        {
            var backupId = Guid.NewGuid();
            var manifestJson = $@"{{
                ""solutionRoot"":""C:\\Solution"",
                ""createdAt"":""2024-01-01T00:00:00Z"",
                ""files"":[
                    {{""relativePath"":""rollback_this.txt"",""backupId"":""{backupId:N}"",""existedAtSnapshot"":true,""fileSize"":100,""lastWriteTimeUtc"":""2024-01-01T00:00:00Z""}},
                    {{""relativePath"":""keep_this.txt"",""backupId"":""{Guid.NewGuid():N}"",""existedAtSnapshot"":true,""fileSize"":200,""lastWriteTimeUtc"":""2024-01-01T00:00:00Z""}}
                ]
            }}";

            _fileSystemMock.Setup(fs => fs.FileExists(_testPaths.ManifestPath)).Returns(true);
            _fileSystemMock.Setup(fs => fs.ReadAllTextAsync(_testPaths.ManifestPath, It.IsAny<CancellationToken>()))
                .ReturnsAsync(manifestJson);
            SetupValidRelativePath("rollback_this.txt");
            SetupValidRelativePath("keep_this.txt");

            var rollbackBakPath = _testPaths.GetBackupPath(backupId);
            _fileSystemMock.Setup(fs => fs.FileExists(rollbackBakPath)).Returns(true);

            var manager = CreateManager();
            await manager.LoadSnapshotAsync(CancellationToken.None);

            await manager.RollbackFilesAsync(new[] { "rollback_this.txt" }, CancellationToken.None);

            _fileSystemMock.Verify(fs => fs.CopyFileAsync(rollbackBakPath,
                Path.Combine(SolutionDir, "rollback_this.txt"), It.IsAny<CancellationToken>()), Times.Once);
        }

        #endregion

        #region CommitAllAsync Tests

        [Test]
        public void CommitAllAsync_Throws_WhenBatchActive()
        {
            _fileSystemMock.Setup(fs => fs.FileExists(_testPaths.ManifestPath)).Returns(false);

            var manager = CreateManager();
            manager.LoadSnapshotAsync(CancellationToken.None).GetAwaiter().GetResult();
            manager.BeginBatchAsync(CancellationToken.None).GetAwaiter().GetResult();

            Assert.That(async () => await manager.CommitAllAsync(CancellationToken.None),
                Throws.InstanceOf<InvalidOperationException>());
        }

        [Test]
        public void CommitAllAsync_DoesNothing_WhenNoManifest()
        {
            var manager = CreateManager();
            Assert.DoesNotThrowAsync(async () => await manager.CommitAllAsync(CancellationToken.None));
        }

        [Test]
        public async Task CommitAllAsync_DeletesAllBackupsAndClearsState()
        {
            var backupId1 = Guid.NewGuid();
            var backupId2 = Guid.NewGuid();
            var manifestJson = $@"{{
                ""solutionRoot"":""C:\\Solution"",
                ""createdAt"":""2024-01-01T00:00:00Z"",
                ""files"":[
                    {{""relativePath"":""file1.txt"",""backupId"":""{backupId1:N}"",""existedAtSnapshot"":true,""fileSize"":100,""lastWriteTimeUtc"":""2024-01-01T00:00:00Z""}},
                    {{""relativePath"":""file2.txt"",""backupId"":""{backupId2:N}"",""existedAtSnapshot"":false,""fileSize"":0,""lastWriteTimeUtc"":""0001-01-01T00:00:00Z""}}
                ]
            }}";

            _fileSystemMock.Setup(fs => fs.FileExists(_testPaths.ManifestPath)).Returns(true);
            _fileSystemMock.Setup(fs => fs.ReadAllTextAsync(_testPaths.ManifestPath, It.IsAny<CancellationToken>()))
                .ReturnsAsync(manifestJson);
            SetupValidRelativePath("file1.txt");
            SetupValidRelativePath("file2.txt");

            _fileSystemMock.Setup(fs => fs.FileExists(_testPaths.GetBackupPath(backupId1))).Returns(true);
            _fileSystemMock.Setup(fs => fs.FileExists(_testPaths.GetBackupPath(backupId2))).Returns(true);

            var manager = CreateManager();
            await manager.LoadSnapshotAsync(CancellationToken.None);

            await manager.CommitAllAsync(CancellationToken.None);

            _fileSystemMock.Verify(fs => fs.Delete(_testPaths.GetBackupPath(backupId1)), Times.AtLeastOnce);
            _fileSystemMock.Verify(fs => fs.Delete(_testPaths.GetBackupPath(backupId2)), Times.AtLeastOnce);

            var files = await manager.GetChangedFilesAsync(CancellationToken.None);
            Assert.That(files, Is.Empty);
        }

        #endregion

        #region CommitFilesAsync Tests

        [Test]
        public void CommitFilesAsync_Throws_WhenBatchActive()
        {
            _fileSystemMock.Setup(fs => fs.FileExists(_testPaths.ManifestPath)).Returns(false);

            var manager = CreateManager();
            manager.LoadSnapshotAsync(CancellationToken.None).GetAwaiter().GetResult();
            manager.BeginBatchAsync(CancellationToken.None).GetAwaiter().GetResult();

            Assert.That(async () => await manager.CommitFilesAsync(new[] { "file.txt" }, CancellationToken.None),
                Throws.InstanceOf<InvalidOperationException>());
        }

        [Test]
        public async Task CommitFilesAsync_DeletesSpecifiedBackups()
        {
            var backupIdCommit = Guid.NewGuid();
            var backupIdKeep = Guid.NewGuid();
            var manifestJson = $@"{{
                ""solutionRoot"":""C:\\Solution"",
                ""createdAt"":""2024-01-01T00:00:00Z"",
                ""files"":[
                    {{""relativePath"":""commit_this.txt"",""backupId"":""{backupIdCommit:N}"",""existedAtSnapshot"":true,""fileSize"":100,""lastWriteTimeUtc"":""2024-01-01T00:00:00Z""}},
                    {{""relativePath"":""keep_this.txt"",""backupId"":""{backupIdKeep:N}"",""existedAtSnapshot"":true,""fileSize"":200,""lastWriteTimeUtc"":""2024-01-01T00:00:00Z""}}
                ]
            }}";

            _fileSystemMock.Setup(fs => fs.FileExists(_testPaths.ManifestPath)).Returns(true);
            _fileSystemMock.Setup(fs => fs.ReadAllTextAsync(_testPaths.ManifestPath, It.IsAny<CancellationToken>()))
                .ReturnsAsync(manifestJson);
            SetupValidRelativePath("commit_this.txt");
            SetupValidRelativePath("keep_this.txt");

            _fileSystemMock.Setup(fs => fs.FileExists(_testPaths.GetBackupPath(backupIdCommit))).Returns(true);
            _fileSystemMock.Setup(fs => fs.FileExists(_testPaths.GetBackupPath(backupIdKeep))).Returns(true);

            var manager = CreateManager();
            await manager.LoadSnapshotAsync(CancellationToken.None);

            await manager.CommitFilesAsync(new[] { "commit_this.txt" }, CancellationToken.None);

            _fileSystemMock.Verify(fs => fs.Delete(_testPaths.GetBackupPath(backupIdCommit)), Times.AtLeastOnce);

            // The non-committed file should remain
            var files = await manager.GetChangedFilesAsync(CancellationToken.None);
            Assert.That(files, Has.Member("keep_this.txt"));
            Assert.That(files, Does.Not.Contain("commit_this.txt"));
        }

        #endregion

        #region Dispose Tests

        [Test]
        public void Dispose_CanBeCalledMultipleTimes()
        {
            var manager = CreateManager();
            Assert.DoesNotThrow(() =>
            {
                manager.Dispose();
                manager.Dispose();
            });
        }

        #endregion

        #region SnapshotChangedAsync Event Tests

        [Test]
        public async Task SnapshotChanged_IsFired_OnEndBatch()
        {
            _fileSystemMock.Setup(fs => fs.FileExists(_testPaths.ManifestPath)).Returns(false);

            var manager = CreateManager();
            await manager.LoadSnapshotAsync(CancellationToken.None);

            IReadOnlyList<SnapshotFileChange> notifiedFiles = null;
            manager.SnapshotChangedAsync += files => { notifiedFiles = files; return Task.CompletedTask; };

            await manager.BeginBatchAsync(CancellationToken.None);
            await manager.EndBatchAsync(CancellationToken.None);

            Assert.That(notifiedFiles, Is.Not.Null);
        }

        #endregion

        #region Workspace change Tests (manager)

        private SnapshotPaths PathsForName(string name)
        {
            string snapshotDir = Path.Combine(_snapshotRoot, name);
            return new SnapshotPaths(
                snapshotDir: snapshotDir,
                filesDirectory: Path.Combine(snapshotDir, "files"),
                tmpDirectory: Path.Combine(snapshotDir, "tmp"),
                manifestPath: Path.Combine(snapshotDir, "manifest.json"));
        }

        private (SnapshotPaths First, SnapshotPaths Second) UsePathsPerWorkspace(string suffixOfTheSecondWorkspace)
        {
            SnapshotPaths first = PathsForName("first");
            SnapshotPaths second = PathsForName("second");

            _pathsFactoryMock.Setup(f => f.Create(It.IsAny<WorkspaceInfo>()))
                .Returns((WorkspaceInfo workspace) =>
                    workspace != null && workspace.RootDirectory != null && workspace.RootDirectory.EndsWith(suffixOfTheSecondWorkspace, StringComparison.OrdinalIgnoreCase)
                        ? second
                        : first);

            return (first, second);
        }

        [Test]
        public async Task LoadSnapshotAsync_AfterSeveralChanges_LoadsTheManifestOfTheLastWorkspace()
        {
            _fileSystemMock.Setup(fs => fs.FileExists(It.IsAny<string>())).Returns(false);
            _fileSystemMock.Setup(fs => fs.ReadAllTextAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync("{}");

            SnapshotPaths pathsA = PathsForName("A");
            SnapshotPaths pathsB = PathsForName("B");
            SnapshotPaths pathsC = PathsForName("C");
            _pathsFactoryMock.Setup(f => f.Create(It.IsAny<WorkspaceInfo>()))
                .Returns((WorkspaceInfo workspace) => workspace.RootDirectory == @"C:\A" ? pathsA : workspace.RootDirectory == @"C:\B" ? pathsB : pathsC);

            var manager = CreateManager();

            _workspace.Set(WorkspaceInfo.Solution(@"C:\A", @"C:\A\A.sln"));
            await manager.LoadSnapshotAsync(CancellationToken.None);
            _workspace.Set(WorkspaceInfo.Solution(@"C:\B", @"C:\B\B.sln"));
            await manager.LoadSnapshotAsync(CancellationToken.None);
            _workspace.Set(WorkspaceInfo.Solution(@"C:\C", @"C:\C\C.sln"));
            await manager.LoadSnapshotAsync(CancellationToken.None);

            _fileSystemMock.Verify(fs => fs.WriteAllBytesAsync(pathsA.ManifestPath + ".tmp", It.IsAny<byte[]>(), It.IsAny<CancellationToken>()), Times.Once);
            _fileSystemMock.Verify(fs => fs.WriteAllBytesAsync(pathsB.ManifestPath + ".tmp", It.IsAny<byte[]>(), It.IsAny<CancellationToken>()), Times.Once);
            _fileSystemMock.Verify(fs => fs.WriteAllBytesAsync(pathsC.ManifestPath + ".tmp", It.IsAny<byte[]>(), It.IsAny<CancellationToken>()), Times.Once);
        }

        [Test]
        public async Task LoadSnapshotAsync_WhenTheWorkspaceChangesMidBatch_WritesTheManifestOfTheOldWorkspaceAndDropsTheBatch()
        {
            _fileSystemMock.Setup(fs => fs.FileExists(It.IsAny<string>())).Returns(false);
            _fileSystemMock.Setup(fs => fs.ReadAllTextAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync("{}");
            _fileSystemMock.Setup(fs => fs.CopyFileAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
            _fileSystemMock.Setup(fs => fs.GetFileInfo(It.IsAny<string>())).Returns((10L, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc)));

            var (pathsA, pathsB) = UsePathsPerWorkspace(@"\B");

            _workspace.Set(WorkspaceInfo.Solution(@"C:\A", @"C:\A\A.sln"));
            var manager = CreateManager();
            await manager.BeginBatchAsync(CancellationToken.None);

            string file = Path.Combine(@"C:\A", "a.cs");
            string relative = "a.cs";
            _pathResolverMock.Setup(r => r.IsPathInsideDirectory(file, @"C:\A")).Returns(true);
            _pathResolverMock.Setup(r => r.TryGetRelativePath(file, @"C:\A", out relative)).Returns(true);
            await manager.SnapshotFileAsync(file, SnapshotChangeStatus.BeforeModify, CancellationToken.None);

            _workspace.Set(WorkspaceInfo.Solution(@"C:\B", @"C:\B\B.sln"));
            await manager.LoadSnapshotAsync(CancellationToken.None);

            _fileSystemMock.Verify(fs => fs.WriteAllBytesAsync(pathsA.ManifestPath + ".tmp", It.IsAny<byte[]>(), It.IsAny<CancellationToken>()), Times.AtLeastOnce,
                "the changes of the workspace that was open are on disk before its state is dropped");
            _fileSystemMock.Verify(fs => fs.WriteAllBytesAsync(pathsB.ManifestPath + ".tmp", It.IsAny<byte[]>(), It.IsAny<CancellationToken>()), Times.Once);
            Assert.That(manager.IsBatchActive, Is.False, "a batch of the closed workspace is not carried into the next one");
        }

        [TestCase("RollbackAll")]
        [TestCase("RollbackFiles")]
        [TestCase("CommitAll")]
        [TestCase("CommitFiles")]
        public async Task LoadSnapshotAsync_WhenTheWorkspaceChangesDuringAnOperation_LoadsTheNewWorkspaceAfterItEnds(string operationName)
        {
            const string rootA = @"C:\A";
            const string manifestA = @"{
                ""solutionRoot"":""C:\\A"",
                ""createdAt"":""2024-01-01T00:00:00Z"",
                ""files"":[
                    {""relativePath"":""a.cs"",""backupId"":""aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa"",""existedAtSnapshot"":true,""fileSize"":10,""lastWriteTimeUtc"":""2024-01-01T00:00:00Z""}
                ]
            }";

            var (pathsA, pathsB) = UsePathsPerWorkspace(@"\B");

            _fileSystemMock.Setup(fs => fs.FileExists(It.IsAny<string>())).Returns(true);
            _fileSystemMock.Setup(fs => fs.FileExists(pathsB.ManifestPath)).Returns(false);
            _fileSystemMock.Setup(fs => fs.ReadAllTextAsync(pathsA.ManifestPath, It.IsAny<CancellationToken>())).ReturnsAsync(manifestA);

            string resolved = Path.Combine(rootA, "a.cs");
            _pathResolverMock.Setup(r => r.TryResolveFilePath("a.cs", rootA, out resolved)).Returns(true);
            _pathResolverMock.Setup(r => r.IsPathInsideDirectory(resolved, rootA)).Returns(true);

            _workspace.Set(WorkspaceInfo.Solution(rootA, @"C:\A\A.sln"));
            var manager = CreateManager();
            await manager.LoadSnapshotAsync(CancellationToken.None);

            // Every operation saves the manifest, so it stops there.
            var saveStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _fileSystemMock.Setup(fs => fs.WriteAllBytesAsync(pathsA.ManifestPath + ".tmp", It.IsAny<byte[]>(), It.IsAny<CancellationToken>()))
                .Returns(async () => { saveStarted.TrySetResult(true); await release.Task; });

            Task operation = StartOperation(manager, operationName, "a.cs");
            await saveStarted.Task;

            _workspace.Set(WorkspaceInfo.Solution(@"C:\B", @"C:\B\B.sln"));
            Task load = manager.LoadSnapshotAsync(CancellationToken.None);
            await Task.Delay(50);
            Assert.That(load.IsCompleted, Is.False, "loading another workspace waits for the operation to end");

            release.SetResult(true);
            await Task.WhenAll(operation, load);

            _fileSystemMock.Verify(fs => fs.WriteAllBytesAsync(pathsB.ManifestPath + ".tmp", It.IsAny<byte[]>(), It.IsAny<CancellationToken>()), Times.Once);
            Assert.That(Directory.Exists(pathsA.SnapshotDir), Is.False, "the finished operation removes the snapshot folder of its own workspace");
            Assert.That(Directory.Exists(pathsB.SnapshotDir), Is.True, "the snapshot folder of the new workspace stays");
            Assert.That(manager.GetTmpDirectoryPath(), Is.EqualTo(pathsB.TmpDirectory), "the manifest of the new workspace stays loaded");
        }

        private static Task StartOperation(SnapshotManager manager, string name, params string[] relativePaths)
        {
            switch (name)
            {
                case "RollbackAll":
                    return manager.RollbackAllAsync(CancellationToken.None);
                case "RollbackFiles":
                    return manager.RollbackFilesAsync(relativePaths, CancellationToken.None);
                case "CommitAll":
                    return manager.CommitAllAsync(CancellationToken.None);
                case "CommitFiles":
                    return manager.CommitFilesAsync(relativePaths, CancellationToken.None);
                default:
                    throw new ArgumentException($"Unknown operation '{name}'.", nameof(name));
            }
        }

        [TestCase("RollbackAll")]
        [TestCase("RollbackFiles")]
        public async Task Rollback_WhenOneFileFails_KeepsItWithItsBackupAndCanBeRepeated(string operationName)
        {
            var goodId = Guid.NewGuid();
            var lockedId = Guid.NewGuid();
            string manifest = $@"{{
                ""solutionRoot"":""C:\\Solution"",
                ""createdAt"":""2024-01-01T00:00:00Z"",
                ""files"":[
                    {{""relativePath"":""locked.cs"",""backupId"":""{lockedId:N}"",""existedAtSnapshot"":true,""fileSize"":10,""lastWriteTimeUtc"":""2024-01-01T00:00:00Z""}},
                    {{""relativePath"":""good.cs"",""backupId"":""{goodId:N}"",""existedAtSnapshot"":true,""fileSize"":10,""lastWriteTimeUtc"":""2024-01-01T00:00:00Z""}}
                ]
            }}";

            _fileSystemMock.Setup(fs => fs.FileExists(It.IsAny<string>())).Returns(true);
            _fileSystemMock.Setup(fs => fs.ReadAllTextAsync(_testPaths.ManifestPath, It.IsAny<CancellationToken>())).ReturnsAsync(manifest);
            SetupValidRelativePath("locked.cs");
            SetupValidRelativePath("good.cs");

            string lockedFile = Path.Combine(SolutionDir, "locked.cs");
            string lockedBackup = _testPaths.GetBackupPath(lockedId);
            bool locked = true;
            _lockManagerMock.Setup(l => l.WaitAsync(lockedFile, It.IsAny<CancellationToken>()))
                .Returns(() => locked ? Task.FromException(new IOException("The file is in use.")) : Task.CompletedTask);

            var manager = CreateManager();
            await manager.LoadSnapshotAsync(CancellationToken.None);

            IReadOnlyList<SnapshotFileChange> notified = null;
            manager.SnapshotChangedAsync += files => { notified = files; return Task.CompletedTask; };

            Assert.ThrowsAsync<AggregateException>(() => StartOperation(manager, operationName, "locked.cs", "good.cs"));

            Assert.That(await manager.GetChangedFilesAsync(CancellationToken.None), Is.EqualTo(new[] { "locked.cs" }), "only the file that failed stays");
            Assert.That(notified.Select(f => f.RelativePath), Is.EqualTo(new[] { "locked.cs" }));
            _fileSystemMock.Verify(fs => fs.Delete(lockedBackup), Times.Never);
            Assert.That(Directory.Exists(_testPaths.SnapshotDir), Is.True, "the backups stay on disk");

            _searchCacheMock.Verify(c => c.Clear(), Times.Once, "a rollback changes files on disk even when one of them failed");

            locked = false;
            await StartOperation(manager, operationName, "locked.cs");
            _searchCacheMock.Verify(c => c.Clear(), Times.Exactly(2));

            Assert.That(await manager.GetChangedFilesAsync(CancellationToken.None), Is.Empty);
            Assert.That(Directory.Exists(_testPaths.SnapshotDir), Is.False);
        }

        [TestCase("RollbackAll")]
        [TestCase("RollbackFiles")]
        [TestCase("RollbackRequest")]
        public async Task Rollback_StoppedWhileAFileIsCopied_FinishesThatFileAndLeavesTheNext(string operationName)
        {
            string manifest = $@"{{
                ""solutionRoot"":""C:\\Solution"",
                ""createdAt"":""2024-01-01T00:00:00Z"",
                ""files"":[
                    {{""relativePath"":""first.cs"",""backupId"":""{Guid.NewGuid():N}"",""existedAtSnapshot"":true,""requestId"":""{RequestOne}""}},
                    {{""relativePath"":""next.cs"",""backupId"":""{Guid.NewGuid():N}"",""existedAtSnapshot"":true,""requestId"":""{RequestOne}""}}
                ]
            }}";

            _fileSystemMock.Setup(fs => fs.FileExists(It.IsAny<string>())).Returns(true);
            _fileSystemMock.Setup(fs => fs.ReadAllTextAsync(_testPaths.ManifestPath, It.IsAny<CancellationToken>())).ReturnsAsync(manifest);
            SetupValidRelativePath("first.cs");
            SetupValidRelativePath("next.cs");

            var manager = CreateManager();
            await manager.LoadSnapshotAsync(CancellationToken.None);

            using (var stop = new CancellationTokenSource())
            {
                _lockManagerMock.Setup(l => l.WaitAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                    .Returns<string, CancellationToken>((path, ct) => ct.IsCancellationRequested ? Task.FromCanceled(ct) : Task.CompletedTask);
                _fileSystemMock.Setup(fs => fs.CopyFileAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
                    .Returns<string, string, CancellationToken>((source, target, ct) =>
                    {
                        stop.Cancel();
                        return ct.IsCancellationRequested ? Task.FromCanceled(ct) : Task.CompletedTask;
                    });

                Assert.ThrowsAsync<AggregateException>(() =>
                    operationName == "RollbackAll" ? manager.RollbackAllAsync(stop.Token)
                    : operationName == "RollbackFiles" ? manager.RollbackFilesAsync(new[] { "first.cs", "next.cs" }, stop.Token)
                    : manager.RollbackRequestAsync(RequestOne, stop.Token));
            }

            Assert.That(await manager.GetChangedFilesAsync(CancellationToken.None), Is.EqualTo(new[] { "next.cs" }),
                "a copy cut in the middle leaves a broken file, so a stop waits for the file it caught");
        }

        [TestCase("RollbackAll")]
        [TestCase("RollbackFiles")]
        [TestCase("CommitAll")]
        [TestCase("CommitFiles")]
        public async Task Operation_ManifestLocked_KeepsTheListAndCanBeRepeated(string operationName)
        {
            string file = UseSolutionOnDisk("a.cs", "original");
            _pathResolverMock.Setup(r => r.TryResolveFilePath("a.cs", Path.GetDirectoryName(file), out file)).Returns(true);
            var manager = CreateManagerWithDisk();
            await ChangeInOwnBatchAsync(manager, file, "changed");

            IReadOnlyList<SnapshotFileChange> notified = null;
            manager.SnapshotChangedAsync += files => { notified = files; return Task.CompletedTask; };

            using (new FileStream(_testPaths.ManifestPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                Assert.CatchAsync(() => StartOperation(manager, operationName, "a.cs"));

            Assert.That(notified?.Select(f => f.RelativePath), Is.EqualTo(new[] { "a.cs" }), "the panel empties its list on a click, so it needs the list back");
            Assert.That(await manager.GetChangedFilesAsync(CancellationToken.None), Is.EqualTo(new[] { "a.cs" }));

            await StartOperation(manager, operationName, "a.cs");

            Assert.That(await manager.GetChangedFilesAsync(CancellationToken.None), Is.Empty);
            Assert.That(File.ReadAllText(file), Is.EqualTo(operationName.StartsWith("Rollback", StringComparison.Ordinal) ? "original" : "changed"));
            Assert.That(Directory.Exists(_testPaths.SnapshotDir), Is.False);
        }

        [TestCase("RollbackAll")]
        [TestCase("RollbackFiles")]
        [TestCase("RollbackRequest")]
        [TestCase("CommitAll")]
        [TestCase("CommitFiles")]
        [TestCase("EndBatch")]
        public async Task Operation_ManifestLocked_ASubscriberCanUseTheManager(string operationName)
        {
            string file = UseSolutionOnDisk("a.cs", "original");
            _pathResolverMock.Setup(r => r.TryResolveFilePath("a.cs", Path.GetDirectoryName(file), out file)).Returns(true);
            var manager = CreateManagerWithDisk();
            await manager.BeginBatchAsync(RequestOne, false, CancellationToken.None);
            await manager.SnapshotFileAsync(file, SnapshotChangeStatus.BeforeModify, CancellationToken.None);
            File.WriteAllText(file, "changed");
            if (operationName != "EndBatch")
                await manager.EndBatchAsync(CancellationToken.None);

            bool? batchActive = null;
            manager.SnapshotChangedAsync += files => { batchActive = manager.IsBatchActive; return Task.CompletedTask; };

            using (new FileStream(_testPaths.ManifestPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                Task operation = Task.Run(() =>
                    operationName == "EndBatch" ? manager.EndBatchAsync(CancellationToken.None)
                    : operationName == "RollbackRequest" ? manager.RollbackRequestAsync(RequestOne, CancellationToken.None)
                    : StartOperation(manager, operationName, "a.cs"));

                Assert.That(await Task.WhenAny(operation, Task.Delay(TimeSpan.FromSeconds(10))), Is.SameAs(operation),
                    "the list is announced after the lock is released, otherwise the subscriber waits for it forever");
                Assert.CatchAsync(() => operation);
            }

            Assert.That(batchActive, Is.False);
        }

        [TestCase("RollbackAll")]
        [TestCase("RollbackFiles")]
        [TestCase("CommitAll")]
        [TestCase("CommitFiles")]
        public async Task Operation_ManifestLocked_TheFileCanStillBeDiscardedAfterARestart(string operationName)
        {
            string file = UseSolutionOnDisk("a.cs", "original");
            _pathResolverMock.Setup(r => r.TryResolveFilePath("a.cs", Path.GetDirectoryName(file), out file)).Returns(true);
            var manager = CreateManagerWithDisk();
            await ChangeInOwnBatchAsync(manager, file, "changed");

            using (new FileStream(_testPaths.ManifestPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                Assert.CatchAsync(() => StartOperation(manager, operationName, "a.cs"));

            var restarted = CreateManagerWithDisk();
            await restarted.LoadSnapshotAsync(CancellationToken.None);
            Assert.That(await restarted.GetChangedFilesAsync(CancellationToken.None), Is.EqualTo(new[] { "a.cs" }));

            await restarted.RollbackAllAsync(CancellationToken.None);

            Assert.That(File.ReadAllText(file), Is.EqualTo("original"));
        }

        [TestCase("CommitAll")]
        [TestCase("CommitFiles")]
        public async Task Commit_CopyCannotBeDeleted_AcceptsTheFile(string operationName)
        {
            string file = UseSolutionOnDisk("a.cs", "original");
            _pathResolverMock.Setup(r => r.TryResolveFilePath("a.cs", Path.GetDirectoryName(file), out file)).Returns(true);
            var manager = CreateManagerWithDisk();
            await ChangeInOwnBatchAsync(manager, file, "changed");
            _searchCacheMock.Invocations.Clear();

            using (new FileStream(BackupsOnDisk().Single(), FileMode.Open, FileAccess.Read, FileShare.None))
                await StartOperation(manager, operationName, "a.cs");

            Assert.That(await manager.GetChangedFilesAsync(CancellationToken.None), Is.Empty);
            _searchCacheMock.Verify(c => c.Clear(), Times.Never, "an accept does not change files");

            var restarted = CreateManagerWithDisk();
            await restarted.LoadSnapshotAsync(CancellationToken.None);
            Assert.That(await restarted.GetChangedFilesAsync(CancellationToken.None), Is.Empty);
        }

        [Test]
        public async Task EndBatchAsync_UnexpectedError_KeepsTheEarlierChangesInTheList()
        {
            string manifest = $@"{{
                ""solutionRoot"":""C:\\Solution"",
                ""createdAt"":""2024-01-01T00:00:00Z"",
                ""files"":[{{""relativePath"":""a.cs"",""backupId"":""{Guid.NewGuid():N}"",""existedAtSnapshot"":true,""requestId"":""{RequestOne}""}}]
            }}";
            string added = Path.Combine(SolutionDir, "b.cs");
            string addedRelative = "b.cs";
            _fileSystemMock.Setup(fs => fs.FileExists(_testPaths.ManifestPath)).Returns(true);
            _fileSystemMock.Setup(fs => fs.ReadAllTextAsync(_testPaths.ManifestPath, It.IsAny<CancellationToken>())).ReturnsAsync(manifest);
            _pathResolverMock.Setup(r => r.IsPathInsideDirectory(added, SolutionDir)).Returns(true);
            _pathResolverMock.Setup(r => r.TryGetRelativePath(added, SolutionDir, out addedRelative)).Returns(true);

            var manager = CreateManager();
            await manager.BeginBatchAsync(RequestTwo, true, CancellationToken.None);
            await manager.SnapshotFileAsync(added, SnapshotChangeStatus.BeforeCreate, CancellationToken.None);
            _fileSystemMock.Setup(fs => fs.FileExists(added)).Returns(true);
            _fileSystemMock.Setup(fs => fs.WriteAllBytesAsync(_testPaths.ManifestPath + ".tmp", It.IsAny<byte[]>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new InvalidOperationException("unexpected"));

            Assert.ThrowsAsync<InvalidOperationException>(() => manager.EndBatchAsync(CancellationToken.None));

            Assert.That(manager.IsBatchActive, Is.False);
            Assert.That(await manager.GetChangedFilesAsync(CancellationToken.None), Is.EquivalentTo(new[] { "a.cs", "b.cs" }));
        }

        [Test]
        public async Task CommitAllAsync_WhenTheSnapshotDirectoryCannotBeRemoved_StillFinishesAndTheFilesDoNotComeBack()
        {
            string file = UseSolutionOnDisk("a.cs", "original");
            var manager = CreateManagerWithDisk();
            await ChangeInOwnBatchAsync(manager, file, "changed");

            IReadOnlyList<SnapshotFileChange> notified = null;
            manager.SnapshotChangedAsync += files => { notified = files; return Task.CompletedTask; };

            using (new FileStream(Path.Combine(_testPaths.TmpDirectory, "open.cs"), FileMode.Create, FileAccess.Write, FileShare.None))
                await manager.CommitAllAsync(CancellationToken.None);

            Assert.That(notified, Is.Empty);

            var restarted = CreateManagerWithDisk();
            await restarted.LoadSnapshotAsync(CancellationToken.None);
            Assert.That(await restarted.GetChangedFilesAsync(CancellationToken.None), Is.Empty, "the accepted files must not come back from an old manifest");
        }

        [Test]
        public async Task RollbackAllAsync_OldManifestWithADriveRootWithoutSeparator_RestoresUnderTheWorkspaceRoot()
        {
            const string manifest = @"{
                ""solutionRoot"":""D:"",
                ""createdAt"":""2024-01-01T00:00:00Z"",
                ""files"":[
                    {""relativePath"":""src\\a.cs"",""backupId"":""aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa"",""existedAtSnapshot"":true,""fileSize"":10,""lastWriteTimeUtc"":""2024-01-01T00:00:00Z""}
                ]
            }";

            _fileSystemMock.Setup(fs => fs.FileExists(It.IsAny<string>())).Returns(true);
            _fileSystemMock.Setup(fs => fs.ReadAllTextAsync(_testPaths.ManifestPath, It.IsAny<CancellationToken>())).ReturnsAsync(manifest);
            _workspace.Set(WorkspaceInfo.Solution(@"D:\", @"D:\App.sln"));

            var manager = CreateManager();
            await manager.LoadSnapshotAsync(CancellationToken.None);
            await manager.RollbackAllAsync(CancellationToken.None);

            _fileSystemMock.Verify(fs => fs.CopyFileAsync(It.IsAny<string>(), @"D:\src\a.cs", It.IsAny<CancellationToken>()), Times.Once);
        }

        [Test]
        public async Task BeginBatchAsync_WhenAnAcceptArrivesWhileTheManifestLoads_KeepsTheManifestForTheBatch()
        {
            _fileSystemMock.Setup(fs => fs.FileExists(_testPaths.ManifestPath)).Returns(true);

            var readStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _fileSystemMock.Setup(fs => fs.ReadAllTextAsync(_testPaths.ManifestPath, It.IsAny<CancellationToken>()))
                .Returns(async () =>
                {
                    readStarted.TrySetResult(true);
                    await release.Task;
                    return CreateManifestJsonWithFile(Guid.NewGuid(), "old.cs", true);
                });

            var manager = CreateManager();
            Task begin = manager.BeginBatchAsync(CancellationToken.None);
            await readStarted.Task;
            Task accept = manager.CommitAllAsync(CancellationToken.None);

            release.SetResult(true);
            await begin;

            Assert.ThrowsAsync<InvalidOperationException>(() => accept, "the accept finds the batch already open");

            string relative = "new.cs";
            string file = Path.Combine(SolutionDir, relative);
            _pathResolverMock.Setup(r => r.IsPathInsideDirectory(file, SolutionDir)).Returns(true);
            _pathResolverMock.Setup(r => r.TryGetRelativePath(file, SolutionDir, out relative)).Returns(true);
            Assert.DoesNotThrowAsync(() => manager.SnapshotFileAsync(file, SnapshotChangeStatus.BeforeCreate, CancellationToken.None));
        }

        [Test]
        public async Task BeginAndEndBatch_WithoutAnOpenWorkspace_AlwaysClosesTheBatchAndSnapshottingAFileFails()
        {
            _workspace.Set(WorkspaceInfo.None);
            _fileSystemMock.Setup(fs => fs.FileExists(It.IsAny<string>())).Returns(false);

            var manager = CreateManager();
            await manager.BeginBatchAsync(CancellationToken.None);
            Assert.That(manager.IsBatchActive, Is.True);

            var ex = Assert.ThrowsAsync<InvalidOperationException>(
                () => manager.SnapshotFileAsync(Path.Combine(@"C:\A", "a.cs"), SnapshotChangeStatus.BeforeModify, CancellationToken.None));
            Assert.That(ex.Message, Does.Contain("no snapshot manifest"));

            await manager.EndBatchAsync(CancellationToken.None);
            Assert.That(manager.IsBatchActive, Is.False, "a batch always closes, manifest or not");
        }

        #endregion

        #region Several batches (files on disk)

        [Test]
        public async Task SameFileChangedInTwoBatches_KeepsOneBackup_AndRollbackRestoresTheTextBeforeTheFirstChange()
        {
            string file = UseSolutionOnDisk("a.cs", "original");
            var manager = CreateManagerWithDisk();

            await ChangeInOwnBatchAsync(manager, file, "first change");
            await ChangeInOwnBatchAsync(manager, file, "the second change");

            Assert.That(await manager.GetChangedFilesAsync(CancellationToken.None), Is.EqualTo(new[] { "a.cs" }));
            string[] backups = BackupsOnDisk();
            Assert.That(backups, Has.Length.EqualTo(1));
            Assert.That(File.ReadAllText(backups[0]), Is.EqualTo("original"));

            await manager.RollbackAllAsync(CancellationToken.None);

            Assert.That(File.ReadAllText(file), Is.EqualTo("original"));
            Assert.That(await manager.GetChangedFilesAsync(CancellationToken.None), Is.Empty);
        }

        [Test]
        public async Task DifferentFilesChangedInTwoBatches_BothStayInTheList_AndRollbackRestoresBoth()
        {
            string first = UseSolutionOnDisk("a.cs", "original a");
            string second = UseSolutionOnDisk("b.cs", "original b");
            var manager = CreateManagerWithDisk();

            await ChangeInOwnBatchAsync(manager, first, "changed a.cs");
            await ChangeInOwnBatchAsync(manager, second, "changed b.cs");

            Assert.That(await manager.GetChangedFilesAsync(CancellationToken.None), Is.EquivalentTo(new[] { "a.cs", "b.cs" }));

            await manager.RollbackAllAsync(CancellationToken.None);

            Assert.That(File.ReadAllText(first), Is.EqualTo("original a"));
            Assert.That(File.ReadAllText(second), Is.EqualTo("original b"));
        }

        [Test]
        public async Task EndBatchAsync_RemovesUnchangedFiles_WhenFileRevertedToOriginal()
        {
            string file = UseSolutionOnDisk("a.cs", "original");
            var manager = CreateManagerWithDisk();

            await ChangeInOwnBatchAsync(manager, file, "first change");
            await ChangeInOwnBatchAsync(manager, file, "original");

            Assert.That(await manager.GetChangedFilesAsync(CancellationToken.None), Is.Empty);
            Assert.That(BackupsOnDisk(), Is.Empty);
            Assert.That(File.ReadAllText(file), Is.EqualTo("original"));
        }

        [Test]
        public async Task EndBatchAsync_RemovesUnchangedFiles_WhenTheSameTextIsWrittenAgain()
        {
            string file = UseSolutionOnDisk("a.cs", "original");
            var manager = CreateManagerWithDisk();

            await ChangeInOwnBatchAsync(manager, file, "original");

            Assert.That(await manager.GetChangedFilesAsync(CancellationToken.None), Is.Empty);
            Assert.That(BackupsOnDisk(), Is.Empty);
        }

        [Test]
        public async Task EndBatchAsync_KeepsAFileChangedToATextOfTheSameLength()
        {
            string file = UseSolutionOnDisk("a.cs", "value = 1;");
            var manager = CreateManagerWithDisk();

            await ChangeInOwnBatchAsync(manager, file, "value = 2;");

            Assert.That(await manager.GetChangedFilesAsync(CancellationToken.None), Is.EqualTo(new[] { "a.cs" }));

            await manager.RollbackAllAsync(CancellationToken.None);

            Assert.That(File.ReadAllText(file), Is.EqualTo("value = 1;"));
        }

        [Test]
        public async Task EndBatchAsync_WhenAFileCannotBeRead_KeepsItInTheList_AndClosesTheBatch()
        {
            string file = UseSolutionOnDisk("a.cs", "original");
            var manager = CreateManagerWithDisk();

            await manager.BeginBatchAsync(CancellationToken.None);
            await manager.SnapshotFileAsync(file, SnapshotChangeStatus.BeforeModify, CancellationToken.None);

            using (new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                await manager.EndBatchAsync(CancellationToken.None);
            }

            Assert.That(manager.IsBatchActive, Is.False);
            Assert.That(await manager.GetChangedFilesAsync(CancellationToken.None), Is.EqualTo(new[] { "a.cs" }));
            Assert.That(BackupsOnDisk(), Has.Length.EqualTo(1));
        }

        [Test]
        public async Task EndBatchAsync_WhenTheManifestIsNotSaved_KeepsTheBackupTheManifestOnDiskNeeds()
        {
            string file = UseSolutionOnDisk("a.cs", "original");
            var manager = CreateManagerWithDisk();
            await ChangeInOwnBatchAsync(manager, file, "first change");

            string blocker = _testPaths.ManifestPath + ".tmp";
            Directory.CreateDirectory(blocker);
            Assert.That(async () => await ChangeInOwnBatchAsync(manager, file, "original"), Throws.InstanceOf<UnauthorizedAccessException>());
            Directory.Delete(blocker);

            Assert.That(manager.IsBatchActive, Is.False);

            var restarted = CreateManagerWithDisk();
            await restarted.LoadSnapshotAsync(CancellationToken.None);
            Assert.That(await restarted.GetChangedFilesAsync(CancellationToken.None), Is.EqualTo(new[] { "a.cs" }));

            await restarted.RollbackAllAsync(CancellationToken.None);

            Assert.That(File.ReadAllText(file), Is.EqualTo("original"));
        }

        /// <summary>Opens a solution in the temp root of the test and writes one of its files; returns the path of the file.</summary>
        private string UseSolutionOnDisk(string relativePath, string content)
        {
            string root = Path.Combine(_snapshotRoot, "solution");
            string file = Path.Combine(root, relativePath);

            Directory.CreateDirectory(root);
            File.WriteAllText(file, content);

            _workspace.Set(WorkspaceInfo.Solution(root, Path.Combine(root, "Test.sln")));
            _pathResolverMock.Setup(r => r.IsPathInsideDirectory(file, root)).Returns(true);
            _pathResolverMock.Setup(r => r.TryGetRelativePath(file, root, out relativePath)).Returns(true);

            return file;
        }

        private SnapshotManager CreateManagerWithDisk()
        {
            return new SnapshotManager(
                _workspace,
                _pathResolverMock.Object,
                new DefaultFileSystem(),
                _pathsFactoryMock.Object,
                _lockManagerMock.Object, _searchCacheMock.Object);
        }

        private string[] BackupsOnDisk()
        {
            return Directory.GetFiles(_testPaths.FilesDirectory, "*", SearchOption.AllDirectories);
        }

        /// <summary>One tool round that writes one file.</summary>
        private static async Task ChangeInOwnBatchAsync(SnapshotManager manager, string file, string content)
        {
            await manager.BeginBatchAsync(CancellationToken.None);
            await manager.SnapshotFileAsync(file, SnapshotChangeStatus.BeforeModify, CancellationToken.None);
            File.WriteAllText(file, content);
            await manager.EndBatchAsync(CancellationToken.None);
        }

        #endregion

        #region Request-aware batches and rollback of a replaced answer (files on disk)

        private const string RequestOne = "request-1";
        private const string RequestTwo = "request-2";

        [Test]
        public async Task KeepLastRequestOnly_BatchWithoutChanges_KeepsTheListAndTheCopies()
        {
            string file = UseSolutionOnDisk("a.cs", "original");
            var manager = CreateManagerWithDisk();
            await ChangeInRequestBatchAsync(manager, RequestOne, true, file, "first change");
            string[] copies = BackupsOnDisk();

            await manager.BeginBatchAsync(RequestTwo, true, CancellationToken.None);
            await manager.EndBatchAsync(CancellationToken.None);

            Assert.That(await manager.GetChangedFilesAsync(CancellationToken.None), Is.EqualTo(new[] { "a.cs" }),
                "a request that changes nothing accepts nothing");
            Assert.That(BackupsOnDisk(), Is.EquivalentTo(copies));
            Assert.That(File.ReadAllText(file), Is.EqualTo("first change"));
        }

        [Test]
        public async Task KeepLastRequestOnly_SnapshotWithoutAChange_KeepsTheListAndTheCopies()
        {
            string file = UseSolutionOnDisk("a.cs", "original");
            var manager = CreateManagerWithDisk();
            await ChangeInRequestBatchAsync(manager, RequestOne, true, file, "first change");
            string[] copies = BackupsOnDisk();

            await manager.BeginBatchAsync(RequestTwo, true, CancellationToken.None);
            await manager.SnapshotFileAsync(file, SnapshotChangeStatus.BeforeModify, CancellationToken.None);
            await manager.EndBatchAsync(CancellationToken.None);

            Assert.That(await manager.GetChangedFilesAsync(CancellationToken.None), Is.EqualTo(new[] { "a.cs" }));
            Assert.That(BackupsOnDisk(), Is.EquivalentTo(copies),
                "the copy of the state before the request that changed nothing is removed");
            Assert.That((await manager.GetChangedFilesWithStatusAsync(CancellationToken.None))[0].Status, Is.EqualTo("modified"));

            await manager.RollbackAllAsync(CancellationToken.None);

            Assert.That(File.ReadAllText(file), Is.EqualTo("original"), "the rollback point of the earlier request stays");
        }

        [Test]
        public async Task KeepLastRequestOnly_SameContentWrittenAgain_KeepsTheListAndTheCopies()
        {
            string file = UseSolutionOnDisk("a.cs", "original");
            var manager = CreateManagerWithDisk();
            await ChangeInRequestBatchAsync(manager, RequestOne, true, file, "first change");
            string[] copies = BackupsOnDisk();

            await ChangeInRequestBatchAsync(manager, RequestTwo, true, file, "first change");

            Assert.That(await manager.GetChangedFilesAsync(CancellationToken.None), Is.EqualTo(new[] { "a.cs" }));
            Assert.That(BackupsOnDisk(), Is.EquivalentTo(copies));

            await manager.RollbackAllAsync(CancellationToken.None);

            Assert.That(File.ReadAllText(file), Is.EqualTo("original"));
        }

        [Test]
        public async Task KeepLastRequestOnly_OtherFileChanged_DropsTheEarlierChangeAndItsCopy()
        {
            string first = UseSolutionOnDisk("a.cs", "original a");
            string second = UseSolutionOnDisk("b.cs", "original b");
            var manager = CreateManagerWithDisk();
            await ChangeInRequestBatchAsync(manager, RequestOne, true, first, "changed a");
            await ChangeInRequestBatchAsync(manager, RequestTwo, true, second, "changed b");

            Assert.That(await manager.GetChangedFilesAsync(CancellationToken.None), Is.EqualTo(new[] { "b.cs" }));
            Assert.That(BackupsOnDisk(), Has.Length.EqualTo(1), "the copy of the accepted change is deleted");
            Assert.That(File.ReadAllText(first), Is.EqualTo("changed a"), "an accepted change stays on disk");

            await manager.RollbackAllAsync(CancellationToken.None);

            Assert.That(File.ReadAllText(first), Is.EqualTo("changed a"));
            Assert.That(File.ReadAllText(second), Is.EqualTo("original b"));
        }

        [Test]
        public async Task KeepLastRequestOnly_SameFileChanged_RollbackReturnsTheStateBeforeTheNewRequest()
        {
            string file = UseSolutionOnDisk("a.cs", "original");
            var manager = CreateManagerWithDisk();
            await ChangeInRequestBatchAsync(manager, RequestOne, true, file, "first change");
            await ChangeInRequestBatchAsync(manager, RequestTwo, true, file, "second change");

            Assert.That(await manager.GetChangedFilesAsync(CancellationToken.None), Is.EqualTo(new[] { "a.cs" }));
            Assert.That(BackupsOnDisk(), Has.Length.EqualTo(1));

            await manager.RollbackAllAsync(CancellationToken.None);

            Assert.That(File.ReadAllText(file), Is.EqualTo("first change"));
            Assert.That(await manager.GetChangedFilesAsync(CancellationToken.None), Is.Empty);
        }

        [Test]
        public async Task KeepLastRequestOnly_FileCreatedInTheEarlierRequest_BecomesModified_AndRollbackDoesNotDeleteIt()
        {
            string file = UseSolutionOnDisk("new.cs", "temp");
            File.Delete(file);
            var manager = CreateManagerWithDisk();
            await ChangeFilesInRequestBatchAsync(manager, RequestOne, true,
                (file, "created content", SnapshotChangeStatus.BeforeCreate));
            Assert.That((await manager.GetChangedFilesWithStatusAsync(CancellationToken.None))[0].Status, Is.EqualTo("created"));

            await ChangeFilesInRequestBatchAsync(manager, RequestTwo, true,
                (file, "changed", SnapshotChangeStatus.BeforeModify));

            Assert.That((await manager.GetChangedFilesWithStatusAsync(CancellationToken.None))[0].Status, Is.EqualTo("modified"),
                "the file existed before the new request, so it is a modification now");

            await manager.RollbackAllAsync(CancellationToken.None);

            Assert.That(File.Exists(file), Is.True, "a rollback does not delete a file that existed before the new request");
            Assert.That(File.ReadAllText(file), Is.EqualTo("created content"));
            Assert.That(await manager.GetChangedFilesAsync(CancellationToken.None), Is.Empty);
        }

        [Test]
        public async Task KeepLastRequestOnly_TwoBatchesOfOneRequest_KeepTheChangesOfBoth()
        {
            string first = UseSolutionOnDisk("a.cs", "original a");
            string second = UseSolutionOnDisk("b.cs", "original b");
            var manager = CreateManagerWithDisk();
            await ChangeInRequestBatchAsync(manager, RequestOne, true, first, "changed a");
            await ChangeInRequestBatchAsync(manager, RequestOne, true, second, "changed b");

            Assert.That(await manager.GetChangedFilesAsync(CancellationToken.None), Is.EquivalentTo(new[] { "a.cs", "b.cs" }));
        }

        [Test]
        public async Task KeepLastRequestOnly_TwoFilesInOneBatch_BothStay()
        {
            string first = UseSolutionOnDisk("a.cs", "original a");
            string second = UseSolutionOnDisk("b.cs", "original b");
            var manager = CreateManagerWithDisk();

            await ChangeFilesInRequestBatchAsync(manager, RequestOne, true,
                (first, "changed a", SnapshotChangeStatus.BeforeModify),
                (second, "changed b", SnapshotChangeStatus.BeforeModify));

            Assert.That(await manager.GetChangedFilesAsync(CancellationToken.None), Is.EquivalentTo(new[] { "a.cs", "b.cs" }));
        }

        [Test]
        public async Task KeepLastRequestOnly_ManifestNotSaved_KeepsTheEarlierChangesRollbackable()
        {
            string first = UseSolutionOnDisk("a.cs", "original a");
            string second = UseSolutionOnDisk("b.cs", "original b");
            var manager = CreateManagerWithDisk();
            await ChangeInRequestBatchAsync(manager, RequestOne, true, first, "changed a");

            string blocker = _testPaths.ManifestPath + ".tmp";
            Directory.CreateDirectory(blocker);
            Assert.That(async () => await ChangeInRequestBatchAsync(manager, RequestTwo, true, second, "changed b"),
                Throws.InstanceOf<UnauthorizedAccessException>());
            Directory.Delete(blocker);

            Assert.That(await manager.GetChangedFilesAsync(CancellationToken.None), Is.EquivalentTo(new[] { "a.cs", "b.cs" }),
                "the new edit stays in the list together with the changes of the earlier request");

            await manager.RollbackAllAsync(CancellationToken.None);

            Assert.That(File.ReadAllText(first), Is.EqualTo("original a"));
            Assert.That(File.ReadAllText(second), Is.EqualTo("original b"));
        }

        [Test]
        public async Task KeepLastRequestOnly_OldCopyCannotBeDeleted_ListStaysCorrect_AndNoErrorEscapes()
        {
            string first = UseSolutionOnDisk("a.cs", "original a");
            string second = UseSolutionOnDisk("b.cs", "original b");
            var manager = CreateManagerWithDisk();
            await ChangeInRequestBatchAsync(manager, RequestOne, true, first, "changed a");
            string oldCopy = BackupsOnDisk().Single();

            using (new FileStream(oldCopy, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                await ChangeInRequestBatchAsync(manager, RequestTwo, true, second, "changed b");
            }

            Assert.That(await manager.GetChangedFilesAsync(CancellationToken.None), Is.EqualTo(new[] { "b.cs" }));
        }

        [Test]
        public async Task KeepLastRequestOnly_NewManager_SameRequestIdAddsToTheRecord_OtherRequestIdAccepts()
        {
            string file = UseSolutionOnDisk("a.cs", "original");
            var manager = CreateManagerWithDisk();
            await ChangeInRequestBatchAsync(manager, RequestOne, true, file, "first change");

            var restarted = CreateManagerWithDisk();
            await restarted.LoadSnapshotAsync(CancellationToken.None);
            await ChangeInRequestBatchAsync(restarted, RequestOne, true, file, "second change");

            Assert.That(await restarted.GetChangedFilesAsync(CancellationToken.None), Is.EqualTo(new[] { "a.cs" }));
            Assert.That(BackupsOnDisk(), Has.Length.EqualTo(1));
            Assert.That(File.ReadAllText(BackupsOnDisk()[0]), Is.EqualTo("original"),
                "a batch of the same request adds to the record it left before the restart");

            var again = CreateManagerWithDisk();
            await again.LoadSnapshotAsync(CancellationToken.None);
            await ChangeInRequestBatchAsync(again, RequestTwo, true, file, "third change");

            Assert.That(await again.GetChangedFilesAsync(CancellationToken.None), Is.EqualTo(new[] { "a.cs" }));

            await again.RollbackAllAsync(CancellationToken.None);

            Assert.That(File.ReadAllText(file), Is.EqualTo("second change"),
                "a batch of another request accepts the earlier change; its copy becomes the rollback point");
        }

        [Test]
        public async Task KeepLastRequestOnly_SolutionSwitchedAfterARequestWithoutChanges_KeepsTheChangesOfBothSolutions()
        {
            string first = UseSolutionOnDisk("a.cs", "original a");
            string firstRoot = Path.Combine(_snapshotRoot, "solution");
            var manager = CreateManagerWithDisk();
            await ChangeInRequestBatchAsync(manager, RequestOne, true, first, "changed a");

            string otherRoot = Path.Combine(_snapshotRoot, "other-solution");
            Directory.CreateDirectory(otherRoot);
            string otherSnapshot = Path.Combine(_snapshotRoot, "other-hash");
            var otherPaths = new SnapshotPaths(
                otherSnapshot,
                Path.Combine(otherSnapshot, "files"),
                Path.Combine(otherSnapshot, "tmp"),
                Path.Combine(otherSnapshot, "manifest.json"));

            _pathsFactoryMock
                .Setup(f => f.Create(It.IsAny<WorkspaceInfo>()))
                .Returns<WorkspaceInfo>(w => w.RootDirectory == otherRoot ? otherPaths : _testPaths);

            _workspace.Set(WorkspaceInfo.Solution(otherRoot, Path.Combine(otherRoot, "Other.sln")));
            await manager.LoadSnapshotAsync(CancellationToken.None);
            await manager.BeginBatchAsync(RequestTwo, true, CancellationToken.None);
            await manager.EndBatchAsync(CancellationToken.None);

            _workspace.Set(WorkspaceInfo.Solution(firstRoot, Path.Combine(firstRoot, "Test.sln")));
            await manager.LoadSnapshotAsync(CancellationToken.None);

            Assert.That(await manager.GetChangedFilesAsync(CancellationToken.None), Is.EqualTo(new[] { "a.cs" }),
                "the request of the other solution changed nothing there, so the changes of this solution stay");
        }

        [Test]
        public async Task BatchWithoutRequestId_KeepsTheChangesOfEarlierRequests()
        {
            string first = UseSolutionOnDisk("a.cs", "original a");
            string second = UseSolutionOnDisk("b.cs", "original b");
            var manager = CreateManagerWithDisk();
            await ChangeInRequestBatchAsync(manager, RequestOne, true, first, "changed a");

            await manager.BeginBatchAsync(CancellationToken.None);
            await manager.SnapshotFileAsync(second, SnapshotChangeStatus.BeforeModify, CancellationToken.None);
            File.WriteAllText(second, "changed outside a request");
            await manager.EndBatchAsync(CancellationToken.None);

            Assert.That(await manager.GetChangedFilesAsync(CancellationToken.None), Is.EquivalentTo(new[] { "a.cs", "b.cs" }));
        }

        [Test]
        public async Task KeepLastRequestOnly_ManifestOfAnEarlierVersion_IsRead_AndItsChangesAreAcceptedOnTheFirstEdit()
        {
            string file = UseSolutionOnDisk("a.cs", "original");
            var manager = CreateManagerWithDisk();

            string backupId = Guid.NewGuid().ToString("N");
            string manifestJson = "{\"solutionRoot\":\"C:\\\\Solution\",\"createdAt\":\"2024-01-01T00:00:00Z\",\"files\":[" +
                "{\"relativePath\":\"a.cs\",\"backupId\":\"" + backupId + "\",\"existedAtSnapshot\":true,\"fileSize\":8,\"lastWriteTimeUtc\":\"2024-01-01T00:00:00Z\"}]}";
            Directory.CreateDirectory(_testPaths.FilesDirectory);
            File.WriteAllText(_testPaths.ManifestPath, manifestJson);
            File.WriteAllText(_testPaths.FilesDirectory + Path.DirectorySeparatorChar + backupId + ".bak", "original");

            await manager.LoadSnapshotAsync(CancellationToken.None);
            Assert.That(await manager.GetChangedFilesAsync(CancellationToken.None), Is.EqualTo(new[] { "a.cs" }));

            File.WriteAllText(file, "changed before the upgrade");
            await ChangeInRequestBatchAsync(manager, RequestOne, true, file, "changed again");

            Assert.That(await manager.GetChangedFilesAsync(CancellationToken.None), Is.EqualTo(new[] { "a.cs" }));
            Assert.That(BackupsOnDisk(), Has.Length.EqualTo(1));

            await manager.RollbackAllAsync(CancellationToken.None);

            Assert.That(File.ReadAllText(file), Is.EqualTo("changed before the upgrade"),
                "the change of the old manifest was accepted; the copy of the new request is the rollback point");
        }

        [Test]
        public async Task RollbackRequest_RestoresModifiedCreatedAndDeletedFiles_AndEmptiesTheList()
        {
            string modified = UseSolutionOnDisk("a.cs", "original a");
            string created = UseSolutionOnDisk("new.cs", "temp");
            File.Delete(created);
            string deleted = UseSolutionOnDisk("gone.cs", "to be deleted");
            var manager = CreateManagerWithDisk();

            await ChangeFilesInRequestBatchAsync(manager, RequestOne, false,
                (modified, "changed a", SnapshotChangeStatus.BeforeModify),
                (created, "created content", SnapshotChangeStatus.BeforeCreate),
                (deleted, null, SnapshotChangeStatus.BeforeDelete));

            Assert.That(await manager.GetChangedFilesAsync(CancellationToken.None), Is.EquivalentTo(new[] { "a.cs", "new.cs", "gone.cs" }));

            await manager.RollbackRequestAsync(RequestOne, CancellationToken.None);

            Assert.That(File.ReadAllText(modified), Is.EqualTo("original a"));
            Assert.That(File.Exists(created), Is.False);
            Assert.That(File.ReadAllText(deleted), Is.EqualTo("to be deleted"));
            Assert.That(await manager.GetChangedFilesAsync(CancellationToken.None), Is.Empty);
        }

        [Test]
        public async Task RollbackRequest_FileChangedByBothRequests_GoesBackToTheStateBeforeTheReplacedOne_AndDiscardAllRestoresTheStart()
        {
            string file = UseSolutionOnDisk("a.cs", "original");
            var manager = CreateManagerWithDisk();
            await ChangeInRequestBatchAsync(manager, RequestOne, false, file, "first change");
            await ChangeInRequestBatchAsync(manager, RequestTwo, false, file, "second change");

            await manager.RollbackRequestAsync(RequestTwo, CancellationToken.None);

            Assert.That(File.ReadAllText(file), Is.EqualTo("first change"));
            Assert.That(await manager.GetChangedFilesAsync(CancellationToken.None), Is.EqualTo(new[] { "a.cs" }),
                "the change of the earlier request is still a pending change");

            await manager.RollbackAllAsync(CancellationToken.None);

            Assert.That(File.ReadAllText(file), Is.EqualTo("original"));
            Assert.That(await manager.GetChangedFilesAsync(CancellationToken.None), Is.Empty);
        }

        [Test]
        public async Task RollbackRequest_FileChangedOnlyByTheEarlierRequest_IsNotTouched()
        {
            string first = UseSolutionOnDisk("a.cs", "original a");
            string second = UseSolutionOnDisk("b.cs", "original b");
            var manager = CreateManagerWithDisk();
            await ChangeInRequestBatchAsync(manager, RequestOne, false, first, "changed a");
            await ChangeInRequestBatchAsync(manager, RequestTwo, false, second, "changed b");

            await manager.RollbackRequestAsync(RequestTwo, CancellationToken.None);

            Assert.That(File.ReadAllText(first), Is.EqualTo("changed a"));
            Assert.That(File.ReadAllText(second), Is.EqualTo("original b"));
            Assert.That(await manager.GetChangedFilesAsync(CancellationToken.None), Is.EqualTo(new[] { "a.cs" }));
        }

        [Test]
        public async Task RollbackRequest_AnswerWithoutChanges_TouchesNothing()
        {
            string file = UseSolutionOnDisk("a.cs", "original");
            var manager = CreateManagerWithDisk();
            await ChangeInRequestBatchAsync(manager, RequestOne, false, file, "first change");

            await manager.BeginBatchAsync(RequestTwo, false, CancellationToken.None);
            await manager.EndBatchAsync(CancellationToken.None);
            await manager.RollbackRequestAsync(RequestTwo, CancellationToken.None);

            Assert.That(File.ReadAllText(file), Is.EqualTo("first change"));
            Assert.That(await manager.GetChangedFilesAsync(CancellationToken.None), Is.EqualTo(new[] { "a.cs" }));
        }

        [Test]
        public async Task RollbackRequest_AcceptedFile_IsNotTouched()
        {
            string file = UseSolutionOnDisk("a.cs", "original");
            var manager = CreateManagerWithDisk();
            await ChangeInRequestBatchAsync(manager, RequestOne, false, file, "first change");
            await manager.CommitAllAsync(CancellationToken.None);

            await manager.RollbackRequestAsync(RequestOne, CancellationToken.None);

            Assert.That(File.ReadAllText(file), Is.EqualTo("first change"), "an accepted change cannot be rolled back");
            Assert.That(await manager.GetChangedFilesAsync(CancellationToken.None), Is.Empty);
        }

        [Test]
        public async Task RollbackRequest_OneFileCannotBeRestored_RestoresTheRest_KeepsItInTheList_AndReportsTheError()
        {
            string first = UseSolutionOnDisk("a.cs", "original a");
            string second = UseSolutionOnDisk("b.cs", "original b");
            var manager = CreateManagerWithDisk();
            await ChangeFilesInRequestBatchAsync(manager, RequestOne, false,
                (first, "changed a", SnapshotChangeStatus.BeforeModify),
                (second, "changed b", SnapshotChangeStatus.BeforeModify));

            using (new FileStream(second, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                Assert.That(async () => await manager.RollbackRequestAsync(RequestOne, CancellationToken.None),
                    Throws.InstanceOf<AggregateException>());
            }

            Assert.That(File.ReadAllText(first), Is.EqualTo("original a"), "the other file is restored");
            Assert.That(await manager.GetChangedFilesAsync(CancellationToken.None), Is.EqualTo(new[] { "b.cs" }),
                "the file that could not be restored stays in the list");
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase("unknown-request")]
        public async Task RollbackRequest_WithoutAKnownRequest_TouchesNothing(string requestId)
        {
            string file = UseSolutionOnDisk("a.cs", "original");
            var manager = CreateManagerWithDisk();
            await ChangeInRequestBatchAsync(manager, RequestOne, false, file, "first change");

            await manager.RollbackRequestAsync(requestId, CancellationToken.None);

            Assert.That(File.ReadAllText(file), Is.EqualTo("first change"));
            Assert.That(await manager.GetChangedFilesAsync(CancellationToken.None), Is.EqualTo(new[] { "a.cs" }));
        }

        [Test]
        public async Task RollbackRequest_FilesOfAnEarlierRequestChangedInSeparateBatches_AllGoBack()
        {
            string first = UseSolutionOnDisk("a.cs", "original a");
            string second = UseSolutionOnDisk("b.cs", "original b");
            var manager = CreateManagerWithDisk();
            await ChangeInRequestBatchAsync(manager, RequestOne, false, first, "first change of a");
            await ChangeInRequestBatchAsync(manager, RequestOne, false, second, "first change of b");
            await ChangeInRequestBatchAsync(manager, RequestTwo, false, first, "second change of a");
            await ChangeInRequestBatchAsync(manager, RequestTwo, false, second, "second change of b");

            await manager.RollbackRequestAsync(RequestTwo, CancellationToken.None);

            Assert.That(File.ReadAllText(first), Is.EqualTo("first change of a"));
            Assert.That(File.ReadAllText(second), Is.EqualTo("first change of b"));
        }

        [Test]
        public async Task RollbackRequest_AfterABatchWithoutRequestId_StillGoesBack()
        {
            string first = UseSolutionOnDisk("a.cs", "original a");
            string second = UseSolutionOnDisk("b.cs", "original b");
            var manager = CreateManagerWithDisk();
            await ChangeInRequestBatchAsync(manager, RequestOne, false, first, "first change");
            await ChangeInRequestBatchAsync(manager, RequestTwo, false, first, "second change");
            await ChangeInOwnBatchAsync(manager, second, "changed outside a request");

            await manager.RollbackRequestAsync(RequestTwo, CancellationToken.None);

            Assert.That(File.ReadAllText(first), Is.EqualTo("first change"));
            Assert.That(File.ReadAllText(second), Is.EqualTo("changed outside a request"));
        }

        [Test]
        public async Task KeepLastRequestOnly_TurnedOnBetweenTheBatchesOfARequest_RollbackReturnsTheStateBeforeTheRequest()
        {
            string first = UseSolutionOnDisk("a.cs", "original a");
            string second = UseSolutionOnDisk("b.cs", "original b");
            var manager = CreateManagerWithDisk();
            await ChangeInRequestBatchAsync(manager, RequestOne, false, first, "first change");
            await ChangeInRequestBatchAsync(manager, RequestTwo, false, first, "second change");
            await ChangeInRequestBatchAsync(manager, RequestTwo, true, second, "changed b");

            await manager.RollbackAllAsync(CancellationToken.None);

            Assert.That(File.ReadAllText(first), Is.EqualTo("first change"));
            Assert.That(File.ReadAllText(second), Is.EqualTo("original b"));
        }

        [Test]
        public async Task FileReturnedToItsOriginalTextByANewRequest_LeavesTheList_AndRollbackRequestBringsTheChangeBack()
        {
            string file = UseSolutionOnDisk("a.cs", "original");
            var manager = CreateManagerWithDisk();
            await ChangeInRequestBatchAsync(manager, RequestOne, false, file, "first change");
            await ChangeInRequestBatchAsync(manager, RequestTwo, false, file, "original");

            Assert.That(await manager.GetChangedFilesAsync(CancellationToken.None), Is.Empty);
            Assert.That(await manager.GetChangedFilesWithStatusAsync(CancellationToken.None), Is.Empty);

            var restarted = CreateManagerWithDisk();
            await restarted.LoadSnapshotAsync(CancellationToken.None);
            Assert.That(await restarted.GetChangedFilesWithStatusAsync(CancellationToken.None), Is.Empty);

            await restarted.RollbackRequestAsync(RequestTwo, CancellationToken.None);

            Assert.That(File.ReadAllText(file), Is.EqualTo("first change"));
            Assert.That((await restarted.GetChangedFilesWithStatusAsync(CancellationToken.None)).Single().Status, Is.EqualTo("modified"));

            await restarted.RollbackAllAsync(CancellationToken.None);

            Assert.That(File.ReadAllText(file), Is.EqualTo("original"));
        }

        [Test]
        public async Task FileReturnedToItsOriginalText_ThenChangedAgain_ComesBackToTheList()
        {
            string file = UseSolutionOnDisk("a.cs", "original");
            var manager = CreateManagerWithDisk();
            await ChangeInRequestBatchAsync(manager, RequestOne, false, file, "first change");
            await ChangeInRequestBatchAsync(manager, RequestTwo, false, file, "original");
            await ChangeInRequestBatchAsync(manager, RequestTwo, false, file, "second change");

            Assert.That(await manager.GetChangedFilesAsync(CancellationToken.None), Is.EqualTo(new[] { "a.cs" }));

            await manager.RollbackAllAsync(CancellationToken.None);

            Assert.That(File.ReadAllText(file), Is.EqualTo("original"));
        }

        [Test]
        public async Task FileReturnedToItsOriginalText_IsForgottenWhenTheNextRequestChangesAnotherFile()
        {
            string first = UseSolutionOnDisk("a.cs", "original a");
            string second = UseSolutionOnDisk("b.cs", "original b");
            var manager = CreateManagerWithDisk();
            await ChangeInRequestBatchAsync(manager, RequestOne, false, first, "first change");
            await ChangeInRequestBatchAsync(manager, RequestTwo, false, first, "original a");
            await ChangeInRequestBatchAsync(manager, "request-3", false, second, "changed b");

            Assert.That(await manager.GetChangedFilesAsync(CancellationToken.None), Is.EqualTo(new[] { "b.cs" }));
            Assert.That(BackupsOnDisk(), Has.Length.EqualTo(1));
        }

        [Test]
        public async Task RollbackAll_FileThatLeftTheList_KeepsTheLaterEditsOfTheUser()
        {
            string first = UseSolutionOnDisk("a.cs", "original a");
            string second = UseSolutionOnDisk("b.cs", "original b");
            var manager = CreateManagerWithDisk();
            await ChangeInRequestBatchAsync(manager, RequestOne, false, first, "first change");
            await ChangeInRequestBatchAsync(manager, RequestTwo, false, first, "original a");
            await ChangeInRequestBatchAsync(manager, RequestTwo, false, second, "changed b");
            File.WriteAllText(first, "edited by the user");

            await manager.RollbackAllAsync(CancellationToken.None);

            Assert.That(File.ReadAllText(first), Is.EqualTo("edited by the user"));
            Assert.That(File.ReadAllText(second), Is.EqualTo("original b"));
            Assert.That(await manager.GetChangedFilesAsync(CancellationToken.None), Is.Empty);
        }

        [TestCase(RequestOne)]
        [TestCase(RequestTwo)]
        public async Task DeleteThatDidNotHappen_KeepsTheStatusModified(string requestOfTheDelete)
        {
            string file = UseSolutionOnDisk("a.cs", "original");
            var manager = CreateManagerWithDisk();
            await ChangeInRequestBatchAsync(manager, RequestOne, false, file, "first change");

            await manager.BeginBatchAsync(requestOfTheDelete, false, CancellationToken.None);
            await manager.SnapshotFileAsync(file, SnapshotChangeStatus.BeforeDelete, CancellationToken.None);
            await manager.EndBatchAsync(CancellationToken.None);

            Assert.That((await manager.GetChangedFilesWithStatusAsync(CancellationToken.None)).Single().Status, Is.EqualTo("modified"));
        }

        [Test]
        public async Task RollbackRequest_FileThatCouldNotBeRestored_GoesBackWhenRepeatedAfterARestart()
        {
            string first = UseSolutionOnDisk("a.cs", "original a");
            string second = UseSolutionOnDisk("b.cs", "original b");
            var manager = CreateManagerWithDisk();
            await ChangeFilesInRequestBatchAsync(manager, RequestOne, false,
                (first, "changed a", SnapshotChangeStatus.BeforeModify),
                (second, "changed b", SnapshotChangeStatus.BeforeModify));

            using (new FileStream(second, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                Assert.That(async () => await manager.RollbackRequestAsync(RequestOne, CancellationToken.None),
                    Throws.InstanceOf<AggregateException>());
            }

            var restarted = CreateManagerWithDisk();
            await restarted.LoadSnapshotAsync(CancellationToken.None);
            await restarted.RollbackRequestAsync(RequestOne, CancellationToken.None);

            Assert.That(File.ReadAllText(second), Is.EqualTo("original b"));
            Assert.That(await restarted.GetChangedFilesAsync(CancellationToken.None), Is.Empty);
        }

        [Test]
        public async Task KeepLastRequestOnly_FileCannotBeCompared_KeepsTheEarlierChanges()
        {
            string first = UseSolutionOnDisk("a.cs", "original a");
            string second = UseSolutionOnDisk("b.cs", "original b");
            var manager = CreateManagerWithDisk();
            await ChangeInRequestBatchAsync(manager, RequestOne, true, first, "changed a");

            await manager.BeginBatchAsync(RequestTwo, true, CancellationToken.None);
            await manager.SnapshotFileAsync(second, SnapshotChangeStatus.BeforeModify, CancellationToken.None);
            using (new FileStream(second, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                await manager.EndBatchAsync(CancellationToken.None);
            }

            Assert.That(await manager.GetChangedFilesAsync(CancellationToken.None), Is.EquivalentTo(new[] { "a.cs", "b.cs" }));

            await manager.RollbackAllAsync(CancellationToken.None);

            Assert.That(File.ReadAllText(first), Is.EqualTo("original a"));
        }

        [TestCase("second change")]
        [TestCase("original")]
        public async Task NewRequestCannotCopyTheFile_TheEarlierRequestCanStillBeRolledBack(string textOfTheSecondRequest)
        {
            string file = UseSolutionOnDisk("a.cs", "original");
            var manager = CreateManagerWithDisk();
            await ChangeInRequestBatchAsync(manager, RequestOne, false, file, "first change");
            await ChangeInRequestBatchAsync(manager, RequestTwo, false, file, textOfTheSecondRequest);

            await manager.BeginBatchAsync("request-3", false, CancellationToken.None);
            using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                Assert.That(async () => await manager.SnapshotFileAsync(file, SnapshotChangeStatus.BeforeModify, CancellationToken.None),
                    Throws.InstanceOf<IOException>());
            }
            await manager.EndBatchAsync(CancellationToken.None);

            await manager.RollbackRequestAsync(RequestTwo, CancellationToken.None);

            Assert.That(File.ReadAllText(file), Is.EqualTo("first change"));
        }

        [Test]
        public async Task RollbackRequest_ManifestNotSaved_CanBeRepeatedAfterARestart()
        {
            string file = UseSolutionOnDisk("a.cs", "original");
            var manager = CreateManagerWithDisk();
            await ChangeInRequestBatchAsync(manager, RequestOne, false, file, "first change");
            await ChangeInRequestBatchAsync(manager, RequestTwo, false, file, "second change");

            string blocker = _testPaths.ManifestPath + ".tmp";
            Directory.CreateDirectory(blocker);
            Assert.That(async () => await manager.RollbackRequestAsync(RequestTwo, CancellationToken.None),
                Throws.InstanceOf<UnauthorizedAccessException>());
            Directory.Delete(blocker);

            var restarted = CreateManagerWithDisk();
            await restarted.LoadSnapshotAsync(CancellationToken.None);
            await restarted.RollbackRequestAsync(RequestTwo, CancellationToken.None);

            Assert.That(File.ReadAllText(file), Is.EqualTo("first change"));

            await restarted.RollbackAllAsync(CancellationToken.None);

            Assert.That(File.ReadAllText(file), Is.EqualTo("original"));
        }

        [Test]
        public async Task RollbackFiles_ManifestNotSaved_CanBeRepeatedAfterARestart()
        {
            string first = UseSolutionOnDisk("a.cs", "original a");
            string second = UseSolutionOnDisk("b.cs", "original b");
            _pathResolverMock.Setup(r => r.TryResolveFilePath("a.cs", Path.GetDirectoryName(first), out first)).Returns(true);
            var manager = CreateManagerWithDisk();
            await ChangeInOwnBatchAsync(manager, first, "changed a");
            await ChangeInOwnBatchAsync(manager, second, "changed b");

            string blocker = _testPaths.ManifestPath + ".tmp";
            Directory.CreateDirectory(blocker);
            Assert.That(async () => await manager.RollbackFilesAsync(new[] { "a.cs" }, CancellationToken.None),
                Throws.InstanceOf<UnauthorizedAccessException>());
            Directory.Delete(blocker);

            var restarted = CreateManagerWithDisk();
            await restarted.LoadSnapshotAsync(CancellationToken.None);
            await restarted.RollbackAllAsync(CancellationToken.None);

            Assert.That(File.ReadAllText(first), Is.EqualTo("original a"));
            Assert.That(File.ReadAllText(second), Is.EqualTo("original b"));
        }

        [Test]
        public async Task RollbackRequest_DeletesTheCopiesItUsed()
        {
            string first = UseSolutionOnDisk("a.cs", "original a");
            string second = UseSolutionOnDisk("b.cs", "original b");
            var manager = CreateManagerWithDisk();
            await ChangeInRequestBatchAsync(manager, RequestOne, false, first, "first change");
            await ChangeInRequestBatchAsync(manager, RequestTwo, false, first, "second change");
            await ChangeInRequestBatchAsync(manager, RequestTwo, false, second, "changed b");

            await manager.RollbackRequestAsync(RequestTwo, CancellationToken.None);

            Assert.That(BackupsOnDisk(), Has.Length.EqualTo(1), "only the copy of the change that stays is left");
        }

        /// <summary>One tool round of one request that changes one existing file.</summary>
        private static Task ChangeInRequestBatchAsync(SnapshotManager manager, string requestId, bool keepLastRequestOnly, string file, string content)
        {
            return ChangeFilesInRequestBatchAsync(manager, requestId, keepLastRequestOnly, (file, content, SnapshotChangeStatus.BeforeModify));
        }

        /// <summary>One tool round of one request that writes or deletes every file of the list; a null content deletes the file.</summary>
        private static async Task ChangeFilesInRequestBatchAsync(SnapshotManager manager, string requestId, bool keepLastRequestOnly, params (string file, string content, SnapshotChangeStatus status)[] changes)
        {
            await manager.BeginBatchAsync(requestId, keepLastRequestOnly, CancellationToken.None);
            foreach (var (file, content, status) in changes)
            {
                await manager.SnapshotFileAsync(file, status, CancellationToken.None);
                if (content == null)
                    File.Delete(file);
                else
                    File.WriteAllText(file, content);
            }
            await manager.EndBatchAsync(CancellationToken.None);
        }

        #endregion

        #region Helpers

        private SnapshotManager CreateManager()
        {
            return new SnapshotManager(
                _workspace,
                _pathResolverMock.Object,
                _fileSystemMock.Object,
                _pathsFactoryMock.Object,
                _lockManagerMock.Object, _searchCacheMock.Object);
        }

        private async Task<SnapshotManager> SetupManagerWithManifestLoaded()
        {
            _fileSystemMock.Setup(fs => fs.FileExists(_testPaths.ManifestPath)).Returns(false);

            var manager = CreateManager();
            await manager.LoadSnapshotAsync(CancellationToken.None);
            await manager.BeginBatchAsync(CancellationToken.None);

            return manager;
        }

        private void SetupValidRelativePath(string relativePath)
        {
            var resolved = Path.Combine(SolutionDir, relativePath);
            _pathResolverMock.Setup(r => r.TryResolveFilePath(relativePath, SolutionDir, out resolved))
                .Returns(true);
            _pathResolverMock.Setup(r => r.IsPathInsideDirectory(resolved, SolutionDir))
                .Returns(true);
        }

        private static string CreateManifestJsonWithFile(Guid backupId, string relativePath, bool existedAtSnapshot)
        {
            return $@"{{
                ""solutionRoot"":""C:\\Solution"",
                ""createdAt"":""2024-01-01T00:00:00Z"",
                ""files"":[
                    {{""relativePath"":""{relativePath}"",""backupId"":""{backupId:N}"",""existedAtSnapshot"":{existedAtSnapshot.ToString().ToLower()},""fileSize"":100,""lastWriteTimeUtc"":""2024-01-01T00:00:00Z""}}
                ]
            }}";
        }

        #endregion
    }
}
