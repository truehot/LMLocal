using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Search;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Search.FileContent;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Implementations;
using LMLocal.Tests.Unit.Infrastructure;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Tooling.BuiltInVs.Implementations
{
    [TestFixture]
    public class SearchFileContentContextTests
    {
        private const string SolutionDir = @"C:\sol";
        private const string FilePath = @"C:\sol\A.cs";

        private static async Task<InMemoryFileSystem> FileSystemWith(string path, params string[] lines)
        {
            var fs = new InMemoryFileSystem();
            await fs.WriteAllBytesAsync(path, Encoding.UTF8.GetBytes(string.Join("\n", lines)));
            return fs;
        }

        /// <summary>Lines "lineN", with "Hit N" on <paramref name="hitLines"/>.</summary>
        private static string[] Lines(int count, params int[] hitLines)
        {
            var hits = new HashSet<int>(hitLines);
            return Enumerable.Range(1, count).Select(i => (hits.Contains(i) ? "Hit " : "line") + i).ToArray();
        }

        private static async Task<SearchResult> ScanAsync(InMemoryFileSystem fs, string term, int contextLines)
        {
            var results = await ContentTermScanner.ScanAsync(
                fs,
                new[] { FilePath },
                new[] { term },
                needRanking: true,
                toRelativePath: p => p.Substring(SolutionDir.Length + 1),
                CancellationToken.None,
                contextLines);
            return results[0].Results.Single();
        }

        [TestCase(null, 0)]
        [TestCase(-3, 0)]
        [TestCase(0, 0)]
        [TestCase(2, 2)]
        [TestCase(9, 5)]
        public void Parse_ContextLines_IsClampedToTheAllowedRange(int? given, int expected)
        {
            var parameters = new Dictionary<string, object> { ["text"] = "x" };
            if (given.HasValue)
                parameters["context_lines"] = given.Value;

            var request = SearchFileContent.ExtractAndValidateParameters(parameters);

            Assert.That(request.Error, Is.Null);
            Assert.That(request.ContextLines, Is.EqualTo(expected));
        }

        [Test]
        public void Parse_ContextLinesAboveZero_ForcesFileGrouping()
        {
            var request = SearchFileContent.ExtractAndValidateParameters(new Dictionary<string, object>
            {
                ["text"] = "x",
                ["group_by"] = "text",
                ["context_lines"] = 2
            });

            Assert.That(request.Grouping, Is.EqualTo(SearchGrouping.File));
            Assert.That(request.ContextLines, Is.EqualTo(2));
        }

        [Test]
        public void Parse_TextGroupingWithoutContext_StaysTextGrouping()
        {
            var request = SearchFileContent.ExtractAndValidateParameters(new Dictionary<string, object>
            {
                ["text"] = "x",
                ["group_by"] = "text"
            });

            Assert.That(request.Grouping, Is.EqualTo(SearchGrouping.Text));
            Assert.That(request.ContextLines, Is.EqualTo(0));
        }

        [Test]
        public void BuildCacheKey_IsSeparatePerContextWindow()
        {
            string noContext = SearchFileContent.BuildCacheKey("x", null, null, SearchGrouping.File);
            string two = SearchFileContent.BuildCacheKey("x", null, null, SearchGrouping.File, 2);
            string three = SearchFileContent.BuildCacheKey("x", null, null, SearchGrouping.File, 3);

            Assert.That(two, Is.Not.EqualTo(noContext));
            Assert.That(two, Is.Not.EqualTo(three));
            Assert.That(SearchFileContent.BuildCacheKey("x", null, null, SearchGrouping.File, 0), Is.EqualTo(noContext));
        }

        [Test]
        public async Task Scan_WithoutContext_ReturnsMatchesAndNoHunks()
        {
            var fs = await FileSystemWith(FilePath, Lines(20, 10));

            var file = await ScanAsync(fs, "Hit", contextLines: 0);

            Assert.That(file.Hunks, Is.Null);
            Assert.That(file.Matches.Select(m => m.LineNumber), Is.EqualTo(new[] { 10 }));
            Assert.That(file.AbsolutePath, Is.EqualTo(FilePath));
            Assert.That(JObject.FromObject(file).Property("hunks"), Is.Null);
        }

        [Test]
        public async Task Scan_ContextLines_ReturnsTheWindowAroundTheMatch()
        {
            var fs = await FileSystemWith(FilePath, Lines(20, 10));

            var file = await ScanAsync(fs, "Hit", contextLines: 2);

            Assert.That(file.Hunks, Has.Count.EqualTo(1));
            var hunk = file.Hunks[0];
            Assert.That(hunk.StartLine, Is.EqualTo(8));
            Assert.That(hunk.EndLine, Is.EqualTo(12));
            Assert.That(hunk.MatchLines, Is.EqualTo(new[] { 10 }));
            Assert.That(hunk.Lines.Select(l => (int)l[0]), Is.EqualTo(Enumerable.Range(8, 5)));
            Assert.That(hunk.Lines[0][1], Is.EqualTo("line8"));
            Assert.That(hunk.Lines[2][1], Is.EqualTo("Hit 10"));
            Assert.That(file.Matches.Select(m => m.LineNumber), Is.EqualTo(new[] { 10 }), "matches stay on the result for paging");
        }

        [Test]
        public async Task Scan_ContextLines_MergesCloseMatchWindowsIntoOneHunk()
        {
            var fs = await FileSystemWith(FilePath, Lines(20, 10, 16));

            var file = await ScanAsync(fs, "Hit", contextLines: 2);

            Assert.That(file.Hunks, Has.Count.EqualTo(1));
            var hunk = file.Hunks[0];
            Assert.That(hunk.StartLine, Is.EqualTo(8));
            Assert.That(hunk.EndLine, Is.EqualTo(18));
            Assert.That(hunk.MatchLines, Is.EqualTo(new[] { 10, 16 }));
            Assert.That(hunk.Lines.Select(l => (int)l[0]), Is.EqualTo(Enumerable.Range(8, 11)));
        }

        [Test]
        public async Task Scan_ContextLines_SplitsWindowsWithAWiderGap()
        {
            var fs = await FileSystemWith(FilePath, Lines(25, 10, 18));

            var file = await ScanAsync(fs, "Hit", contextLines: 2);

            Assert.That(file.Hunks, Has.Count.EqualTo(2));
            Assert.That(file.Hunks[0].StartLine, Is.EqualTo(8));
            Assert.That(file.Hunks[0].EndLine, Is.EqualTo(12));
            Assert.That(file.Hunks[0].MatchLines, Is.EqualTo(new[] { 10 }));
            Assert.That(file.Hunks[1].StartLine, Is.EqualTo(16));
            Assert.That(file.Hunks[1].EndLine, Is.EqualTo(20));
            Assert.That(file.Hunks[1].MatchLines, Is.EqualTo(new[] { 18 }));
        }

        [Test]
        public async Task Scan_ContextLines_ClampsHunksToFileBoundaries()
        {
            var firstFs = await FileSystemWith(FilePath, Lines(5, 1));
            var first = await ScanAsync(firstFs, "Hit", contextLines: 2);
            Assert.That(first.Hunks.Single().StartLine, Is.EqualTo(1));
            Assert.That(first.Hunks.Single().EndLine, Is.EqualTo(3));

            var lastFs = await FileSystemWith(FilePath, Lines(5, 5));
            var last = await ScanAsync(lastFs, "Hit", contextLines: 2);
            Assert.That(last.Hunks.Single().StartLine, Is.EqualTo(3));
            Assert.That(last.Hunks.Single().EndLine, Is.EqualTo(5));
        }

        [Test]
        public void FilePage_WithHunks_DropsMatchesAndSerializesLinesAsPairs()
        {
            var file = new SearchResult
            {
                FilePath = "A.cs",
                TotalLines = 30,
                MatchCount = 1,
                Matches = new List<SearchMatch> { new SearchMatch { LineNumber = 10, LineText = "line10" } },
                Hunks = new List<SearchHunk>
                {
                    new SearchHunk
                    {
                        StartLine = 9,
                        EndLine = 11,
                        MatchLines = new List<int> { 10 },
                        Lines = new List<object[]>
                        {
                            new object[] { 9, "line9" },
                            new object[] { 10, "line10" },
                            new object[] { 11, "line11" }
                        }
                    }
                }
            };

            var page = SearchFileContent.BuildFilePageResponse(new[] { file }, 0, 25, null);

            Assert.That(page.Results.Single().Matches, Is.Null);
            Assert.That(page.Results.Single().Hunks, Has.Count.EqualTo(1));
            Assert.That(file.Matches, Has.Count.EqualTo(1), "the cached result is not changed");

            var json = JObject.FromObject(page);
            Assert.That(json["results"][0].Value<JObject>().Property("matches"), Is.Null);
            Assert.That((int)json["results"][0]["hunks"][0]["start_line"], Is.EqualTo(9));
            Assert.That((int)json["results"][0]["hunks"][0]["end_line"], Is.EqualTo(11));
            Assert.That((int)json["results"][0]["hunks"][0]["lines"][0][0], Is.EqualTo(9));
            Assert.That((string)json["results"][0]["hunks"][0]["lines"][0][1], Is.EqualTo("line9"));
        }

        [Test]
        public void FilePage_SplitFileKeepsOnlyTheHunksWithMatchesOfThePage()
        {
            var file = new SearchResult
            {
                FilePath = "A.cs",
                MatchCount = 30,
                Matches = Enumerable.Range(1, 30).Select(l => new SearchMatch { LineNumber = l, LineText = "hit" + l }).ToList(),
                Hunks = new List<SearchHunk>
                {
                    new SearchHunk { StartLine = 1, EndLine = 2, MatchLines = new List<int> { 2 }, Lines = new List<object[]> { new object[] { 2, "hit2" } } },
                    new SearchHunk { StartLine = 30, EndLine = 30, MatchLines = new List<int> { 30 }, Lines = new List<object[]> { new object[] { 30, "hit30" } } }
                }
            };

            var page = SearchFileContent.BuildFilePageResponse(new[] { file }, 0, 25, null);

            Assert.That(page.Results.Single().MatchCount, Is.EqualTo(25));
            Assert.That(page.Results.Single().Hunks.Select(h => h.StartLine), Is.EqualTo(new[] { 1 }));
            Assert.That(file.Hunks, Has.Count.EqualTo(2), "the cached result keeps all hunks");
        }

        [Test]
        public async Task FilePage_HunkSplitBetweenPages_IsCutToTheMatchesOfEachPage()
        {
            int[] hits = Enumerable.Range(0, 10).Select(i => 5 + i * 3).ToArray();
            var fs = await FileSystemWith(FilePath, Lines(40, hits));
            var file = await ScanAsync(fs, "Hit", contextLines: 2);
            Assert.That(file.Hunks.Single().EndLine, Is.EqualTo(34));

            var expected = new[] { (start: 3, end: 16), (start: 15, end: 28), (start: 27, end: 34) };
            for (int page = 0; page < expected.Length; page++)
            {
                var response = SearchFileContent.BuildFilePageResponse(new[] { file }, page * 4, 4, null);
                var hunk = response.Results.Single().Hunks.Single();

                Assert.That(hunk.StartLine, Is.EqualTo(expected[page].start));
                Assert.That(hunk.EndLine, Is.EqualTo(expected[page].end));
                Assert.That(hunk.MatchLines, Is.EqualTo(hits.Skip(page * 4).Take(4)));
                Assert.That(hunk.MatchLines, Has.Count.EqualTo(response.Results.Single().MatchCount));
                Assert.That(hunk.Lines.Select(l => (int)l[0]), Is.EqualTo(Enumerable.Range(hunk.StartLine, hunk.EndLine - hunk.StartLine + 1)));
            }

            Assert.That(file.Hunks.Single().Lines, Has.Count.EqualTo(32), "the cached hunk is not changed");
            Assert.That(file.Hunks.Single().MatchLines, Has.Count.EqualTo(10), "the cached hunk is not changed");
        }
    }
}
