using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using LMLocal.Infrastructure.Persistence;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.FileListing;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Search;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Implementations;
using LMLocal.Tests.Unit.Internal.TestHelpers;
using Moq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Tooling.BuiltInVs.Implementations
{
    /// <summary>
    /// search_file_content with 'path' naming several places: the files and folders are searched together, nothing else is.
    /// </summary>
    [TestFixture]
    public class SearchFileContentScopeTests
    {
        private string _root;
        private string _solutionDir;

        [SetUp]
        public void SetUp()
        {
            _root = Path.Combine(Path.GetTempPath(), "SearchFileContentScopeTests", Guid.NewGuid().ToString());
            _solutionDir = Path.Combine(_root, "Solution");
            Directory.CreateDirectory(_solutionDir);

            Create(@"A\a.cs", "Needle in a");
            Create(@"A\a.md", "Needle in a markdown");
            Create(@"B\b.cs", "Needle in b");
            Create(@"C\c.cs", "Needle in c");
            Create(@"C\c.md", "Needle in c markdown");
        }

        [TearDown]
        public void TearDown()
        {
            try { if (Directory.Exists(_root)) Directory.Delete(_root, true); } catch { }
        }

        [Test]
        public async Task Execute_TwoFoldersInOneString_SearchesBothAndNothingElse()
        {
            var result = await RunAsync(new Dictionary<string, object> { ["text"] = "Needle", ["path"] = "A, B" });

            Assert.That(Files(result), Is.EqualTo(new[] { @"A\a.cs", @"A\a.md", @"B\b.cs" }));
        }

        [Test]
        public async Task Execute_FoldersAsArray_SearchesThemNotTheSolution()
        {
            var result = await RunAsync(new Dictionary<string, object> { ["text"] = "Needle", ["path"] = new JArray("B", "C") });

            Assert.That(Files(result), Is.EqualTo(new[] { @"B\b.cs", @"C\c.cs", @"C\c.md" }));
        }

        [Test]
        public async Task Execute_TwoFilesWithExtensionFilter_ReadsBothAndSaysTheFilterWasIgnored()
        {
            var result = await RunAsync(new Dictionary<string, object>
            {
                ["text"] = "Needle",
                ["path"] = new JArray(@"A\a.md", @"C\c.cs"),
                ["extension_filter"] = ".cs"
            });

            Assert.That(Files(result), Is.EqualTo(new[] { @"A\a.md", @"C\c.cs" }));
            Assert.That(result.Note, Does.Contain("extension_filter was ignored because path is a file."));
        }

        [Test]
        public async Task Execute_FileAndFolderWithExtensionFilter_FiltersOnlyTheFolder()
        {
            var result = await RunAsync(new Dictionary<string, object>
            {
                ["text"] = "Needle",
                ["path"] = @"C\c.md; A",
                ["extension_filter"] = ".cs"
            });

            Assert.That(Files(result), Is.EqualTo(new[] { @"A\a.cs", @"C\c.md" }));
            Assert.That(result.Note ?? string.Empty, Does.Not.Contain("extension_filter was ignored"));
        }

        [Test]
        public async Task Execute_FileInsideListedFolder_IsSearchedOnce()
        {
            var result = await RunAsync(new Dictionary<string, object> { ["text"] = "Needle", ["path"] = @"A\a.cs, A" });

            Assert.That(Files(result), Is.EqualTo(new[] { @"A\a.cs", @"A\a.md" }));
            Assert.That(result.TotalMatches, Is.EqualTo(2));
        }

        private string Create(string relativePath, string content)
        {
            string full = Path.Combine(_solutionDir, relativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(full));
            File.WriteAllText(full, content);
            return full;
        }

        private async Task<SearchResultsResponse> RunAsync(Dictionary<string, object> parameters)
        {
            var workspace = TestWorkspaceContext.ForSolution(_solutionDir);
            var tool = new SearchFileContent(workspace, Mock.Of<LMLocal.Infrastructure.Tooling.BuiltInVs.Common.FileListing.IWorkspaceSourceFactory>(), new PathResolver(), Mock.Of<IVsSolutionFilesScanner>(), new SearchResultCache(), new DefaultFileSystem());

            var result = await tool.ExecuteAsync(parameters);

            Assert.That(result, Is.InstanceOf<SearchResultsResponse>());
            return (SearchResultsResponse)result;
        }

        private static List<string> Files(SearchResultsResponse result)
        {
            Assert.That(result.Success, Is.True, result.ErrorMessage);
            return result.Results.Select(r => r.FilePath).OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList();
        }
    }
}
