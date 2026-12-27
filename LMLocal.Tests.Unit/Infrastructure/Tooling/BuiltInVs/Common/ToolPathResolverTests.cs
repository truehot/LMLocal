using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using LMLocal.Infrastructure.Persistence;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Tooling.BuiltInVs.Common
{
    [TestFixture]
    public class ToolPathResolverTests
    {
        private string _root;
        private string _solutionDir;
        private ToolPathResolver _resolver;

        [SetUp]
        public void SetUp()
        {
            _root = Path.Combine(Path.GetTempPath(), "ToolPathResolverTests", Guid.NewGuid().ToString());
            _solutionDir = Path.Combine(_root, "Solution");
            Directory.CreateDirectory(_solutionDir);
            _resolver = new ToolPathResolver(new PathResolver(), new DefaultFileSystem());
        }

        [TearDown]
        public void TearDown()
        {
            try { if (Directory.Exists(_root)) Directory.Delete(_root, true); } catch { }
        }

        private string CreateFile(string relativePath, string content = "x")
        {
            string full = Path.Combine(_solutionDir, relativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(full));
            File.WriteAllText(full, content);
            return full;
        }

        private string CreateFolder(string relativePath)
        {
            string full = Path.Combine(_solutionDir, relativePath);
            Directory.CreateDirectory(full);
            return full;
        }

        private static Func<string, System.Threading.Tasks.Task<IReadOnlyList<string>>> Projects(Dictionary<string, string> byName)
        {
            return name => System.Threading.Tasks.Task.FromResult<IReadOnlyList<string>>(
                byName.TryGetValue(name, out string dir) ? new[] { dir } : new string[0]);
        }

        private static Func<string, System.Threading.Tasks.Task<IReadOnlyList<string>>> NoProjects => Projects(new Dictionary<string, string>());

        // ---- value type ---------------------------------------------------------------------------

        [Test]
        public async Task Resolve_ArrayForSinglePath_IsTypeError()
        {
            var result = await _resolver.ResolveAsync(new[] { "App/a.cs" }, "file_path", ToolPathKind.File, false, _solutionDir);

            Assert.That(result.Error, Is.EqualTo("Parameter 'file_path' must be a path string, not an array."));
        }

        [Test]
        public async Task Resolve_NumberValue_IsTypeError()
        {
            var result = await _resolver.ResolveAsync(42, "file_path", ToolPathKind.File, false, _solutionDir);

            Assert.That(result.Error, Is.EqualTo("Parameter 'file_path' must be a path string, not a number."));
        }

        [Test]
        public async Task Resolve_ObjectValue_IsTypeError()
        {
            var result = await _resolver.ResolveAsync(new Dictionary<string, object>(), "file_path", ToolPathKind.File, false, _solutionDir);

            Assert.That(result.Error, Is.EqualTo("Parameter 'file_path' must be a path string, not an object."));
        }

        [Test]
        public async Task Resolve_EmptyValue_NamesTheParameter()
        {
            var result = await _resolver.ResolveAsync("  ", "directory_path", ToolPathKind.Folder, false, _solutionDir);

            Assert.That(result.Error, Is.EqualTo("Parameter 'directory_path' is empty."));
        }

        // ---- normalization ------------------------------------------------------------------------

        [TestCase(" App/a.cs ", "App/a.cs")]
        [TestCase("\"App/a.cs\"", "App/a.cs")]
        [TestCase("'App/a.cs'", "App/a.cs")]
        [TestCase("App/a.cs\"", "App/a.cs")]
        [TestCase("App/a\"b.cs", "App/a\"b.cs")]
        [TestCase(null, null)]
        public void Normalize_StripsSpacesAndOuterQuotes(string raw, string expected)
        {
            Assert.That(ToolPathResolver.Normalize(raw), Is.EqualTo(expected));
        }

        [Test]
        public void Normalize_QuotedPath_IsResolved()
        {
            string file = CreateFile(@"App\a.cs");

            var result = _resolver.ResolveAsync("\"App/a.cs\"", "file_path", ToolPathKind.File, false, _solutionDir).GetAwaiter().GetResult();

            Assert.That(result.Error, Is.Null);
            Assert.That(result.AbsolutePath, Is.EqualTo(file).IgnoreCase);
        }

        // ---- key ----------------------------------------------------------------------------------

        [Test]
        public void Key_SameSpellingsOfOneFile_HaveOneKey()
        {
            string file = CreateFile(@"App\a.cs");
            string absolute = file;

            var keys = new[]
            {
                ToolPathResolver.Key(@"App\a.cs", _solutionDir),
                ToolPathResolver.Key("App/a.cs", _solutionDir),
                ToolPathResolver.Key(" App/a.cs ", _solutionDir),
                ToolPathResolver.Key(absolute, _solutionDir),
                ToolPathResolver.Key("APP/A.CS", _solutionDir)
            };

            Assert.That(keys.Distinct().Count(), Is.EqualTo(1));
        }

        [Test]
        public void Key_UnresolvablePath_IsNormalizedText()
        {
            Assert.That(ToolPathResolver.Key(" App/*.cs ", _solutionDir), Is.EqualTo("app/*.cs"));
        }

        // ---- outside the solution -----------------------------------------------------------------

        [Test]
        public Task Resolve_FileOutsideSolution_IsOneErrorText() => AssertOutside(ToolPathKind.File);

        [Test]
        public Task Resolve_FolderOutsideSolution_IsOneErrorText() => AssertOutside(ToolPathKind.Folder);

        [Test]
        public Task Resolve_ProjectOutsideSolution_IsOneErrorText() => AssertOutside(ToolPathKind.Project);

        [Test]
        public Task Resolve_ScopeOutsideSolution_IsOneErrorText() => AssertOutside(ToolPathKind.Scope);

        [Test]
        public Task Resolve_TargetOutsideSolution_IsOneErrorText() => AssertOutside(ToolPathKind.Target);

        private async Task AssertOutside(ToolPathKind kind)
        {
            string outside = Path.Combine(_root, "Outside.txt");
            File.WriteAllText(outside, "x");

            var result = await _resolver.ResolveAsync(outside, "file_path", kind, false, _solutionDir);

            Assert.That(result.Success, Is.False);
            Assert.That(result.Error, Is.EqualTo(
                $"Path '{outside}' is outside the workspace root '{_solutionDir}' (resolves to '{outside}')."));
        }

        [Test]
        public async Task Resolve_RelativeEscapeOutsideSolution_Fails()
        {
            File.WriteAllText(Path.Combine(_root, "secret.cs"), "x");

            var result = await _resolver.ResolveAsync(@"..\secret.cs", "file_path", ToolPathKind.File, false, _solutionDir);

            Assert.That(result.Success, Is.False);
            Assert.That(result.Error, Does.Contain("outside the workspace root"));
        }

        [Test]
        public async Task Resolve_InvalidCharacters_IsInvalidPath()
        {
            var result = await _resolver.ResolveAsync("App/a<.cs", "file_path", ToolPathKind.File, false, _solutionDir);

            Assert.That(result.Success, Is.False);
            Assert.That(result.Error, Does.StartWith("Invalid path in 'file_path': 'App/a<.cs' ("));
        }

        // ---- file ---------------------------------------------------------------------------------

        [Test]
        public async Task Resolve_ExistingFile_Succeeds()
        {
            string file = CreateFile(@"App\Chat\Compactor.cs");

            var result = await _resolver.ResolveAsync(@"App\Chat\Compactor.cs", "file_path", ToolPathKind.File, false, _solutionDir);

            Assert.That(result.Error, Is.Null);
            Assert.That(result.AbsolutePath, Is.EqualTo(file).IgnoreCase);
            Assert.That(result.RelativePath, Is.EqualTo(@"App\Chat\Compactor.cs").IgnoreCase);
            Assert.That(result.Note, Is.Null);
        }

        [Test]
        public async Task Resolve_MissingFileWithOneNamesake_IsReplacedWithNote()
        {
            string file = CreateFile(@"App\Chat\Compactor.cs");

            var result = await _resolver.ResolveAsync(@"Other\Compactor.cs", "file_path", ToolPathKind.File, true, _solutionDir);

            Assert.That(result.Error, Is.Null);
            Assert.That(result.AbsolutePath, Is.EqualTo(file).IgnoreCase);
            Assert.That(result.Note, Is.EqualTo(
                @"Path 'Other\Compactor.cs' does not exist; used 'App\Chat\Compactor.cs', the only file with that name in the workspace. Cite this path."));
        }

        [Test]
        public async Task Resolve_MissingFileWithoutReplacement_NamesWhereItIs()
        {
            CreateFile(@"App\Chat\Compactor.cs");

            var result = await _resolver.ResolveAsync(@"Other\Compactor.cs", "file_path", ToolPathKind.File, false, _solutionDir);

            Assert.That(result.Success, Is.False);
            Assert.That(result.Error, Is.EqualTo(
                "File not found: 'Other\\Compactor.cs'. The file 'Compactor.cs' exists at 'App\\Chat\\Compactor.cs': call again with that path."));
        }

        [Test]
        public async Task Resolve_MissingFileWithSeveralNamesakes_ListsThem()
        {
            CreateFile(@"App\Chat\Compactor.cs");
            CreateFile(@"Lib\Compactor.cs");

            var result = await _resolver.ResolveAsync(@"Other\Compactor.cs", "file_path", ToolPathKind.File, false, _solutionDir);

            Assert.That(result.Success, Is.False);
            Assert.That(result.Error, Does.Contain("Files named 'Compactor.cs' exist at:"));
            Assert.That(result.Error, Does.Contain("'Lib\\Compactor.cs'"));
            Assert.That(result.Error, Does.Contain("'App\\Chat\\Compactor.cs'"));
        }

        [Test]
        public async Task Resolve_MissingFileWithNoNamesake_SaysNowhere()
        {
            CreateFile(@"App\Chat\Compactor.cs");

            var result = await _resolver.ResolveAsync(@"App\NoSuch.cs", "file_path", ToolPathKind.File, false, _solutionDir);

            Assert.That(result.Success, Is.False);
            Assert.That(result.Error, Does.Contain("No file named 'NoSuch.cs' exists anywhere in the workspace."));
        }

        // ---- folder -------------------------------------------------------------------------------

        [Test]
        public async Task Resolve_MissingFolderWithoutFirstSegment_IsReplacedWithNote()
        {
            string folder = CreateFolder(@"LMLocal\Infrastructure\VisualStudio");

            var result = await _resolver.ResolveAsync("Infrastructure/VisualStudio", "directory_path", ToolPathKind.Folder, true, _solutionDir);

            Assert.That(result.Error, Is.Null);
            Assert.That(result.AbsolutePath, Is.EqualTo(folder).IgnoreCase);
            Assert.That(result.IsFolder, Is.True);
            Assert.That(result.Note, Is.EqualTo(
                "Path 'Infrastructure/VisualStudio' does not exist; used 'LMLocal\\Infrastructure\\VisualStudio', the only folder whose path ends with it in the workspace. Cite this path."));
        }

        [Test]
        public async Task Resolve_MissingFolderWithSeveralMatches_ListsThem()
        {
            CreateFolder(@"LMLocal\Core\Models");
            CreateFolder(@"LMLocal.Tests.Unit\Core\Models");

            var result = await _resolver.ResolveAsync("Core/Models", "directory_path", ToolPathKind.Folder, true, _solutionDir);

            Assert.That(result.Success, Is.False);
            Assert.That(result.Error, Does.Contain("Folder not found: 'Core/Models'."));
            Assert.That(result.Error, Does.Contain("'LMLocal\\Core\\Models'"));
            Assert.That(result.Error, Does.Contain("'LMLocal.Tests.Unit\\Core\\Models'"));
        }

        [Test]
        public async Task Resolve_FolderMatchIsOnSegmentBoundary()
        {
            CreateFolder(@"App\StructureVisualStudio");

            var result = await _resolver.ResolveAsync("VisualStudio", "directory_path", ToolPathKind.Folder, true, _solutionDir);

            Assert.That(result.Success, Is.False);
            Assert.That(result.Error, Does.Contain("No folder whose path ends with that exists in the workspace."));
        }

        [Test]
        public async Task Resolve_FolderTailLookup_SkipsGeneratedFolders()
        {
            CreateFolder(@"App\bin\Nested");

            var result = await _resolver.ResolveAsync("bin/Nested", "directory_path", ToolPathKind.Folder, true, _solutionDir);

            Assert.That(result.Success, Is.False);
            Assert.That(result.Error, Does.Contain("No folder whose path ends with that exists in the workspace."));
        }

        [Test]
        public async Task Resolve_FileInsteadOfFolder_Fails()
        {
            CreateFile(@"App\a.cs");

            var result = await _resolver.ResolveAsync(@"App\a.cs", "directory_path", ToolPathKind.Folder, false, _solutionDir);

            Assert.That(result.Success, Is.False);
            Assert.That(result.Error, Is.EqualTo("Folder not found: 'App\\a.cs'. It is a file."));
        }

        // ---- project and target -------------------------------------------------------------------

        [Test]
        public async Task Resolve_MissingProjectFile_Fails()
        {
            var result = await _resolver.ResolveAsync(@"App\App.csproj", "project_path", ToolPathKind.Project, false, _solutionDir);

            Assert.That(result.Success, Is.False);
            Assert.That(result.Error, Is.EqualTo("Project file not found: 'App\\App.csproj'."));
        }

        [Test]
        public async Task Resolve_TargetThatDoesNotExist_Succeeds()
        {
            var result = await _resolver.ResolveAsync(@"App\New\file.cs", "file_path", ToolPathKind.Target, false, _solutionDir);

            Assert.That(result.Error, Is.Null);
            Assert.That(result.AbsolutePath, Is.EqualTo(Path.Combine(_solutionDir, @"App\New\file.cs")).IgnoreCase);
        }

        // ---- scope --------------------------------------------------------------------------------

        [Test]
        public async Task Resolve_ScopeFile_HasNoFolders()
        {
            CreateFile(@"App\a.cs");

            var result = await _resolver.ResolveAsync(@"App\a.cs", "file_path", ToolPathKind.Scope, true, _solutionDir, default, NoProjects);

            Assert.That(result.Error, Is.Null);
            Assert.That(result.IsFolder, Is.False);
            Assert.That(result.Line, Is.Null);
        }

        [Test]
        public async Task Resolve_ScopeFileWithLine_KeepsTheLine()
        {
            CreateFile(@"App\a.cs");

            var result = await _resolver.ResolveAsync(" App/a.cs:12 ", "file_path", ToolPathKind.Scope, true, _solutionDir, default, NoProjects);

            Assert.That(result.Error, Is.Null);
            Assert.That(result.Line, Is.EqualTo(12));
        }

        [Test]
        public async Task Resolve_ScopeFolder_IsAFolder()
        {
            string folder = CreateFolder(@"App\Sub");

            var result = await _resolver.ResolveAsync(@"App\Sub", "file_path", ToolPathKind.Scope, true, _solutionDir, default, NoProjects);

            Assert.That(result.Error, Is.Null);
            Assert.That(result.IsFolder, Is.True);
            Assert.That(result.Scope.Directories, Is.EqualTo(new[] { folder }).AsCollection.IgnoreCase);
        }

        [Test]
        public async Task Resolve_ScopeProjectName_IsTheProjectFolder()
        {
            string projectDir = CreateFolder(@"App\My.Project");

            var result = await _resolver.ResolveAsync("My.Project", "file_path", ToolPathKind.Scope, true, _solutionDir,
                default, Projects(new Dictionary<string, string> { ["My.Project"] = projectDir }));

            Assert.That(result.Error, Is.Null);
            Assert.That(result.Scope, Is.Not.Null);
            Assert.That(result.Scope.Directories, Is.EqualTo(new[] { projectDir }).AsCollection.IgnoreCase);
        }

        [Test]
        public async Task Resolve_ScopeExistingFolder_WinsOverProjectName()
        {
            CreateFolder(@"App\Shared");
            bool projectLookupCalled = false;

            var result = await _resolver.ResolveAsync("App/Shared", "file_path", ToolPathKind.Scope, true, _solutionDir, default,
                name =>
                {
                    projectLookupCalled = true;
                    return Task.FromResult<IReadOnlyList<string>>(new string[0]);
                });

            Assert.That(result.Error, Is.Null);
            Assert.That(projectLookupCalled, Is.False);
        }

        // ---- scope list ---------------------------------------------------------------------------

        [Test]
        public async Task Resolve_ScopeListOfTwoFolders_HasBoth()
        {
            string a = CreateFolder(@"App");
            string b = CreateFolder(@"Lib");

            var result = await _resolver.ResolveAsync("App, Lib", "path", ToolPathKind.ScopeList, true, _solutionDir, default, NoProjects);

            Assert.That(result.Error, Is.Null);
            Assert.That(result.Scope.Directories, Is.EqualTo(new[] { a, b }).AsCollection.IgnoreCase);
        }

        [TestCase("App; Lib")]
        [TestCase("App OR Lib")]
        [TestCase("app or lib")]
        public async Task Resolve_ScopeListSeparators_SplitTheString(string value)
        {
            CreateFolder(@"App");
            CreateFolder(@"Lib");

            var result = await _resolver.ResolveAsync(value, "path", ToolPathKind.ScopeList, true, _solutionDir, default, NoProjects);

            Assert.That(result.Error, Is.Null, result.Error);
            Assert.That(result.Scope.Directories.Count, Is.GreaterThanOrEqualTo(1));
        }

        [Test]
        public async Task Resolve_ScopeListAsArray_HasBoth()
        {
            string a = CreateFolder(@"App");
            string b = CreateFolder(@"Lib");

            var result = await _resolver.ResolveAsync(new object[] { "App", "Lib" }, "path", ToolPathKind.ScopeList, true, _solutionDir, default, NoProjects);

            Assert.That(result.Error, Is.Null);
            Assert.That(result.Scope.Directories, Is.EqualTo(new[] { a, b }).AsCollection.IgnoreCase);
        }

        [Test]
        public async Task Resolve_ScopeListAsSerializedArray_HasBoth()
        {
            string a = CreateFolder(@"App");
            string b = CreateFolder(@"Lib");

            var result = await _resolver.ResolveAsync("[\"App\",\"Lib\"]", "path", ToolPathKind.ScopeList, true, _solutionDir, default, NoProjects);

            Assert.That(result.Error, Is.Null);
            Assert.That(result.Scope.Directories, Is.EqualTo(new[] { a, b }).AsCollection.IgnoreCase);
        }

        [Test]
        public async Task Resolve_ExistingFileWithComma_IsOnePlace()
        {
            string file = CreateFile(@"App\a,b.cs");

            var result = await _resolver.ResolveAsync(@"App\a,b.cs", "path", ToolPathKind.ScopeList, true, _solutionDir, default, NoProjects);

            Assert.That(result.Error, Is.Null);
            Assert.That(result.Scope.Files, Is.EqualTo(new[] { file }).AsCollection.IgnoreCase);
            Assert.That(result.Scope.Directories, Is.Empty);
        }

        [Test]
        public async Task Resolve_ScopeListWithMissingItem_NamesTheItem()
        {
            CreateFolder(@"App");

            var result = await _resolver.ResolveAsync("App, Lib/Missing*", "path", ToolPathKind.ScopeList, true, _solutionDir, default, NoProjects);

            Assert.That(result.Success, Is.False);
            Assert.That(result.Error, Does.StartWith("Item 2 of 'path': "));
        }

        [Test]
        public async Task Resolve_ScopeListOfFileAndFolder_HasBoth()
        {
            string file = CreateFile(@"App\a.cs");
            string folder = CreateFolder(@"App\Sub");

            var result = await _resolver.ResolveAsync("App/a.cs, App/Sub", "path", ToolPathKind.ScopeList, true, _solutionDir, default, NoProjects);

            Assert.That(result.Error, Is.Null);
            Assert.That(result.Scope.Files, Is.EqualTo(new[] { file }).AsCollection.IgnoreCase);
            Assert.That(result.Scope.Directories, Is.EqualTo(new[] { folder }).AsCollection.IgnoreCase);
            Assert.That(result.Scope.Kind, Is.EqualTo(LMLocal.Infrastructure.Tooling.BuiltInVs.Common.FileListing.SearchScopeKind.Folder));
        }

        // ---- drive root ---------------------------------------------------------------------------

        [TestCase(".")]
        [TestCase("./")]
        public async Task Resolve_DriveRoot_KeepsItsSeparator(string path)
        {
            string driveRoot = Path.GetPathRoot(Path.GetTempPath());

            var folder = await _resolver.ResolveAsync(path, "directory_path", ToolPathKind.Folder, true, driveRoot);
            var scope = await _resolver.ResolveAsync(path, "path", ToolPathKind.Scope, true, driveRoot, default, NoProjects);

            Assert.That(folder.AbsolutePath, Is.EqualTo(driveRoot), folder.Error);
            Assert.That(folder.RelativePath, Is.EqualTo("."));
            Assert.That(scope.AbsolutePath, Is.EqualTo(driveRoot), scope.Error);
            Assert.That(scope.Scope.Directories, Is.EqualTo(new[] { driveRoot }));
        }

        [Test]
        public async Task Resolve_ProjectInTheDriveRoot_KeepsItsSeparator()
        {
            string driveRoot = Path.GetPathRoot(Path.GetTempPath());
            string project = "Project" + Guid.NewGuid().ToString("N");

            var scope = await _resolver.ResolveAsync(
                project, "path", ToolPathKind.Scope, true, driveRoot, default, Projects(new Dictionary<string, string> { { project, driveRoot } }));

            Assert.That(scope.Scope?.Directories, Is.EqualTo(new[] { driveRoot }), scope.Error);
        }
    }
}
