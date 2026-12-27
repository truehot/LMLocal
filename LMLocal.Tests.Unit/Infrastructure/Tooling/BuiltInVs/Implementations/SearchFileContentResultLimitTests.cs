using LMLocal.Infrastructure.VisualStudio;
using System.Collections.Generic;
using System.Linq;
using LMLocal.Infrastructure.Persistence;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.FileListing;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Search;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Search.FileContent;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Implementations;
using LMLocal.Tests.Unit.Internal.TestHelpers;
using Moq;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Tooling.BuiltInVs.Implementations
{
    /// <summary>
    /// The result-file cap of search_file_content: the scan may cover more files than the response lists.
    /// </summary>
    [TestFixture]
    public class SearchFileContentResultLimitTests
    {
        [Test]
        public void TrimResultFiles_RankedList_KeepsTheBestFiles()
        {
            var results = Files(SearchFileContent.MaxResultFiles + 100, ranked: true);

            string note = SearchFileContent.TrimResultFiles(results);

            Assert.That(results.Count, Is.EqualTo(SearchFileContent.MaxResultFiles));
            Assert.That(results.First().Score, Is.EqualTo(SearchFileContent.MaxResultFiles + 100), "The ranked order must survive the cut.");
            Assert.That(results.Last().Score, Is.EqualTo(101));
            Assert.That(note, Is.Not.Null);
        }

        [Test]
        public void TrimResultFiles_UnrankedList_KeepsTheFirstFiles()
        {
            var results = Files(SearchFileContent.MaxResultFiles + 100, ranked: false);

            SearchFileContent.TrimResultFiles(results);

            Assert.That(results.Count, Is.EqualTo(SearchFileContent.MaxResultFiles));
            Assert.That(results.First().FilePath, Is.EqualTo("f0000.cs"));
            Assert.That(results.Last().FilePath, Is.EqualTo("f1499.cs"));
        }

        [Test]
        public void TrimResultFiles_AtTheLimit_ReturnsNoNoteAndKeepsEverything()
        {
            var results = Files(SearchFileContent.MaxResultFiles, ranked: true);

            Assert.That(SearchFileContent.TrimResultFiles(results), Is.Null);
            Assert.That(results.Count, Is.EqualTo(SearchFileContent.MaxResultFiles));
        }

        [Test]
        public void TrimResultFiles_Note_SaysHowManyFilesMatched()
        {
            var results = Files(1600, ranked: false);

            string note = SearchFileContent.TrimResultFiles(results);

            Assert.That(note, Is.EqualTo("The result list was limited: 1600 files matched and only the first 1500 are listed. Narrow the search with extension_filter and/or path to see the rest."));
        }

        [Test]
        public void GroupByText_SeesOnlyTheKeptFiles()
        {
            var results = Files(SearchFileContent.MaxResultFiles + 100, ranked: false);
            foreach (var result in results)
                result.Matches[0].LineText = result.FilePath + " hit";

            SearchFileContent.TrimResultFiles(results);
            var groups = SearchResultGrouper.GroupByText(results);

            Assert.That(SearchResultGrouper.CountDistinctFiles(groups), Is.EqualTo(SearchFileContent.MaxResultFiles));
            Assert.That(groups.Any(g => g.Files.Any(f => f.FilePath == "f1599.cs")), Is.False, "Files past the cap must not reach the grouping.");
        }

        [Test]
        public void Description_MentionsBothTheScanLimitAndTheResultLimit()
        {
            var vs = new Mock<IVsDependencies>();
            var tool = new SearchFileContent(TestWorkspaceContext.ForSolution(@"C:\sol"), Mock.Of<LMLocal.Infrastructure.Tooling.BuiltInVs.Common.FileListing.IWorkspaceSourceFactory>(), Mock.Of<IPathResolver>(), Mock.Of<IVsSolutionFilesScanner>(), Mock.Of<ISearchResultCache>(), Mock.Of<IFileSystem>());

            string description = tool.GetToolInfo().Description;

            Assert.That(description, Does.Contain("at most 4000 files").And.Contain("at most 1500 files"));
        }

        /// <summary>Matched files in scan order: ranked ones carry a descending score, unranked ones the score of a search without ranking.</summary>
        private static List<SearchResult> Files(int count, bool ranked)
        {
            return Enumerable.Range(0, count)
                .Select(i => new SearchResult
                {
                    FilePath = $"f{i:D4}.cs",
                    Score = ranked ? count - i : 0,
                    MatchCount = 1,
                    Matches = new List<SearchMatch> { new SearchMatch { LineNumber = 1, LineText = "hit" } }
                })
                .ToList();
        }
    }
}
