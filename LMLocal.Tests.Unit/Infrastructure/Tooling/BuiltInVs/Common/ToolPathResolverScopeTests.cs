using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using LMLocal.Infrastructure.Persistence;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.FileListing;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Tooling.BuiltInVs.Common
{
    /// <summary>
    /// One <c>path</c> value of <c>search_file_content</c> or <c>file_path</c> of <c>get_symbol_info</c> resolved as a scope.
    /// </summary>
    [TestFixture]
    public class ToolPathResolverScopeTests
    {
        private string _root;
        private string _solutionDir;
        private ToolPathResolver _resolver;

        [SetUp]
        public void SetUp()
        {
            _root = Path.Combine(Path.GetTempPath(), "ToolPathResolverScopeTests", Guid.NewGuid().ToString());
            _solutionDir = Path.Combine(_root, "Solution");
            Directory.CreateDirectory(_solutionDir);
            _resolver = new ToolPathResolver(new PathResolver(), new DefaultFileSystem());
        }

        [TearDown]
        public void TearDown()
        {
            try { if (Directory.Exists(_root)) Directory.Delete(_root, true); } catch { }
        }

        private string Create(string relativePath, string content = "x")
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

        private static Func<string, Task<IReadOnlyList<string>>> Projects(Dictionary<string, string> byName)
        {
            return name => Task.FromResult<IReadOnlyList<string>>(
                byName.TryGetValue(name, out string dir) ? new[] { dir } : new string[0]);
        }

        private static Func<string, Task<IReadOnlyList<string>>> NoProjects => Projects(new Dictionary<string, string>());

        private async Task<(SearchScope Scope, string Error)> ResolveAsync(string path, Func<string, Task<IReadOnlyList<string>>> projects)
        {
            var result = await _resolver.ResolveAsync(path, "path", ToolPathKind.ScopeList, true, _solutionDir, default, projects);
            return (result.Scope, result.Error);
        }

        [TestCase(@"App\Chat\Compactor.cs")]
        [TestCase("App/Chat/Compactor.cs")]
        [TestCase(@"App\\Chat\\Compactor.cs")]
        [TestCase(@" App\Chat\Compactor.cs ")]
        public async Task Resolve_ExistingFile_IsFileScope(string path)
        {
            string file = Create(@"App\Chat\Compactor.cs");

            var (scope, error) = await ResolveAsync(path, NoProjects);

            Assert.That(error, Is.Null);
            Assert.That(scope.Kind, Is.EqualTo(SearchScopeKind.File));
            Assert.That(scope.FilePath, Is.EqualTo(file).IgnoreCase);
        }

        [Test]
        public async Task Resolve_AbsoluteFile_IsFileScope()
        {
            string file = Create(@"App\Compactor.cs");

            var (scope, error) = await ResolveAsync(file, NoProjects);

            Assert.That(error, Is.Null);
            Assert.That(scope.Kind, Is.EqualTo(SearchScopeKind.File));
        }

        [TestCase(@"App\Chat")]
        [TestCase(@"App\Chat\")]
        [TestCase("App/Chat")]
        [TestCase(@"App\\Chat")]
        public async Task Resolve_ExistingFolder_IsFolderScope(string path)
        {
            Create(@"App\Chat\Compactor.cs");

            var (scope, error) = await ResolveAsync(path, NoProjects);

            Assert.That(error, Is.Null);
            Assert.That(scope.Kind, Is.EqualTo(SearchScopeKind.Folder));
            Assert.That(scope.Directories, Is.EqualTo(new[] { Path.Combine(_solutionDir, "App", "Chat") }).AsCollection.IgnoreCase);
        }

        [Test]
        public async Task Resolve_SolutionRoot_IsFolderScope()
        {
            var (scope, error) = await ResolveAsync(".", NoProjects);

            Assert.That(error, Is.Null);
            Assert.That(scope.Kind, Is.EqualTo(SearchScopeKind.Folder));
        }

        [Test]
        public async Task Resolve_ProjectName_IsProjectFolder()
        {
            Create(@"src\Deep\My.Project\Class1.cs");
            string projectDir = Path.Combine(_solutionDir, "src", "Deep", "My.Project");

            var (scope, error) = await ResolveAsync("My.Project", Projects(new Dictionary<string, string> { ["My.Project"] = projectDir }));

            Assert.That(error, Is.Null);
            Assert.That(scope.Kind, Is.EqualTo(SearchScopeKind.Folder));
            Assert.That(scope.Directories, Is.EqualTo(new[] { projectDir }).AsCollection);
        }

        [TestCase("Tests")]
        [TestCase(@"App\Missing")]
        [TestCase(@"App\*.cs")]
        public async Task Resolve_NotAPathNorProject_Fails(string path)
        {
            Create(@"App\Chat\Compactor.cs");
            Create(@"My.Tests\t.cs");

            var (scope, error) = await ResolveAsync(path, Projects(new Dictionary<string, string> { ["My.Tests"] = Path.Combine(_solutionDir, "My.Tests") }));

            Assert.That(scope, Is.Null);
            Assert.That(error, Does.StartWith("Path not found"));
            Assert.That(error, Does.Contain("pass its path relative to the solution"));
        }

        [Test]
        public async Task Resolve_NotAPath_NamesTheParameter()
        {
            Create(@"App\Chat\Compactor.cs");

            var result = await _resolver.ResolveAsync("Nowhere", "file_path", ToolPathKind.Scope, true, _solutionDir);

            Assert.That(result.Error, Does.Contain("file_path must be an existing file or folder"));
        }

        [Test]
        public async Task Resolve_BlankScope_NamesTheParameter()
        {
            var result = await _resolver.ResolveAsync(" \"\" ", "file_path", ToolPathKind.Scope, true, _solutionDir);

            Assert.That(result.Error, Is.EqualTo("Parameter 'file_path' is empty."));
        }

        [TestCase("Compactor.cs")]
        [TestCase(@"Chat\Compactor.cs")]
        [TestCase("Other/Compactor.cs")]
        public async Task Resolve_WrongPathOfTheOnlyFile_SearchesItAndSaysSo(string path)
        {
            string file = Create(@"App\Chat\Compactor.cs");

            var (scope, error) = await ResolveAsync(path, NoProjects);

            Assert.That(error, Is.Null);
            Assert.That(scope.Kind, Is.EqualTo(SearchScopeKind.File));
            Assert.That(scope.FilePath, Is.EqualTo(file).IgnoreCase);
            Assert.That(scope.Note, Is.EqualTo(
                $"Path '{path}' does not exist; used 'App\\Chat\\Compactor.cs', the only file with that name in the solution. Cite this path."));
        }

        [Test]
        public async Task Resolve_ExistingFile_HasNoNote()
        {
            Create(@"App\Chat\Compactor.cs");

            var (scope, _) = await ResolveAsync(@"App\Chat\Compactor.cs", NoProjects);

            Assert.That(scope.Note, Is.Null);
        }

        [Test]
        public async Task Resolve_ReplacedPath_KeepsTheKeyOfTheRealFile()
        {
            Create(@"App\Chat\Compactor.cs");

            var (replaced, _) = await ResolveAsync(@"Other\Compactor.cs", NoProjects);
            var (direct, _) = await ResolveAsync(@"App\Chat\Compactor.cs", NoProjects);

            Assert.That(replaced.Key, Is.EqualTo(direct.Key), "the cache must not tell the two calls apart");
        }

        [Test]
        public async Task Resolve_WrongPathOfSeveralFiles_ListsThem()
        {
            Create(@"App\Chat\Compactor.cs");
            Create(@"Lib\Compactor.cs");

            var (scope, error) = await ResolveAsync(@"Other\Compactor.cs", NoProjects);

            Assert.That(scope, Is.Null);
            Assert.That(error, Is.EqualTo(
                "Path not found: 'Other\\Compactor.cs'. Files named 'Compactor.cs' exist at: 'Lib\\Compactor.cs', 'App\\Chat\\Compactor.cs'. Call again with the right one."));
        }

        [Test]
        public async Task Resolve_FileNamedNowhere_IsFileNotFound()
        {
            Create(@"App\Chat\Compactor.cs");

            var (scope, error) = await ResolveAsync("App/Persistence/NoSuchSerializer.cs", NoProjects);

            Assert.That(scope, Is.Null);
            Assert.That(error, Is.EqualTo(
                "File not found: 'App/Persistence/NoSuchSerializer.cs'. No file named 'NoSuchSerializer.cs' exists anywhere in the solution."));
        }

        [Test]
        public async Task Resolve_FolderWithoutFirstSegment_IsReplacedWithNote()
        {
            string folder = CreateFolder(@"LMLocal\Resources\js");

            var (scope, error) = await ResolveAsync("Resources/js", NoProjects);

            Assert.That(error, Is.Null);
            Assert.That(scope.Directories, Is.EqualTo(new[] { folder }).AsCollection.IgnoreCase);
            Assert.That(scope.Note, Is.EqualTo(
                "Path 'Resources/js' does not exist; used 'LMLocal\\Resources\\js', the only folder whose path ends with it in the solution. Cite this path."));
        }

        [Test]
        public async Task Resolve_FolderWithSeveralMatches_ListsThem()
        {
            CreateFolder(@"LMLocal\Core\Models");
            CreateFolder(@"LMLocal.Tests.Unit\Core\Models");

            var (scope, error) = await ResolveAsync("Core/Models", NoProjects);

            Assert.That(scope, Is.Null);
            Assert.That(error, Is.EqualTo(
                "Path not found: 'Core/Models'. Folders whose path ends with it exist at: 'LMLocal\\Core\\Models', 'LMLocal.Tests.Unit\\Core\\Models'. Call again with the right one."));
        }

        [Test]
        public async Task Resolve_DottedFolderWithoutFirstSegment_IsReplaced()
        {
            string folder = CreateFolder(@"App\.config\Sub");

            var (scope, error) = await ResolveAsync(".config/Sub", NoProjects);

            Assert.That(error, Is.Null);
            Assert.That(scope.Directories, Is.EqualTo(new[] { folder }).AsCollection.IgnoreCase);
        }

        [Test]
        public async Task Resolve_FolderOutsideSolution_Fails()
        {
            string outside = Path.Combine(_root, "Outside");
            Directory.CreateDirectory(outside);

            var (scope, error) = await ResolveAsync(outside, NoProjects);

            Assert.That(scope, Is.Null);
            Assert.That(error, Does.Contain("outside the solution directory"));
        }

        [Test]
        public async Task Resolve_RelativeEscapeOutsideSolution_Fails()
        {
            string outsideFile = Path.Combine(_root, "secret.txt");
            File.WriteAllText(outsideFile, "x");

            var (scope, error) = await ResolveAsync(@"..\secret.txt", NoProjects);

            Assert.That(scope, Is.Null);
            Assert.That(error, Does.Contain("outside the solution directory"));
        }

        [Test]
        public async Task Resolve_MissingPathOutsideSolution_IsNotReplacedByNamesake()
        {
            Create(@"App\Compactor.cs");
            string outside = Path.Combine(_root, "Elsewhere", "Compactor.cs");

            var result = await _resolver.ResolveAsync(outside, "file_path", ToolPathKind.Scope, true, _solutionDir);

            Assert.That(result.Success, Is.False);
            Assert.That(result.Error, Is.EqualTo(
                $"Path '{outside}' is outside the solution directory '{_solutionDir}' (resolves to '{outside}')."));
        }

        [Test]
        public async Task Resolve_ProjectOutsideSolution_IsIgnored()
        {
            string outside = Path.Combine(_root, "External");
            Directory.CreateDirectory(outside);

            var (scope, error) = await ResolveAsync("External", Projects(new Dictionary<string, string> { ["External"] = outside }));

            Assert.That(scope, Is.Null);
            Assert.That(error, Does.StartWith("Path not found"));
        }

        [Test]
        public async Task Resolve_SameScope_HasSameKey()
        {
            Create(@"App\Chat\Compactor.cs");

            var (a, _) = await ResolveAsync(@"App\Chat", NoProjects);
            var (b, _) = await ResolveAsync("app/chat/", NoProjects);
            var (c, _) = await ResolveAsync(@"App\Chat\Compactor.cs", NoProjects);

            Assert.That(b.Key, Is.EqualTo(a.Key));
            Assert.That(c.Key, Is.Not.EqualTo(a.Key));
        }

        [Test]
        public async Task Resolve_PlacesInAnyOrder_KeepOneOrder()
        {
            string app = CreateFolder("App");
            string lib = CreateFolder("Lib");
            string a = Create(@"Zed\a.cs");
            string b = Create(@"Alpha\b.cs");

            var (first, _) = await ResolveAsync(@"Lib, Zed\a.cs, App, Alpha\b.cs", NoProjects);
            var (second, _) = await ResolveAsync(@"Alpha\b.cs; App; Zed\a.cs; Lib", NoProjects);

            Assert.That(first.Directories, Is.EqualTo(new[] { app, lib }).AsCollection.IgnoreCase);
            Assert.That(first.Files, Is.EqualTo(new[] { b, a }).AsCollection.IgnoreCase);
            Assert.That(second.Directories, Is.EqualTo(first.Directories).AsCollection);
            Assert.That(second.Files, Is.EqualTo(first.Files).AsCollection);
        }

        [TestCase("App, Lib")]
        [TestCase("App OR Lib")]
        public async Task Resolve_ArrayItemWithSeparator_IsOnePlace(string item)
        {
            CreateFolder("App");
            CreateFolder("Lib");

            var (scope, error) = await ResolveValueAsync(new JArray(item));

            Assert.That(scope, Is.Null);
            Assert.That(error, Does.StartWith($"Path not found: '{item}'."));
        }

        [Test]
        public async Task Resolve_ProjectNameWithSeparator_IsNotSplit()
        {
            string projectDir = CreateFolder(@"src\CoreTools");
            CreateFolder("Core");

            var (scope, error) = await ResolveAsync("Core; Tools", Projects(new Dictionary<string, string> { ["Core; Tools"] = projectDir }));

            Assert.That(error, Is.Null);
            Assert.That(scope.Directories, Is.EqualTo(new[] { projectDir }).AsCollection.IgnoreCase);
        }

        [TestCase("App, Lib")]
        [TestCase(@"App\a.cs; Lib")]
        public async Task Resolve_ListOfExistingPlaces_DoesNotLookUpProjects(string value)
        {
            CreateFolder("App");
            CreateFolder("Lib");
            Create(@"App\a.cs");

            var (scope, error) = await ResolveAsync(value, name => throw new InvalidOperationException("project lookup must not run"));

            Assert.That(error, Is.Null);
            Assert.That(scope.Files.Count + scope.Directories.Count, Is.EqualTo(2));
        }

        [Test]
        public async Task Resolve_NumberItem_IsTypeErrorNamingTheItem()
        {
            CreateFolder("App");

            var (scope, error) = await ResolveValueAsync(new JArray("App", 5));

            Assert.That(scope, Is.Null);
            Assert.That(error, Is.EqualTo("Item 2 of 'path' must be a path string, not a number."));
        }

        [Test]
        public async Task Resolve_NestedArrayInSerializedList_IsTypeError()
        {
            CreateFolder("App");

            var (_, error) = await ResolveValueAsync("[\"App\", [\"Lib\"]]");

            Assert.That(error, Is.EqualTo("Item 2 of 'path' must be a path string, not an array."));
        }

        [Test]
        public async Task Resolve_ObjectValue_IsTypeError()
        {
            var (_, error) = await ResolveValueAsync(new JObject { ["folder"] = "App" });

            Assert.That(error, Is.EqualTo("Parameter 'path' must be a path string or an array of path strings, not an object."));
        }

        [TestCase(true, "a boolean")]
        [TestCase(7, "a number")]
        public async Task Resolve_ScalarNotString_IsTypeError(object value, string type)
        {
            var (_, error) = await ResolveValueAsync(value);

            Assert.That(error, Is.EqualTo($"Parameter 'path' must be a path string or an array of path strings, not {type}."));
        }

        private async Task<(SearchScope Scope, string Error)> ResolveValueAsync(object value)
        {
            var result = await _resolver.ResolveAsync(value, "path", ToolPathKind.ScopeList, true, _solutionDir, default, NoProjects);
            return (result.Scope, result.Error);
        }

        [Test]
        public async Task Resolve_FilesAndFoldersInAnyOrder_HaveSameKey()
        {
            Create(@"App\Chat\Compactor.cs");
            Create(@"Lib\b.cs");

            var (a, _) = await ResolveAsync(@"App\Chat\Compactor.cs, Lib", NoProjects);
            var (b, _) = await ResolveAsync(@"Lib; App\Chat\Compactor.cs", NoProjects);

            Assert.That(b.Key, Is.EqualTo(a.Key));
        }
    }
}
