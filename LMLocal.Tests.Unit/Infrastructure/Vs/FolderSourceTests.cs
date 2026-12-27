using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.Persistence;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.FileListing;
using LMLocal.Infrastructure.VisualStudio;
using LMLocal.Tests.Unit.Internal.TestHelpers;
using Moq;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Vs
{
    /// <summary>Folder workspace source on real temporary folders.</summary>
    [TestFixture]
    public class FolderSourceTests
    {
        private string _root;
        private FolderSource _source;

        [SetUp]
        public void SetUp()
        {
            _root = Path.Combine(Path.GetTempPath(), "lmlocal-folder-source-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_root);
            _source = new FolderSource(new DefaultFileSystem(), new PathResolver());
        }

        [TearDown]
        public void TearDown()
        {
            try { Directory.Delete(_root, recursive: true); } catch { }
        }

        private void Create(string relativePath)
        {
            string full = Path.Combine(_root, relativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(full));
            File.WriteAllText(full, "x");
        }

        [Test]
        public async Task GetFilesAsync_KeepsPackagesWithSource_AndSkipsNuGetCache()
        {
            Create(@"App\Program.cs");
            Create(@"packages\lib\index.js");

            WorkspaceFileListing listing = await _source.GetFilesAsync(WorkspaceInfo.Folder(_root), false, CancellationToken.None);
            var paths = listing.Files.Select(f => f.Substring(_root.Length + 1)).ToList();

            Assert.That(listing.IsTruncated, Is.False);
            Assert.That(paths, Is.EquivalentTo(new[] { @"App\Program.cs", @"packages\lib\index.js" }));

            string cacheRoot = Path.Combine(Path.GetTempPath(), "lmlocal-folder-source-cache-" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(Path.Combine(cacheRoot, "packages", "newtonsoft", "lib"));
                File.WriteAllText(Path.Combine(cacheRoot, "packages", "newtonsoft", "lib", "Newtonsoft.nupkg"), "x");

                WorkspaceFileListing cacheListing = await _source.GetFilesAsync(WorkspaceInfo.Folder(cacheRoot), false, CancellationToken.None);

                Assert.That(cacheListing.Files, Is.Empty);
            }
            finally
            {
                try { Directory.Delete(cacheRoot, recursive: true); } catch { }
            }
        }

        [Test]
        public async Task GetOverviewAsync_FindsProjectsOfEveryLanguage_AndNestedProjectIsNotCountedTwice()
        {
            Create(@"App\App.csproj");
            Create(@"App\Program.cs");
            Create(@"App\Tests\Tests.csproj");
            Create(@"App\Tests\Tests.cs");
            Create(@"web\package.json");
            Create(@"web\index.js");
            Create(@"py\pyproject.toml");
            Create(@"py\main.py");
            Create(@"README.md");

            WorkspaceOverview overview = await _source.GetOverviewAsync(WorkspaceInfo.Folder(_root), 200, CancellationToken.None);

            Assert.That(overview.Kind, Is.EqualTo("folder"));
            Assert.That(overview.Folders, Is.EquivalentTo(new[] { "App", "web", "py" }));
            Assert.That(overview.TotalFiles, Is.EqualTo(9));

            var byName = overview.Projects.ToDictionary(p => p.Name, StringComparer.OrdinalIgnoreCase);
            Assert.That(byName.Keys, Is.EquivalentTo(new[] { "App", "Tests", "web", "py" }));
            Assert.That(byName["App"].FileCount, Is.EqualTo(1));
            Assert.That(byName["Tests"].FileCount, Is.EqualTo(1));
            Assert.That(byName["web"].Language, Is.EqualTo("JavaScript"));
            Assert.That(byName["web"].FileCount, Is.EqualTo(1));
            Assert.That(byName["py"].Language, Is.EqualTo("Python"));
            Assert.That(byName["py"].FileCount, Is.EqualTo(1));
        }

        [Test]
        public async Task GetOverviewAsync_FolderWithoutProjects_HasFilesAndFolders()
        {
            Create(@"docs\readme.md");

            WorkspaceOverview overview = await _source.GetOverviewAsync(WorkspaceInfo.Folder(_root), 200, CancellationToken.None);

            Assert.That(overview.Projects, Is.Empty);
            Assert.That(overview.Folders, Is.EquivalentTo(new[] { "docs" }));
            Assert.That(overview.TotalFiles, Is.EqualTo(1));
        }

        [Test]
        public async Task FindProjectDirectoriesAsync_MatchesProjectName_AndProjectFileName()
        {
            Create(@"App\App.csproj");

            var byName = await _source.FindProjectDirectoriesAsync(WorkspaceInfo.Folder(_root), "App", CancellationToken.None);
            var byFile = await _source.FindProjectDirectoriesAsync(WorkspaceInfo.Folder(_root), "App.csproj", CancellationToken.None);
            var missing = await _source.FindProjectDirectoriesAsync(WorkspaceInfo.Folder(_root), "Other", CancellationToken.None);

            Assert.That(byName, Is.EquivalentTo(new[] { Path.Combine(_root, "App") }));
            Assert.That(byFile, Is.EquivalentTo(new[] { Path.Combine(_root, "App") }));
            Assert.That(missing, Is.Empty);
        }

        [Test]
        public async Task GetOverviewAsync_MaxProjects_LimitsProjectsAndSetsHasMoreResults()
        {
            Create(@"A\A.csproj");
            Create(@"B\B.csproj");

            WorkspaceOverview overview = await _source.GetOverviewAsync(WorkspaceInfo.Folder(_root), 1, CancellationToken.None);

            Assert.That(overview.Projects, Has.Count.EqualTo(1));
            Assert.That(overview.HasMoreResults, Is.True);
        }

        [Test]
        public async Task GetFilesAsync_JunctionToTheRoot_IsNotFollowed()
        {
            Create(@"src\a.cs");
            string link = Path.Combine(_root, "src", "loop");
            CreateJunction(link, _root);
            try
            {
                WorkspaceFileListing listing = await _source.GetFilesAsync(WorkspaceInfo.Folder(_root), false, CancellationToken.None);

                Assert.That(Relative(listing), Is.EqualTo(new[] { @"src\a.cs" }));
                Assert.That(listing.IsTruncated, Is.False);
            }
            finally
            {
                Directory.Delete(link);
            }
        }

        [Test]
        public async Task GetFilesAsync_ClosedSubfolder_IsSkippedAndTheWalkGoesOn()
        {
            Create(@"closed\hidden.cs");
            Create(@"open\seen.cs");
            string closed = Path.Combine(_root, "closed");
            var real = new DefaultFileSystem();
            var fileSystem = new Mock<IFileSystem>();
            fileSystem
                .Setup(f => f.EnumerateDirectoryAsync(It.IsAny<string>(), It.IsAny<HashSet<string>>(), It.IsAny<CancellationToken>()))
                .Returns((string path, HashSet<string> excluded, CancellationToken token) =>
                    string.Equals(path, closed, StringComparison.OrdinalIgnoreCase)
                        ? Task.FromException<List<FileSystemEntry>>(new UnauthorizedAccessException("closed"))
                        : real.EnumerateDirectoryAsync(path, excluded, token));

            WorkspaceFileListing listing = await new FolderSource(fileSystem.Object, new PathResolver())
                .GetFilesAsync(WorkspaceInfo.Folder(_root), false, CancellationToken.None);

            Assert.That(Relative(listing), Is.EqualTo(new[] { @"open\seen.cs" }));
        }

        [TestCase(FolderSource.MaxWalkedFiles, false)]
        [TestCase(FolderSource.MaxWalkedFiles + 1, true)]
        public async Task GetFilesAsync_StopsAtTheFileLimitAndSaysSo(int fileCount, bool expectedTruncated)
        {
            var entries = Enumerable.Range(0, fileCount)
                .Select(i => new FileSystemEntry { Name = i + ".cs", FullPath = Path.Combine(_root, i + ".cs") })
                .ToList();
            var fileSystem = new Mock<IFileSystem>();
            fileSystem
                .Setup(f => f.EnumerateDirectoryAsync(It.IsAny<string>(), It.IsAny<HashSet<string>>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(entries);

            WorkspaceFileListing listing = await new FolderSource(fileSystem.Object, new PathResolver())
                .GetFilesAsync(WorkspaceInfo.Folder(_root), false, CancellationToken.None);

            Assert.That(listing.IsTruncated, Is.EqualTo(expectedTruncated));
            Assert.That(listing.Files, Has.Count.EqualTo(FolderSource.MaxWalkedFiles));
        }

        [Test]
        public void GetFilesAsync_Cancelled_Throws()
        {
            Create(@"src\a.cs");
            using (var cts = new CancellationTokenSource())
            {
                cts.Cancel();

                Assert.CatchAsync<OperationCanceledException>(() => _source.GetFilesAsync(WorkspaceInfo.Folder(_root), false, cts.Token));
            }
        }

        [Test]
        public void Factory_PicksTheSourceOfTheWorkspaceAtEveryRequest()
        {
            var solutionSource = new SolutionSource(Mock.Of<IVsDependencies>(), TestWorkspaceContext.ForSolution(_root), Mock.Of<IUiThreadGuard>(), Mock.Of<ISolutionFileProvider>());
            var factory = new WorkspaceSourceFactory(solutionSource, _source);

            Assert.That(factory.Get(WorkspaceInfo.Folder(_root)), Is.SameAs(_source));
            Assert.That(factory.Get(WorkspaceInfo.Solution(_root, Path.Combine(_root, "App.sln"))), Is.SameAs(solutionSource));
            Assert.That(factory.Get(WorkspaceInfo.Folder(_root)), Is.SameAs(_source));
        }

        [Test]
        public async Task GetOverviewAsync_DriveRoot_NamesTheDrive_AndCountsProjectInTheRoot()
        {
            var entries = new Dictionary<string, List<FileSystemEntry>>(StringComparer.OrdinalIgnoreCase)
            {
                [@"D:\"] = new List<FileSystemEntry>
                {
                    new FileSystemEntry { Name = "App", FullPath = @"D:\App", IsDirectory = true },
                    new FileSystemEntry { Name = "Root.csproj", FullPath = @"D:\Root.csproj" },
                    new FileSystemEntry { Name = "Program.cs", FullPath = @"D:\Program.cs" },
                },
                [@"D:\App"] = new List<FileSystemEntry>
                {
                    new FileSystemEntry { Name = "App.csproj", FullPath = @"D:\App\App.csproj" },
                    new FileSystemEntry { Name = "A.cs", FullPath = @"D:\App\A.cs" },
                }
            };
            var fileSystem = new Mock<IFileSystem>();
            fileSystem
                .Setup(f => f.EnumerateDirectoryAsync(It.IsAny<string>(), It.IsAny<HashSet<string>>(), It.IsAny<CancellationToken>()))
                .Returns((string path, HashSet<string> excluded, CancellationToken token) =>
                    Task.FromResult(entries.TryGetValue(path, out List<FileSystemEntry> found) ? found : new List<FileSystemEntry>()));

            WorkspaceOverview overview = await new FolderSource(fileSystem.Object, new PathResolver())
                .GetOverviewAsync(WorkspaceInfo.Folder(@"D:\"), 200, CancellationToken.None);

            Assert.That(overview.Name, Is.EqualTo(@"D:\"));
            Assert.That(overview.Folders, Is.EquivalentTo(new[] { "App" }));
            Assert.That(overview.TotalFiles, Is.EqualTo(4));
            var roots = overview.Projects.Where(p => string.Equals(p.Name, "Root", StringComparison.OrdinalIgnoreCase)).ToList();
            Assert.That(roots, Has.Count.EqualTo(1));
            Assert.That(roots[0].FileCount, Is.EqualTo(1), "the project file and the source file beside it belong to the project in the drive root");
        }

        private List<string> Relative(WorkspaceFileListing listing)
        {
            return listing.Files.Select(f => f.Substring(_root.Length + 1)).ToList();
        }

        /// <summary>A junction needs no administrator rights, unlike a symbolic link.</summary>
        private static void CreateJunction(string link, string target)
        {
            var start = new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"") { CreateNoWindow = true, UseShellExecute = false };
            using (Process process = Process.Start(start))
            {
                process.WaitForExit();
                Assert.That(process.ExitCode, Is.Zero, "the junction was not created");
            }
        }
    }
}
