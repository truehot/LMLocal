using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using LMLocal.Infrastructure.Persistence;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Search;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Implementations;
using Moq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Tooling.BuiltInVs.Implementations
{
    /// <summary>
    /// get_symbol_info sends the model its references by file, each line once, without text: copying 98 full entries made
    /// the model drop and mangle lines (A1.29). The object keeps the full entries for marker expansion.
    /// </summary>
    [TestFixture]
    public class GetSymbolInfoReferenceGroupsTests
    {
        private const string A = @"LMLocal\A.cs";
        private const string B = @"LMLocal.Tests.Unit\B.cs";

        private static GetSymbolInfo.ReferenceItem Ref(string file, int line) =>
            new GetSymbolInfo.ReferenceItem { FilePath = file, LineNumber = line, LineText = "text " + line, SymbolFullName = "X.M", SymbolKind = "Method" };

        [Test]
        public void GroupByFile_KeepsTheOrderOfFirstAppearanceAndListsALineOnce()
        {
            var groups = GetSymbolInfo.GroupByFile(new[] { Ref(B, 20), Ref(A, 141), Ref(A, 141), Ref(B, 5), Ref(A, 158) });

            Assert.That(groups.Select(g => g.FilePath), Is.EqualTo(new[] { B, A }));
            Assert.That(groups[0].Lines, Is.EqualTo(new[] { 20, 5 }));
            Assert.That(groups[1].Lines, Is.EqualTo(new[] { 141, 158 }));
        }

        [Test]
        public void GroupByFile_NullOrEmpty_GivesNoGroups()
        {
            Assert.That(GetSymbolInfo.GroupByFile(null), Is.Empty);
            Assert.That(GetSymbolInfo.GroupByFile(new GetSymbolInfo.ReferenceItem[] { null, new GetSymbolInfo.ReferenceItem { LineNumber = 3 } }), Is.Empty);
        }

        [Test]
        public void Json_References_AreGroupsWithoutText()
        {
            var response = new GetSymbolInfo.SymbolInfoResponse
            {
                Success = true,
                SymbolName = "M",
                Definitions = new List<GetSymbolInfo.DefinitionItem>(),
                References = new List<GetSymbolInfo.ReferenceItem> { Ref(A, 141), Ref(A, 141), Ref(B, 20) },
                TotalReferences = 3
            };

            var json = JObject.Parse(JsonConvert.SerializeObject(response));

            Assert.That(json["references"].ToString(Formatting.None),
                Is.EqualTo("[{\"file_path\":\"LMLocal\\\\A.cs\",\"lines\":[141]},{\"file_path\":\"LMLocal.Tests.Unit\\\\B.cs\",\"lines\":[20]}]"));
            Assert.That(json.ToString(Formatting.None), Does.Not.Contain("text 141").And.Not.Contain("symbol_kind"));
            Assert.That((int)json["total_references"], Is.EqualTo(3));
        }

        [Test]
        public async Task Page_GroupsOnlyItsOwnReferences_AndTheObjectKeepsTheText()
        {
            var cache = new SearchResultCache();
            var tool = new GetSymbolInfo(Mock.Of<IPathResolver>(), cache, Mock.Of<IFileSystem>());
            var key = GetSymbolInfo.BuildCacheKey("M", null, true);
            cache.Set(key, "", new CachedToolResults<GetSymbolInfo.SymbolInfo>
            {
                AllResults = new List<GetSymbolInfo.SymbolInfo>
                {
                    new GetSymbolInfo.SymbolInfo
                    {
                        SymbolName = "M",
                        Definitions = new List<GetSymbolInfo.DefinitionItem>(),
                        References = new List<GetSymbolInfo.ReferenceItem> { Ref(A, 1), Ref(A, 2), Ref(B, 3), Ref(A, 4) }
                    }
                },
                ItemsScanned = 1
            });

            var first = (GetSymbolInfo.SymbolInfoResponse)await tool.ExecuteAsync(new Dictionary<string, object> { ["symbol_name"] = "M", ["max_references"] = 2 });
            var second = (GetSymbolInfo.SymbolInfoResponse)await tool.ExecuteAsync(new Dictionary<string, object> { ["page_token"] = first.NextPageToken, ["max_references"] = 2 });

            Assert.That(first.ReferenceGroups.Select(g => g.FilePath + ":" + string.Join(",", g.Lines)), Is.EqualTo(new[] { A + ":1,2" }));
            Assert.That(second.ReferenceGroups.Select(g => g.FilePath + ":" + string.Join(",", g.Lines)), Is.EqualTo(new[] { B + ":3", A + ":4" }));
            Assert.That(second.TotalReferences, Is.EqualTo(4));
            Assert.That(second.Showing, Is.EqualTo("page 2 of 2"));
            Assert.That(second.References.Select(r => r.LineText), Is.EqualTo(new[] { "text 3", "text 4" }));
        }
    }
}
