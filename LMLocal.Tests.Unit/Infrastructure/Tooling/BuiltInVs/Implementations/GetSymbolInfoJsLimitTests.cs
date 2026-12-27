using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Infrastructure.Persistence;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.FileListing;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Js;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Implementations;
using LMLocal.Tests.Unit.Internal.TestHelpers;
using Moq;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Tooling.BuiltInVs.Implementations
{
    /// <summary>Notes of the scan limits of get_symbol_info_js: a partial search says so, and the note stays with the result set on every page.</summary>
    [TestFixture]
    public class GetSymbolInfoJsLimitTests
    {
        private const string Symbol = "renderChat";

        [Test]
        public void BuildLimitNote_FilesLimit_SaysHowManyFilesWereScanned()
        {
            string note = GetSymbolInfoJs.BuildLimitNote(filesLimitReached: true, folderListingTruncated: false, candidateLimitReached: false);

            Assert.That(note, Does.Contain("only the first 1500 files"));
            Assert.That(note, Does.Contain("file_path"));
        }

        [Test]
        public void BuildLimitNote_CandidateLimit_SaysHowManyFilesWereParsed()
        {
            string note = GetSymbolInfoJs.BuildLimitNote(filesLimitReached: false, folderListingTruncated: false, candidateLimitReached: true);

            Assert.That(note, Does.Contain("only the first 200 files"));
            Assert.That(note, Does.Contain("file_path"));
        }

        [Test]
        public void BuildLimitNote_FolderListingTruncated_KeepsItsOwnNote()
        {
            string note = GetSymbolInfoJs.BuildLimitNote(filesLimitReached: false, folderListingTruncated: true, candidateLimitReached: false);

            Assert.That(note, Does.Contain("open folder listing"));
        }

        [Test]
        public void BuildLimitNote_NoLimit_IsEmpty()
        {
            Assert.That(GetSymbolInfoJs.BuildLimitNote(filesLimitReached: false, folderListingTruncated: false, candidateLimitReached: false), Is.Null);
        }

        [TestCase(200, false)]
        [TestCase(201, true)]
        public async Task ExecuteCore_FilesWithTheSymbol_ReportsTheCandidateLimit(int fileCount, bool expectedLimitReached)
        {
            var files = Enumerable.Range(1, fileCount).Select(i => @"C:\sol\f" + i + ".js").ToList();
            var fileSystem = new Mock<IFileSystem>();
            fileSystem.Setup(f => f.FileExists(It.IsAny<string>())).Returns(true);
            fileSystem.Setup(f => f.ReadAllTextAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(Symbol + "();");
            var tool = new GetSymbolInfoJs(TestWorkspaceContext.ForSolution(@"C:\sol"), new PathResolver(), Mock.Of<IVsSolutionFilesScanner>(), new SearchResultCache(), fileSystem.Object, Mock.Of<IJsConfigResolver>());

            var (response, limitReached) = await tool.ExecuteCoreAsync(Symbol, null, true, @"C:\sol", null, files, false, CancellationToken.None);

            Assert.That(response.Success, Is.True, response.ErrorMessage);
            Assert.That(response.References.Select(r => r.FilePath).Distinct().Count(), Is.EqualTo(200));
            Assert.That(limitReached, Is.EqualTo(expectedLimitReached));
        }

        [Test]
        public async Task NextPage_OfALimitedSearch_CarriesTheNoteOfTheResultSet()
        {
            var cache = new SearchResultCache();
            var tool = new GetSymbolInfoJs(TestWorkspaceContext.ForSolution(@"C:\sol"), Mock.Of<IPathResolver>(), Mock.Of<IVsSolutionFilesScanner>(), cache, Mock.Of<IFileSystem>(), Mock.Of<IJsConfigResolver>());

            string note = GetSymbolInfoJs.BuildLimitNote(filesLimitReached: true, folderListingTruncated: false, candidateLimitReached: false);
            string key = "js:" + Symbol;
            cache.Set(key, cache.Version, new CachedToolResults<GetSymbolInfoJs.JsSymbolInfoResponse>
            {
                AllResults = new List<GetSymbolInfoJs.JsSymbolInfoResponse>
                {
                    new GetSymbolInfoJs.JsSymbolInfoResponse
                    {
                        Success = true,
                        SymbolName = Symbol,
                        Definitions = new List<GetSymbolInfoJs.JsDefinitionItem>(),
                        References = Enumerable.Range(1, 3)
                            .Select(i => new GetSymbolInfoJs.JsReferenceItem { FilePath = "use.js", LineNumber = i, LineText = "x" })
                            .ToList()
                    }
                },
                ItemsScanned = 1,
                Note = note,
                Subject = Symbol
            });
            string id = cache.GetId(key, cache.Version);

            var page = (GetSymbolInfoJs.JsSymbolInfoResponse)await tool.ExecuteAsync(
                new Dictionary<string, object> { ["page_token"] = id + ":2", ["max_references"] = 2 });

            Assert.That(page.Success, Is.True, page.ErrorMessage);
            Assert.That(page.References.Select(r => r.LineNumber), Is.EqualTo(new[] { 3 }));
            Assert.That(page.Warning, Is.EqualTo(note), "the note of the partial search belongs to the result set, not to the first page");
        }
    }
}
