using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.Persistence;
using LMLocal.Infrastructure.Tooling;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Search.Knowledge;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Implementations;
using Moq;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Tooling.BuiltInVs.Implementations
{
    /// <summary>
    /// Fallback results of search_solution_knowledge beyond max_results: order, total count and the snippet, heading, line and
    /// matched terms of each returned result, with far more candidates than can reach the response.
    /// </summary>
    [TestFixture]
    public class SearchKnowledgePartialContentTests
    {
        private const string SolutionDir = @"C:\solution";
        private const string DocsDir = @"C:\solution\docs";
        private const string Query = "alpha beta gamma delta";

        private static readonly DateTime DocDate = new DateTime(2024, 3, 1);

        private Mock<IPathResolver> _pathResolverMock;
        private Mock<IFileSystem> _fileSystemMock;
        private SearchKnowledge _tool;

        [SetUp]
        public void SetUp()
        {
            _pathResolverMock = new Mock<IPathResolver>();
            _fileSystemMock = new Mock<IFileSystem>();

            var vsMock = new Mock<IVsDependencies>();
            vsMock.Setup(v => v.IsSolutionOpen).Returns(true);
            vsMock.Setup(v => v.GetSolutionDirectory()).Returns(SolutionDir);

            var settingsMock = new Mock<ISettingsManager>();
            settingsMock.Setup(s => s.Current).Returns(new AppSettings { KnowledgeBasePaths = "./docs" });

            string resolvedDocs = DocsDir;
            _pathResolverMock.Setup(p => p.TryResolveFilePath("./docs", SolutionDir, out resolvedDocs)).Returns(true);

            _fileSystemMock.Setup(f => f.DirectoryExists(DocsDir)).Returns(true);

            _tool = new SearchKnowledge(vsMock.Object, _pathResolverMock.Object, _fileSystemMock.Object, settingsMock.Object, new SearchResultCache());
        }

        [Test]
        public async Task Execute_ManyFallbackCandidates_KeepsOrderCountAndSnippetOfEachResult()
        {
            const int documents = 20;
            var paths = SetupDocuments(documents);

            var response = await Execute(maxResults: 5);

            Assert.That(response.Success, Is.True);
            Assert.That(response.Results.All(r => r.Kind == KnowledgeMatchKind.PartialWords), Is.True);
            Assert.That(response.TotalMatches, Is.EqualTo(KnowledgePartialMatcher.MaxResults));
            Assert.That(response.Results.Select(r => r.FilePath), Is.EqualTo(new[]
            {
                "docs/doc00.md", "docs/doc01.md", "docs/doc02.md", "docs/doc03.md", "docs/doc04.md"
            }));

            for (int i = 0; i < response.Results.Count; i++)
            {
                var result = response.Results[i];
                Assert.That(result.Snippet, Does.Contain("alpha marker" + i.ToString("D2")), "a result must keep the text of its own file");
                Assert.That(result.Heading, Is.EqualTo("Heading"));
                Assert.That(result.LineNumber, Is.EqualTo(3));
                Assert.That(result.MatchedTerms, Is.EqualTo(new[] { "alpha", "beta" }));
            }

            Assert.That(response.Note, Does.Not.Contain("Not found"));
            Assert.That(paths.Length, Is.EqualTo(documents));
        }

        [Test]
        public async Task Execute_FallbackCandidatesAfterAFileNameMatch_KeepTheirOrder()
        {
            var paths = SetupDocuments(3);

            const string exactPath = DocsDir + @"\alpha beta gamma delta.md";
            string exactRelative = "docs/alpha beta gamma delta.md";
            _fileSystemMock.Setup(f => f.GetFileInfo(exactPath)).Returns((10L, DocDate));
            _fileSystemMock.Setup(f => f.ReadAllTextAsync(exactPath, It.IsAny<CancellationToken>()))
                .ReturnsAsync("# Heading\n\nnothing here\n");
            _pathResolverMock.Setup(p => p.TryGetRelativePath(exactPath, SolutionDir, out exactRelative)).Returns(true);

            _fileSystemMock.Setup(f => f.GetFiles(DocsDir, "*.md")).Returns(paths.Concat(new[] { exactPath }).ToArray());

            var response = await Execute(maxResults: 2);

            Assert.That(response.Results.Select(r => r.FilePath), Is.EqualTo(new[]
            {
                "docs/alpha beta gamma delta.md", "docs/doc00.md"
            }));
            Assert.That(response.Results[0].Kind, Is.EqualTo(KnowledgeMatchKind.FilenameExact));
            Assert.That(response.TotalMatches, Is.EqualTo(4));
        }

        private async Task<KnowledgeSearchResponse> Execute(int maxResults)
        {
            var parameters = new Dictionary<string, object>
            {
                ["query"] = Query,
                ["max_results"] = maxResults
            };

            return (KnowledgeSearchResponse)await _tool.ExecuteAsync(parameters, CancellationToken.None);
        }

        /// <summary>Writes documents that reach the fallback: two query words per section, never all of them in one section.</summary>
        private string[] SetupDocuments(int count)
        {
            var paths = new string[count];
            for (int i = 0; i < count; i++)
            {
                string name = "doc" + i.ToString("D2");
                string path = DocsDir + @"\" + name + ".md";
                paths[i] = path;

                string content = "# Heading\n\nalpha marker" + i.ToString("D2") + " beta\n\n# Other\n\ngamma delta\n";
                _fileSystemMock.Setup(f => f.GetFileInfo(path)).Returns((10L, DocDate));
                _fileSystemMock.Setup(f => f.ReadAllTextAsync(path, It.IsAny<CancellationToken>())).ReturnsAsync(content);

                string relative = "docs/" + name + ".md";
                _pathResolverMock.Setup(p => p.TryGetRelativePath(path, SolutionDir, out relative)).Returns(true);
            }

            _fileSystemMock.Setup(f => f.GetFiles(DocsDir, "*.md")).Returns(paths);
            return paths;
        }
    }
}
