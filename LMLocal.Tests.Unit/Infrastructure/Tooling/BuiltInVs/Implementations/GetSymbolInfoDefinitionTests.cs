using System.Collections.Generic;
using System.Threading.Tasks;
using LMLocal.Infrastructure.Persistence;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Implementations;
using Moq;
using Newtonsoft.Json;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Tooling.BuiltInVs.Implementations
{
    /// <summary>
    /// get_symbol_info "definition" is the first declaration with a body: an interface declaration first in "definitions"
    /// sent the model to read it instead of the implementation (A1.30).
    /// </summary>
    [TestFixture]
    public class GetSymbolInfoDefinitionTests
    {
        private const string File = @"LMLocal\Application\Chat\ChatHistoryManager.cs";

        private static DefinitionItem Def(int line, int endLine, bool hasBody) =>
            new DefinitionItem { FilePath = File, Line = line, EndLine = endLine, SymbolKind = "Method", HasBody = hasBody };

        private static SymbolInfoResponse Response(params DefinitionItem[] definitions) =>
            new SymbolInfoResponse { Success = true, SymbolName = "M", Definitions = new List<DefinitionItem>(definitions) };

        [Test]
        public void Definition_SkipsADeclarationWithoutBody()
        {
            var response = Response(Def(120, 120, false), Def(650, 723, true), Def(153, 153, true));

            Assert.That(response.Definition.Line, Is.EqualTo(650));
        }

        [Test]
        public void Definition_IsTheFirstWhenNoneHasABody()
        {
            var response = Response(Def(120, 120, false), Def(30, 30, false));

            Assert.That(response.Definition.Line, Is.EqualTo(120));
        }

        [Test]
        public void Definition_IsTheOnlyOne()
        {
            Assert.That(Response(Def(120, 120, false)).Definition.Line, Is.EqualTo(120));
            Assert.That(Response(Def(650, 723, true)).Definition.Line, Is.EqualTo(650));
        }

        [Test]
        public void Definition_IsNullWithoutDefinitions()
        {
            Assert.That(Response().Definition, Is.Null);
            Assert.That(new SymbolInfoResponse { Success = true }.Definition, Is.Null);
        }

        [Test]
        public void Json_HasNoBodyFlag()
        {
            string json = JsonConvert.SerializeObject(Response(Def(120, 120, false), Def(650, 723, true)));

            Assert.That(json, Does.Not.Contain("has_body").And.Not.Contain("HasBody"));
            Assert.That(json, Does.Contain("\"definition\":{\"file_path\":\"LMLocal\\\\Application\\\\Chat\\\\ChatHistoryManager.cs\",\"line\":650"));
        }

        [Test]
        public async Task CachedResult_KeepsTheChoice()
        {
            var cache = new SearchResultCache();
            var tool = new GetSymbolInfo(Mock.Of<IPathResolver>(), cache, Mock.Of<IFileSystem>());
            cache.Set(GetSymbolInfo.BuildCacheKey("M", null, false), cache.Version, new CachedToolResults<SymbolInfo>
            {
                AllResults = new List<SymbolInfo>
                {
                    new SymbolInfo
                    {
                        SymbolName = "M",
                        Definitions = new List<DefinitionItem> { Def(120, 120, false), Def(650, 723, true) },
                        References = new List<ReferenceItem>()
                    }
                },
                ItemsScanned = 1
            });

            var result = await tool.ExecuteAsync(new Dictionary<string, object> { ["symbol_name"] = "M" });

            Assert.That(result, Is.TypeOf<SymbolInfoResponse>());
            Assert.That(((SymbolInfoResponse)result).Definition.Line, Is.EqualTo(650));
        }
    }
}
