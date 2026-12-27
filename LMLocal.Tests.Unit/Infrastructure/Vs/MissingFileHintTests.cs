using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Infrastructure.Persistence;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common;
using Moq;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Vs
{
    /// <summary>
    /// The hint that read_file_lines, get_symbol_info and get_symbol_info_js add to "File not found": where a file of that name exists, else where a type of that name is declared.
    /// Runs on real temporary folders, like <see cref="SearchScopeResolverTests"/>.
    /// </summary>
    [TestFixture]
    public class MissingFileHintTests
    {
        private string _root;
        private string _solutionDir;
        private MissingFileHint _hint;

        [SetUp]
        public void SetUp()
        {
            _root = Path.Combine(Path.GetTempPath(), "MissingFileHintTests", Guid.NewGuid().ToString());
            _solutionDir = Path.Combine(_root, "Solution");
            Directory.CreateDirectory(_solutionDir);
            _hint = new MissingFileHint(new PathResolver(), new DefaultFileSystem());
        }

        [TearDown]
        public void TearDown()
        {
            try { if (Directory.Exists(_root)) Directory.Delete(_root, true); } catch { }
        }

        private void Create(string relativePath)
        {
            Create(relativePath, "x");
        }

        private void Create(string relativePath, string content)
        {
            string full = Path.Combine(_solutionDir, relativePath);
            string directory = Path.GetDirectoryName(full);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);
            File.WriteAllText(full, content);
        }

        private Task<string> BuildAsync(string requested, string shown = null, CancellationToken token = default)
        {
            return _hint.BuildFileNotFoundErrorAsync(requested, shown ?? requested, _solutionDir, token);
        }

        [Test]
        public async Task OneFileWithThatName_NamesItsPath()
        {
            Create(@"LMLocal\Application\ChatSession\ChatSessionState.cs");

            string error = await BuildAsync(@"LMLocal\Application\ChatSessionState.cs");

            Assert.That(error, Is.EqualTo(
                @"File not found: 'LMLocal\Application\ChatSessionState.cs'. The file 'ChatSessionState.cs' exists at 'LMLocal\Application\ChatSession\ChatSessionState.cs': call again with that path."));
        }

        [Test]
        public async Task ShownPathIsPrintedAndTheRequestedOneLooksTheNameUp()
        {
            Create(@"App\Chat\Compactor.cs");
            string shown = Path.Combine(_solutionDir, @"Wrong\Compactor.cs");

            string error = await BuildAsync(@"Wrong\Compactor.cs", shown);

            Assert.That(error, Does.StartWith("File not found: '" + shown + "'. "));
            Assert.That(error, Does.Contain(@"exists at 'App\Chat\Compactor.cs'"));
        }

        [Test]
        public async Task PathWithAFolderSplitAtTheWrongDot_NamesTheRealProjectFolder()
        {
            // A model wrote "LMLocal\Tests.Unit\..." for the project folder "LMLocal.Tests.Unit".
            Create(@"LMLocal.Tests.Unit\Internal\ToolHistoryPrunerTests.cs");

            string error = await BuildAsync(@"LMLocal\Tests.Unit\Internal\ToolHistoryPrunerTests.cs");

            Assert.That(error, Does.Contain(@"exists at 'LMLocal.Tests.Unit\Internal\ToolHistoryPrunerTests.cs'"));
        }

        [Test]
        public async Task SeveralFilesWithThatName_ListsThemShortestFirst()
        {
            Create(@"App\Chat\Compactor.cs");
            Create(@"Lib\Compactor.cs");

            string error = await BuildAsync(@"Other\Compactor.cs");

            Assert.That(error, Is.EqualTo(
                @"File not found: 'Other\Compactor.cs'. Files named 'Compactor.cs' exist at: 'Lib\Compactor.cs', 'App\Chat\Compactor.cs'. Call again with the right one."));
        }

        [Test]
        public async Task NoFileWithThatName_SaysSo()
        {
            Create(@"App\Chat\Compactor.cs");

            string error = await BuildAsync(@"App\NoSuchSerializer.cs");

            Assert.That(error, Is.EqualTo(
                @"File not found: 'App\NoSuchSerializer.cs'. No file named 'NoSuchSerializer.cs' exists anywhere in the workspace."));
        }

        [Test]
        public async Task TypeDeclaredInAnotherFile_NamesThatFileAndLine()
        {
            Create(@"Projects\ProjectBuildConfiguration.cs", "using System;\n\n    internal static class ProjectConfigurationReader");

            string error = await BuildAsync(@"Projects\ProjectConfigurationReader.cs");

            Assert.That(error, Is.EqualTo(
                @"File not found: 'Projects\ProjectConfigurationReader.cs'. No file named 'ProjectConfigurationReader.cs' exists anywhere in the workspace."
                + @" A type named 'ProjectConfigurationReader' is declared in 'Projects\ProjectBuildConfiguration.cs' at line 3: read that file."));
        }

        [Test]
        public async Task PartialTypeInSeveralFiles_ListsThemShortestPathFirst()
        {
            Create(@"Tests\AppTests.Shared.cs", "namespace App\n{\n    public partial class AppTestBase\n    {\n    }\n}");
            Create(@"Tests\AppTests.Other.cs", "public partial class AppTestBase");

            string error = await BuildAsync(@"Tests\AppTestBase.cs");

            Assert.That(error, Does.EndWith(
                " A type named 'AppTestBase' is declared in: 'Tests\\AppTests.Other.cs' (line 1), 'Tests\\AppTests.Shared.cs' (line 3). Read the one you need."));
        }

        [Test]
        public async Task NameOnlyInACommentOrInCode_SaysNothingAboutAType()
        {
            Create(@"Projects\ProjectBuildConfiguration.cs", "// class ProjectConfigurationReader\nvar reader = new ProjectConfigurationReader();");

            string error = await BuildAsync(@"Projects\ProjectConfigurationReader.cs");

            Assert.That(error, Is.EqualTo(
                @"File not found: 'Projects\ProjectConfigurationReader.cs'. No file named 'ProjectConfigurationReader.cs' exists anywhere in the workspace."));
        }

        [Test]
        public async Task NameWithANonCsExtension_DoesNotReadTheCsFiles()
        {
            Create(@"src\app.cs", "internal class app\n{\n}");

            string error = await BuildAsync(@"src\app.js");

            Assert.That(error, Is.EqualTo(@"File not found: 'src\app.js'. No file named 'app.js' exists anywhere in the workspace."));
        }

        [Test]
        public async Task FileLockedByAnotherProcess_IsSkippedAndTheTypeIsStillNamed()
        {
            Create(@"Projects\Locked.cs", "internal class Locked\n{\n}");
            Create(@"Projects\ProjectBuildConfiguration.cs", "internal static class ProjectConfigurationReader");

            string error;
            using (new FileStream(Path.Combine(_solutionDir, @"Projects\Locked.cs"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                error = await BuildAsync(@"Projects\ProjectConfigurationReader.cs");

            Assert.That(error, Does.EndWith(" A type named 'ProjectConfigurationReader' is declared in 'Projects\\ProjectBuildConfiguration.cs' at line 1: read that file."));
        }

        [Test]
        public void CancelledDuringTheTypeScan_ThrowsInsteadOfReportingAFailedScan()
        {
            Create(@"Projects\ProjectBuildConfiguration.cs", "internal static class ProjectConfigurationReader");
            var real = new DefaultFileSystem();
            var cts = new CancellationTokenSource();
            var fileSystem = new Mock<IFileSystem>();
            fileSystem.Setup(f => f.DirectoryExists(It.IsAny<string>())).Returns<string>(Directory.Exists);
            fileSystem.Setup(f => f.EnumerateDirectoryAsync(It.IsAny<string>(), It.IsAny<HashSet<string>>(), It.IsAny<CancellationToken>()))
                .Returns<string, HashSet<string>, CancellationToken>((path, excluded, token) => real.EnumerateDirectoryAsync(path, excluded, token));
            fileSystem.Setup(f => f.ReadLinesAsync(It.IsAny<string>(), It.IsAny<Action<int, string>>(), It.IsAny<CancellationToken>()))
                .Returns(() =>
                {
                    cts.Cancel();
                    return Task.FromCanceled(cts.Token);
                });
            var hint = new MissingFileHint(new PathResolver(), fileSystem.Object);

            Assert.That(async () => await hint.BuildFileNotFoundErrorAsync(@"Projects\ProjectConfigurationReader.cs", @"Projects\ProjectConfigurationReader.cs", _solutionDir, cts.Token),
                Throws.InstanceOf<OperationCanceledException>());
        }

        [Test]
        public async Task NameWithoutExtension_IsPlainFileNotFound()
        {
            Create(@"App\Makefile");

            string error = await BuildAsync(@"Other\Makefile");

            Assert.That(error, Is.EqualTo(@"File not found: 'Other\Makefile'."));
        }

        [Test]
        public async Task EmptyPath_IsPlainFileNotFound()
        {
            string error = await BuildAsync(string.Empty, "x");

            Assert.That(error, Is.EqualTo("File not found: 'x'."));
        }

        // ---- folder hints -------------------------------------------------------------------------

        [Test]
        public async Task TryResolveUniqueFolder_FolderWithoutFirstSegment_ReturnsItWithANote()
        {
            string full = Path.Combine(_solutionDir, "LMLocal", "Infrastructure", "VisualStudio");
            Directory.CreateDirectory(full);

            var resolved = await _hint.TryResolveUniqueFolderAsync("Infrastructure/VisualStudio", _solutionDir, CancellationToken.None);

            Assert.That(resolved, Is.Not.Null);
            Assert.That(resolved.AbsolutePath, Is.EqualTo(full).IgnoreCase);
            Assert.That(resolved.Note, Is.EqualTo(
                "Path 'Infrastructure/VisualStudio' does not exist; used 'LMLocal\\Infrastructure\\VisualStudio', the only folder whose path ends with it in the workspace. Cite this path."));
        }

        [Test]
        public async Task BuildFolderNotFoundError_SeveralFolders_ListsThem()
        {
            Directory.CreateDirectory(Path.Combine(_solutionDir, "LMLocal", "Core", "Models"));
            Directory.CreateDirectory(Path.Combine(_solutionDir, "LMLocal.Tests.Unit", "Core", "Models"));

            string error = await _hint.BuildFolderNotFoundErrorAsync("Core/Models", "Core/Models", _solutionDir, CancellationToken.None);

            Assert.That(error, Does.StartWith("Folder not found: 'Core/Models'."));
            Assert.That(error, Does.Contain("'LMLocal\\Core\\Models'"));
            Assert.That(error, Does.Contain("'LMLocal.Tests.Unit\\Core\\Models'"));
        }

        // ---- TryResolveUniqueAsync ----------------------------------------------------------------

        [Test]
        public async Task TryResolveUnique_OneFileWithThatName_ReturnsItWithANote()
        {
            string full = Path.Combine(_solutionDir, @"LMLocal\Resources\js\store\settings.store.js");
            Create(@"LMLocal\Resources\js\store\settings.store.js");

            var resolved = await _hint.TryResolveUniqueAsync(@"Resources\js\store\settings.store.js", _solutionDir, CancellationToken.None);

            Assert.That(resolved, Is.Not.Null);
            Assert.That(resolved.RelativePath, Is.EqualTo(@"LMLocal\Resources\js\store\settings.store.js"));
            Assert.That(resolved.AbsolutePath, Is.EqualTo(full).IgnoreCase);
            Assert.That(resolved.Note, Is.EqualTo(
                @"Path 'Resources\js\store\settings.store.js' does not exist; used 'LMLocal\Resources\js\store\settings.store.js', the only file with that name in the workspace. Cite this path."));
        }

        [Test]
        public async Task TryResolveUnique_BareFileName_ReturnsTheOnlyFile()
        {
            Create(@"App\Chat\Compactor.cs");

            var resolved = await _hint.TryResolveUniqueAsync("Compactor.cs", _solutionDir, CancellationToken.None);

            Assert.That(resolved.RelativePath, Is.EqualTo(@"App\Chat\Compactor.cs"));
        }

        [Test]
        public async Task TryResolveUnique_SeveralFilesWithThatName_ReturnsNull()
        {
            Create(@"App\Chat\Compactor.cs");
            Create(@"Lib\Compactor.cs");

            Assert.That(await _hint.TryResolveUniqueAsync(@"Other\Compactor.cs", _solutionDir, CancellationToken.None), Is.Null);
        }

        [Test]
        public async Task TryResolveUnique_NoFileWithThatName_ReturnsNull()
        {
            Create(@"App\Chat\Compactor.cs");

            Assert.That(await _hint.TryResolveUniqueAsync(@"App\NoSuchSerializer.cs", _solutionDir, CancellationToken.None), Is.Null);
        }

        [TestCase(@"Other\Makefile")]
        [TestCase(@"LMLocal\Commands\*")]
        [TestCase("")]
        public async Task TryResolveUnique_NotAFileName_ReturnsNull(string requested)
        {
            Create(@"App\Makefile");
            Create(@"LMLocal\Commands\A.cs");

            Assert.That(await _hint.TryResolveUniqueAsync(requested, _solutionDir, CancellationToken.None), Is.Null);
        }

        [Test]
        public void CancelledByTheCaller_Propagates()
        {
            Create(@"App\Chat\Compactor.cs");
            using (var cts = new CancellationTokenSource())
            {
                cts.Cancel();

                Assert.CatchAsync<OperationCanceledException>(() => BuildAsync(@"Other\Compactor.cs", null, cts.Token));
            }
        }
    }
}
