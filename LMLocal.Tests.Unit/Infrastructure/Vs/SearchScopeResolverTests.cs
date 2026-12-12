using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using LMLocal.Infrastructure.Persistence;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.FileListing;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Vs
{
    [TestFixture]
    public class SearchScopeResolverTests
    {
        private string _root;
        private string _solutionDir;
        private SearchScopeResolver _resolver;

        [SetUp]
        public void SetUp()
        {
            _root = Path.Combine(Path.GetTempPath(), "SearchScopeResolverTests", Guid.NewGuid().ToString());
            _solutionDir = Path.Combine(_root, "Solution");
            Directory.CreateDirectory(_solutionDir);
            _resolver = new SearchScopeResolver(new PathResolver(), new DefaultFileSystem());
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

        // ---- EnumerateFolderFilesAsync ------------------------------------------------------------

        [Test]
        public async Task Enumerate_SkipsGeneratedFoldersAndBinaries()
        {
            Create(@"App\a.cs");
            Create(@"App\Sub\b.md");
            Create(@"App\bin\Debug\c.cs");
            Create(@"App\obj\d.cs");
            Create(@"App\node_modules\pkg\e.js");
            Create(@"App\logo.png");
            Create(@"App\lib.dll");

            var files = await _resolver.EnumerateFolderFilesAsync(new[] { Path.Combine(_solutionDir, "App") }, null, 0);
            var names = files.Select(Path.GetFileName).OrderBy(n => n).ToList();

            Assert.That(names, Is.EqualTo(new[] { "a.cs", "b.md" }));
        }

        [Test]
        public async Task Enumerate_ExtensionFilter_KeepsOnlyThoseExtensions()
        {
            Create(@"App\a.cs");
            Create(@"App\Sub\b.md");
            Create(@"App\Sub\c.CS");

            var files = await _resolver.EnumerateFolderFilesAsync(new[] { Path.Combine(_solutionDir, "App") }, "cs", 0);
            var names = files.Select(Path.GetFileName).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();

            Assert.That(names, Is.EqualTo(new[] { "a.cs", "c.CS" }));
        }

        [TestCase("*")]
        [TestCase("*.*")]
        [TestCase(".*")]
        [TestCase(" * ")]
        [TestCase(".cs,*")]
        public async Task Enumerate_WildcardExtensionFilter_MeansNoFilter(string filter)
        {
            // A model passes extension_filter "*"; taken literally it matched no file and the search reported zero matches.
            Create(@"App\a.cs");
            Create(@"App\Sub\b.md");

            var files = await _resolver.EnumerateFolderFilesAsync(new[] { Path.Combine(_solutionDir, "App") }, filter, 0);
            var names = files.Select(Path.GetFileName).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();

            Assert.That(names, Is.EqualTo(new[] { "a.cs", "b.md" }));
        }

        [Test]
        public async Task Enumerate_GlobExtensionFilter_IsReadAsTheExtension()
        {
            Create(@"App\a.cs");
            Create(@"App\Sub\b.md");

            var files = await _resolver.EnumerateFolderFilesAsync(new[] { Path.Combine(_solutionDir, "App") }, "*.cs", 0);

            Assert.That(files.Select(Path.GetFileName), Is.EqualTo(new[] { "a.cs" }));
        }

        [Test]
        public async Task Enumerate_StopsAtLimit()
        {
            for (int i = 0; i < 10; i++)
                Create($@"App\Sub{i % 3}\f{i}.cs");

            var files = await _resolver.EnumerateFolderFilesAsync(new[] { Path.Combine(_solutionDir, "App") }, null, 4);

            Assert.That(files.Count, Is.EqualTo(4));
        }

        [Test]
        public async Task Enumerate_OverlappingFolders_ReturnsEachFileOnce()
        {
            Create(@"App\a.cs");
            Create(@"App\Inner\b.cs");

            var files = await _resolver.EnumerateFolderFilesAsync(
                new[] { Path.Combine(_solutionDir, "App"), Path.Combine(_solutionDir, "App", "Inner") }, null, 0);

            Assert.That(files.Count, Is.EqualTo(2));
        }
    }
}
