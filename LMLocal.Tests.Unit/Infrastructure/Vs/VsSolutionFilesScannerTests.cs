using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using EnvDTE80;

using LMLocal.Infrastructure.Tooling.BuiltInVs.Common;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.FileListing;
using LMLocal.Infrastructure.Persistence;
using Moq;
using NUnit.Framework;
using static LMLocal.Infrastructure.Tooling.BuiltInVs.Common.FileListing.VsSolutionFilesScanner;

namespace LMLocal.Tests.Unit.Infrastructure.Vs
{
    [TestFixture]
    public class VsSolutionFilesScannerTests
    {
        private string _root;

        [SetUp]
        public void SetUp()
        {
            _root = Path.Combine(Path.GetTempPath(), "VsSolutionFilesScannerTests", Guid.NewGuid().ToString());
            Directory.CreateDirectory(_root);
        }

        [TearDown]
        public void TearDown()
        {
            try { if (Directory.Exists(_root)) Directory.Delete(_root, true); } catch { }
        }

        [Test]
        public async Task EnumerateSolutionFiles_WithProjectFilter_ReturnsOnlyFilesFromMatchingProject()
        {
            // Arrange
            var fileA = Path.Combine(_root, "ProjectA", "a.cs");
            var fileB = Path.Combine(_root, "ProjectA", "b.txt");
            var fileC = Path.Combine(_root, "ProjectB", "sub", "c.cs");
            var fileD = Path.Combine(_root, "OtherProject", "d.cs");
            Directory.CreateDirectory(Path.GetDirectoryName(fileA));
            Directory.CreateDirectory(Path.GetDirectoryName(fileB));
            Directory.CreateDirectory(Path.GetDirectoryName(fileC));
            Directory.CreateDirectory(Path.GetDirectoryName(fileD));
            File.WriteAllText(fileA, "a");
            File.WriteAllText(fileB, "b");
            File.WriteAllText(fileC, "c");
            File.WriteAllText(fileD, "d");

            var scanner = CreateScanner();

            // Act - Filter by ProjectB (case-insensitive substring match)
            var filter = new EnumerateSolutionFilesFilter
            {
                ExtensionFilter = ".cs",
                ProjectFilter = "ProjectB",
            };
            var results = (await scanner.EnumerateSolutionFilesAsync(filter)).ToList();

            // Assert
            Assert.That(results.Count, Is.EqualTo(1));
            Assert.That(results[0], Does.EndWith(Path.Combine("ProjectB", "sub", "c.cs")));
        }

        [Test]
        public async Task EnumerateSolutionFiles_WithProjectFilter_CaseInsensitive()
        {
            // Arrange
            var fileA = Path.Combine(_root, "ProjectA", "a.cs");
            var fileB = Path.Combine(_root, "MyProject", "b.cs");
            Directory.CreateDirectory(Path.GetDirectoryName(fileA));
            Directory.CreateDirectory(Path.GetDirectoryName(fileB));
            File.WriteAllText(fileA, "a");
            File.WriteAllText(fileB, "b");

            var scanner = CreateScanner();

            // Act - Use lowercase filter for "MyProject"
            var filter = new EnumerateSolutionFilesFilter
            {
                ExtensionFilter = ".cs",
                ProjectFilter = "myproject",
            };
            var results = (await scanner.EnumerateSolutionFilesAsync(filter)).ToList();

            // Assert
            Assert.That(results.Count, Is.EqualTo(1));
            Assert.That(results[0], Does.Contain("MyProject"));
        }

        [Test]
        public async Task EnumerateSolutionFilesAsync_ExtensionFilter_ReturnsOnlyCsFiles()
        {
            // Arrange
            var fileA = Path.Combine(_root, "Folder1", "a.cs");
            var fileB = Path.Combine(_root, "Folder1", "b.txt");
            var fileC = Path.Combine(_root, "Folder2", "c.cs");
            var fileD = Path.Combine(_root, "Folder3", "d.cs");
            Directory.CreateDirectory(Path.GetDirectoryName(fileA));
            Directory.CreateDirectory(Path.GetDirectoryName(fileB));
            Directory.CreateDirectory(Path.GetDirectoryName(fileC));
            Directory.CreateDirectory(Path.GetDirectoryName(fileD));
            File.WriteAllText(fileA, "a");
            File.WriteAllText(fileB, "b");
            File.WriteAllText(fileC, "c");
            File.WriteAllText(fileD, "d");

            var scanner = CreateScanner();

            // Act
            var filter = new EnumerateSolutionFilesFilter
            {
                ExtensionFilter = ".cs",
            };
            var results = (await scanner.EnumerateSolutionFilesAsync(filter)).ToList();

            // Assert
            Assert.That(results.Count, Is.EqualTo(3));
            Assert.That(results.All(r => r.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)));
        }

        [Test]
        public async Task EnumerateSolutionFilesAsync_LimitRespected()
        {
            // Arrange
            for (int i = 1; i <= 5; i++)
            {
                var f = Path.Combine(_root, $"P", $"file{i}.cs");
                Directory.CreateDirectory(Path.GetDirectoryName(f));
                File.WriteAllText(f, "x");
            }

            var scanner = CreateScanner();

            // Act
            var filter = new EnumerateSolutionFilesFilter
            {
                ExtensionFilter = ".cs",
                Limit = 3
            };
            var results = (await scanner.EnumerateSolutionFilesAsync(filter)).ToList();

            // Assert
            Assert.That(results.Count, Is.EqualTo(3));
        }

        [TestCase(@"LMLocal\Application\Chat")]
        [TestCase("LMLocal/Application/Chat")]
        [TestCase(@"LMLocal\\Application\\Chat")]
        [TestCase(@"\LMLocal\Application\Chat\")]
        [TestCase(@"application\chat")]
        public async Task EnumerateSolutionFiles_WithPathProjectFilter_ReturnsOnlyFilesUnderThatFolder(string projectFilter)
        {
            // Arrange
            var inChat = Path.Combine(_root, "LMLocal", "Application", "Chat", "HistoryCompactor.cs");
            var inChatSub = Path.Combine(_root, "LMLocal", "Application", "Chat", "Sub", "Nested.cs");
            var inSession = Path.Combine(_root, "LMLocal", "Application", "ChatSession", "Orchestrator.cs");
            var otherChat = Path.Combine(_root, "Other", "Chat", "Other.cs");
            foreach (var f in new[] { inChat, inChatSub, inSession, otherChat })
            {
                Directory.CreateDirectory(Path.GetDirectoryName(f));
                File.WriteAllText(f, "x");
            }

            var scanner = CreateScanner();

            // Act
            var results = (await scanner.EnumerateSolutionFilesAsync(new EnumerateSolutionFilesFilter
            {
                ExtensionFilter = ".cs",
                ProjectFilter = projectFilter,
                ReturnRelative = true
            })).ToList();

            // Assert: path segments match whole folder names, so the sibling 'ChatSession' folder is excluded.
            Assert.That(results, Has.Count.EqualTo(2));
            Assert.That(results, Has.Some.EndWith(Path.Combine("Chat", "HistoryCompactor.cs")));
            Assert.That(results, Has.Some.EndWith(Path.Combine("Chat", "Sub", "Nested.cs")));
            Assert.That(results, Has.None.Contains("ChatSession"));
            Assert.That(results, Has.None.Contains("Other"));
        }

        [TestCase(@"LMLocal\")]
        [TestCase("LMLocal/")]
        public async Task EnumerateSolutionFiles_WithTrailingSeparatorFilter_MatchesOnlyThatFolder(string projectFilter)
        {
            var inLmLocal = Path.Combine(_root, "LMLocal", "Core", "A.cs");
            var inTests = Path.Combine(_root, "LMLocal.Tests.Unit", "B.cs");
            foreach (var f in new[] { inLmLocal, inTests })
            {
                Directory.CreateDirectory(Path.GetDirectoryName(f));
                File.WriteAllText(f, "x");
            }

            var results = (await CreateScanner().EnumerateSolutionFilesAsync(new EnumerateSolutionFilesFilter
            {
                ExtensionFilter = ".cs",
                ProjectFilter = projectFilter
            })).ToList();

            Assert.That(results, Has.Count.EqualTo(1));
            Assert.That(results[0], Does.EndWith(Path.Combine("LMLocal", "Core", "A.cs")));
        }

        [Test]
        public async Task EnumerateSolutionFiles_WithAbsolutePathProjectFilter_IsMadeRelative()
        {
            var inModels = Path.Combine(_root, "Core", "Models", "A.cs");
            var outside = Path.Combine(_root, "Core", "Other", "B.cs");
            foreach (var f in new[] { inModels, outside })
            {
                Directory.CreateDirectory(Path.GetDirectoryName(f));
                File.WriteAllText(f, "x");
            }

            var results = (await CreateScanner().EnumerateSolutionFilesAsync(new EnumerateSolutionFilesFilter
            {
                ExtensionFilter = ".cs",
                ProjectFilter = Path.Combine(_root, "Core", "Models")
            })).ToList();

            Assert.That(results, Has.Count.EqualTo(1));
            Assert.That(results[0], Does.EndWith(Path.Combine("Models", "A.cs")));
        }

        [TestCase("LMLocal.Tests.Unit\\Infrastructure\\Vs\\X.cs", "Tests", true)]
        [TestCase("LMLocal\\Core\\Models\\X.cs", "Models", true)]
        [TestCase("LMLocal\\Core\\Models\\X.cs", "X.cs", true)]
        [TestCase("LMLocal\\Core\\Models\\X.cs", "Core\\Models", true)]
        [TestCase("LMLocal\\Core\\Models\\X.cs", "core/models", true)]
        [TestCase("LMLocal\\Core\\Models\\X.cs", "LMLocal\\Core\\Models\\X.cs", true)]
        [TestCase("LMLocal\\Core\\Models\\X.cs", "Core\\Common", false)]
        [TestCase("LMLocal\\Core\\Models\\X.cs", "Models\\Core", false)]
        [TestCase("LMLocal\\Core\\Models\\X.cs", "Nope", false)]
        [TestCase("LMLocal\\Core\\Models\\X.cs", "Local\\Core", false)]
        [TestCase("LMLocal\\Core\\Models\\X.cs", "Core\\Mod", false)]
        [TestCase("LMLocal\\Application\\ChatSession\\X.cs", "LMLocal\\Application\\Chat", false)]
        [TestCase("LMLocal\\Application\\ChatSessionStream\\X.cs", "Application\\Chat", false)]
        [TestCase("LMLocal\\Application\\Chat\\X.cs", "Application\\Chat", true)]
        [TestCase("LMLocal.Tests.Unit\\A\\X.cs", "LMLocal\\", false)]
        [TestCase("LMLocal\\A\\X.cs", "LMLocal/", true)]
        [TestCase("LMLocal.Tests.Unit\\A\\X.cs", "LMLocal", true)]
        [TestCase("LMLocal\\Core\\Models\\X.cs", "  ", true)]
        [TestCase("LMLocal\\Core\\Models\\X.cs", "\\", true)]
        public void MatchesProjectFilter_Cases(string relativePath, string filter, bool expected)
        {
            Assert.That(VsSolutionFilesScanner.MatchesProjectFilter(relativePath, filter), Is.EqualTo(expected));
        }

        [Test]
        public void MatchesProjectFilter_WithoutSeparator_DoesNotMatchAcrossComponents()
        {
            // Pre-existing semantics are kept: a separator-free filter must lie within a single component.
            Assert.That(VsSolutionFilesScanner.MatchesProjectFilter("Core\\Models\\X.cs", "CoreModels"), Is.False);
            Assert.That(VsSolutionFilesScanner.MatchesProjectFilter("Core\\Models\\X.cs", "reMod"), Is.False);
        }

        [TestCase("Core/Models/SubAgentsConfig.cs", new[] { @"Core\Models\SubAgentsConfig.cs" })]
        [TestCase(@"core\models\subagentsconfig", new[] { @"Core\Models\SubAgentsConfig.cs" })]
        [TestCase(@"./Core//Models\SubAgentsConfig.cs", new[] { @"Core\Models\SubAgentsConfig.cs" })]
        [TestCase("Models/SubAgentsConfig.cs", new[] { @"Core\Models\SubAgentsConfig.cs", @"Other\Models\SubAgentsConfig.cs" })]
        [TestCase("Models/*Config.cs", new[] { @"Core\Models\SubAgentsConfig.cs", @"Other\Models\SubAgentsConfig.cs" })]
        [TestCase("Core/Models/", new[] { @"Core\Models\SubAgentsConfig.cs" })]
        [TestCase("Deep/A.cs", new[] { @"Core\Models\Deep\A.cs" })]
        [TestCase("Core/SubAgentsConfig.cs", new string[0])]
        [TestCase("Mod/SubAgentsConfig.cs", new string[0])]
        [TestCase("Core/Models/A.cs", new string[0])]
        [TestCase("SubAgentsConfig.cs", new[] { @"Core\Models\SubAgentsConfig.cs", @"Core\ModelsX\SubAgentsConfig.cs", @"Other\Models\SubAgentsConfig.cs" })]
        public async Task EnumerateSolutionFiles_FileNameWithFolders_MatchesFoldersRightAboveTheFile(string fileName, string[] expected)
        {
            foreach (var relative in new[] { @"Core\Models\SubAgentsConfig.cs", @"Other\Models\SubAgentsConfig.cs", @"Core\ModelsX\SubAgentsConfig.cs", @"Core\Models\Deep\A.cs" })
            {
                var f = Path.Combine(_root, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(f));
                File.WriteAllText(f, "x");
            }

            var results = (await CreateScanner().EnumerateSolutionFilesAsync(new EnumerateSolutionFilesFilter { FileName = fileName, ReturnRelative = true })).ToList();

            Assert.That(results, Is.EquivalentTo(expected));
        }

        [Test]
        public async Task EnumerateSolutionFiles_AbsoluteFileName_MatchesThatFile()
        {
            var target = Path.Combine(_root, "Core", "Models", "A.cs");
            var other = Path.Combine(_root, "Other", "Models", "A.cs");
            foreach (var f in new[] { target, other })
            {
                Directory.CreateDirectory(Path.GetDirectoryName(f));
                File.WriteAllText(f, "x");
            }

            var results = (await CreateScanner().EnumerateSolutionFilesAsync(new EnumerateSolutionFilesFilter { FileName = target, ReturnRelative = true })).ToList();

            Assert.That(results, Is.EqualTo(new[] { Path.Combine("Core", "Models", "A.cs") }));
        }

        [TestCase(0, 3, false, 0)]
        [TestCase(3, 3, false, 3)]
        [TestCase(4, 3, true, 3)]
        [TestCase(10, 3, true, 3)]
        public void TrimToLimit_ReportsAndRemovesOverflow(int count, int limit, bool expectedTruncated, int expectedCount)
        {
            var files = Enumerable.Range(1, count).Select(i => "f" + i).ToList();

            bool truncated = VsSolutionFilesScanner.TrimToLimit(files, limit);

            Assert.That(truncated, Is.EqualTo(expectedTruncated));
            Assert.That(files, Has.Count.EqualTo(expectedCount));
            Assert.That(files, Is.EqualTo(Enumerable.Range(1, expectedCount).Select(i => "f" + i)), "order of kept files must be preserved");
        }

        [Test]
        public async Task EnumerateSolutionFiles_LimitPlusOneProbe_DetectsCapExactlyAtLimit()
        {
            // The tools enumerate with Limit = cap + 1: exactly 'cap' files must not be reported as truncated,
            // 'cap + 1' files must.
            for (int i = 1; i <= 4; i++)
            {
                var f = Path.Combine(_root, "P", $"file{i}.cs");
                Directory.CreateDirectory(Path.GetDirectoryName(f));
                File.WriteAllText(f, "x");
            }

            var atCap = (await CreateScanner().EnumerateSolutionFilesAsync(new EnumerateSolutionFilesFilter { ExtensionFilter = ".cs", Limit = 4 + 1 })).ToList();
            var overCap = (await CreateScanner().EnumerateSolutionFilesAsync(new EnumerateSolutionFilesFilter { ExtensionFilter = ".cs", Limit = 3 + 1 })).ToList();

            Assert.That(VsSolutionFilesScanner.TrimToLimit(atCap, 4), Is.False);
            Assert.That(atCap, Has.Count.EqualTo(4));
            Assert.That(VsSolutionFilesScanner.TrimToLimit(overCap, 3), Is.True);
            Assert.That(overCap, Has.Count.EqualTo(3));
        }

        [Test]
        public async Task EnumerateSolutionFiles_PathMissingOnDisk_IsNotReturned()
        {
            var existing = Path.Combine(_root, "Src", "exists.cs");
            var missing = Path.Combine(_root, "Src", "missing.cs");
            Directory.CreateDirectory(Path.GetDirectoryName(existing));
            File.WriteAllText(existing, "x");

            var results = (await CreateScannerWithProvider(new FixedFileProvider(existing, missing))
                .EnumerateSolutionFilesAsync(new EnumerateSolutionFilesFilter { ExtensionFilter = ".cs" })).ToList();

            Assert.That(results, Has.Count.EqualTo(1));
            Assert.That(results[0], Does.EndWith("exists.cs"));
        }

        [Test]
        public async Task EnumerateSolutionFiles_DirectoryWithTrailingSeparator_IsNotReturned()
        {
            var folder = Path.Combine(_root, "Empty");
            var file = Path.Combine(_root, "Empty", "a.cs");
            Directory.CreateDirectory(folder);
            File.WriteAllText(file, "x");

            var results = (await CreateScannerWithProvider(new FixedFileProvider(folder + "\\", file))
                .EnumerateSolutionFilesAsync(new EnumerateSolutionFilesFilter())).ToList();

            Assert.That(results, Has.Count.EqualTo(1), "a folder reported with a trailing separator must not be taken for a file");
            Assert.That(results[0], Does.EndWith("a.cs"));
        }

        [Test]
        public async Task EnumerateSolutionFiles_OnlyMatchingPathsAreCheckedOnDisk()
        {
            int fileExistsCalls = 0;
            var fileSystem = new Mock<IFileSystem>();
            fileSystem.Setup(fs => fs.FileExists(It.IsAny<string>()))
                      .Callback<string>(path => fileExistsCalls++)
                      .Returns(true);

            var provider = new FixedFileProvider(Path.Combine(_root, "Src", "a.cs"), Path.Combine(_root, "Src", "b.txt"));
            var results = (await CreateScannerWithProvider(provider, fileSystem.Object)
                .EnumerateSolutionFilesAsync(new EnumerateSolutionFilesFilter { ExtensionFilter = ".cs" })).ToList();

            Assert.That(results, Has.Count.EqualTo(1));
            Assert.That(fileExistsCalls, Is.EqualTo(1), "the disk must not be asked about a path the filter drops");
        }

        [Test]
        public async Task EnumerateSolutionFiles_StopsCheckingTheDiskAtTheLimit()
        {
            int fileExistsCalls = 0;
            var fileSystem = new Mock<IFileSystem>();
            fileSystem.Setup(fs => fs.FileExists(It.IsAny<string>()))
                      .Callback<string>(path => fileExistsCalls++)
                      .Returns(true);

            var files = Enumerable.Range(1, 6).Select(i => Path.Combine(_root, "Src", $"file{i}.cs")).ToArray();
            var results = (await CreateScannerWithProvider(new FixedFileProvider(files), fileSystem.Object)
                .EnumerateSolutionFilesAsync(new EnumerateSolutionFilesFilter { ExtensionFilter = ".cs", Limit = 3 })).ToList();

            Assert.That(results, Has.Count.EqualTo(3));
            Assert.That(fileExistsCalls, Is.EqualTo(3), "no path past the limit is checked on disk");
        }

        [Test]
        public async Task EnumerateSolutionFiles_PathThatIsNotAFilePath_IsSkippedAndTheRestIsReturned()
        {
            var file = Path.Combine(_root, "Src", "a.cs");
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            File.WriteAllText(file, "x");

            // Path.IsPathRooted throws on '|' and Path.GetFullPath on a URL; File.Exists used to drop both silently.
            var provider = new FixedFileProvider(@"C:\bad|name.cs", "http://server/site/page.aspx", file);
            var results = (await CreateScannerWithProvider(provider)
                .EnumerateSolutionFilesAsync(new EnumerateSolutionFilesFilter())).ToList();

            Assert.That(results, Has.Count.EqualTo(1));
            Assert.That(results[0], Does.EndWith("a.cs"));
        }

        [Test]
        public async Task EnumerateSolutionFiles_SeveralFilters_ReturnWhatSeparateCallsReturn()
        {
            var files = new[] { "Core\\A.cs", "Core\\UserService.cs", "Tests\\UserServiceTests.cs" }
                .Select(relative => Path.Combine(_root, relative)).ToArray();
            foreach (var file in files)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file));
                File.WriteAllText(file, "x");
            }

            var filters = new[]
            {
                new EnumerateSolutionFilesFilter { ExtensionFilter = ".cs", FileName = "*Service*", Limit = 2 },
                new EnumerateSolutionFilesFilter { ExtensionFilter = ".cs", ProjectFilter = "Core" },
                new EnumerateSolutionFilesFilter { FileName = ".", ReturnRelative = false, Limit = 1 }
            };

            var scanner = CreateScannerWithProvider(new FixedFileProvider(files));

            var combined = await scanner.EnumerateSolutionFilesAsync(filters);

            Assert.That(combined, Has.Count.EqualTo(filters.Length));
            for (int i = 0; i < filters.Length; i++)
            {
                var separate = await scanner.EnumerateSolutionFilesAsync(filters[i]);
                Assert.That(combined[i], Is.EqualTo(separate), $"filter {i}");
            }
        }

        [Test]
        public async Task EnumerateSolutionFiles_SeveralFilters_WalkTheHierarchyOnce()
        {
            var file = Path.Combine(_root, "Src", "a.cs");
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            File.WriteAllText(file, "x");

            int getFilesCalls = 0;
            var provider = new Mock<ISolutionFileProvider>();
            provider.Setup(p => p.GetFiles(It.IsAny<Microsoft.VisualStudio.Shell.Interop.IVsSolution>(), It.IsAny<bool>()))
                    .Callback(() => getFilesCalls++)
                    .Returns(new[] { file });

            var results = await CreateScannerWithProvider(provider.Object).EnumerateSolutionFilesAsync(new[]
            {
                new EnumerateSolutionFilesFilter { FileName = "*a*" },
                new EnumerateSolutionFilesFilter { FileName = "*b*" },
                new EnumerateSolutionFilesFilter { FileName = "." }
            });

            Assert.That(getFilesCalls, Is.EqualTo(1));
            Assert.That(results[0], Has.Count.EqualTo(1));
            Assert.That(results[1], Is.Empty);
        }

        [Test]
        public async Task EnumerateSolutionFiles_SeveralFilters_CheckEachPathOnceOnDisk()
        {
            var paths = new[] { Path.Combine(_root, "Src", "a.cs"), Path.Combine(_root, "Src", "b.cs") };
            foreach (var path in paths)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllText(path, "x");
            }

            var checkedPaths = new List<string>();
            var fileSystem = new Mock<IFileSystem>();
            fileSystem.Setup(fs => fs.FileExists(It.IsAny<string>()))
                      .Callback<string>(path => checkedPaths.Add(path))
                      .Returns(true);

            var results = await CreateScannerWithProvider(new FixedFileProvider(paths), fileSystem.Object)
                .EnumerateSolutionFilesAsync(new[]
                {
                    new EnumerateSolutionFilesFilter { FileName = "." },
                    new EnumerateSolutionFilesFilter { FileName = "*a*" }
                });

            Assert.That(results[0], Has.Count.EqualTo(2));
            Assert.That(results[1], Has.Count.EqualTo(1));
            Assert.That(checkedPaths, Has.Count.EqualTo(2));
            Assert.That(checkedPaths, Is.Unique);
        }

        private VsSolutionFilesScanner CreateScanner(IFileSystem fileSystem = null)
        {
            var provider = new TestFileProvider(_root);
            var dependencies = new TestVsDependencies(_root);
            return new VsSolutionFilesScanner(dependencies, new TestUiThreadGuard(), new PathResolver(), provider, fileSystem ?? new DefaultFileSystem());
        }

        [Test]
        public async Task EnumerateSolutionFiles_FiltersWithDifferentIncludeProjects_WalkEveryHierarchyBeforeFiltering()
        {
            var source = Path.Combine(_root, "Src", "a.cs");
            var project = Path.Combine(_root, "Src", "Src.csproj");
            Directory.CreateDirectory(Path.GetDirectoryName(source));
            File.WriteAllText(source, "x");
            File.WriteAllText(project, "x");

            // Filtering runs after the first await, off the UI thread, so every GetFiles must come before the first disk check.
            int diskChecks = 0;
            var walksAfterFiltering = new List<bool>();
            var fileSystem = new Mock<IFileSystem>();
            fileSystem.Setup(fs => fs.FileExists(It.IsAny<string>()))
                      .Callback(() => diskChecks++)
                      .Returns(true);
            var provider = new Mock<ISolutionFileProvider>();
            provider.Setup(p => p.GetFiles(It.IsAny<Microsoft.VisualStudio.Shell.Interop.IVsSolution>(), It.IsAny<bool>()))
                    .Callback(() => walksAfterFiltering.Add(diskChecks > 0))
                    .Returns<Microsoft.VisualStudio.Shell.Interop.IVsSolution, bool>((solution, includeProjects) => includeProjects ? new[] { source, project } : new[] { source });

            var results = await CreateScannerWithProvider(provider.Object, fileSystem.Object).EnumerateSolutionFilesAsync(new[]
            {
                new EnumerateSolutionFilesFilter { FileName = ".", IncludeProjects = true },
                new EnumerateSolutionFilesFilter { FileName = ".", IncludeProjects = false }
            });

            Assert.That(walksAfterFiltering, Is.EqualTo(new[] { false, false }));
            Assert.That(results[0], Has.Count.EqualTo(2));
            Assert.That(results[1], Has.Count.EqualTo(1));
        }

        private VsSolutionFilesScanner CreateScannerWithProvider(ISolutionFileProvider provider, IFileSystem fileSystem = null)
        {
            var dependencies = new TestVsDependencies(_root);
            return new VsSolutionFilesScanner(dependencies, new TestUiThreadGuard(), new PathResolver(), provider, fileSystem ?? new DefaultFileSystem());
        }



        private class TestFileProvider : ISolutionFileProvider
        {
            private readonly string _root;
            public TestFileProvider(string root) { _root = root; }
            public IEnumerable<string> GetFiles(Microsoft.VisualStudio.Shell.Interop.IVsSolution solution, bool includeProjects = false) => Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories);
        }

        private class FixedFileProvider : ISolutionFileProvider
        {
            private readonly string[] _paths;
            public FixedFileProvider(params string[] paths) { _paths = paths; }
            public IEnumerable<string> GetFiles(Microsoft.VisualStudio.Shell.Interop.IVsSolution solution, bool includeProjects = false) => _paths;
        }

        private class TestVsDependencies : IVsDependencies
        {
            private readonly string _solutionDirectory;
            private readonly Microsoft.VisualStudio.Shell.Interop.IVsSolution _solution;

#pragma warning disable CS0067
            public event Action SolutionOpened;
            public event Action SolutionClosed;
#pragma warning restore CS0067

            public bool IsSolutionOpen => true;

            public TestVsDependencies(string solutionDirectory)
            {
                _solutionDirectory = solutionDirectory;
                // Create a mock IVsSolution
                var solutionMock = new Mock<Microsoft.VisualStudio.Shell.Interop.IVsSolution>();
                _solution = solutionMock.Object;
            }

            public Task InitializeAsync()
            {
                return Task.CompletedTask;
            }

            public string GetSolutionDirectory()
            {
                return _solutionDirectory;
            }

            public string GetSolutionFile()
            {
                return null;
            }

            public string GetVsKey()
            {
                return string.Empty;
            }

#pragma warning disable CS0067
            public event Action<bool> SolutionChanged;
#pragma warning restore CS0067

            public Microsoft.VisualStudio.Shell.Interop.IVsSolution GetSolution()
            {
                return _solution;
            }

            public DTE2 GetDTE()
            {
                return null;
            }
        }
    }
}
