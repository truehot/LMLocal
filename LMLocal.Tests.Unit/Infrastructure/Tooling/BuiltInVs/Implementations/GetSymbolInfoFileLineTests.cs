using System.Collections.Generic;
using System.Linq;
using LMLocal.Infrastructure.Persistence;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Search;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Implementations;
using Moq;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Tooling.BuiltInVs.Implementations
{
    /// <summary>
    /// get_symbol_info with 'file:line' in file_path: the declaration at or nearest to that line is the one whose references are returned.
    /// Selecting that declaration needs Roslyn symbols, so these tests cover the parts around it: the split, the distance and the reordering.
    /// </summary>
    [TestFixture]
    public class GetSymbolInfoFileLineTests
    {
        private static GetSymbolInfo Tool()
        {
            return new GetSymbolInfo(Mock.Of<IPathResolver>(), new SearchResultCache(), Mock.Of<IFileSystem>());
        }

        // ---- file:line -------------------------------------------------------------------

        [TestCase(@"Src\Models\Foo.cs:120", @"Src\Models\Foo.cs", 120)]
        [TestCase("LMLocal/Core/Models/Foo.cs:7", "LMLocal/Core/Models/Foo.cs", 7)]
        [TestCase(@"C:\Repo\Src\Foo.cs:15", @"C:\Repo\Src\Foo.cs", 15)]
        [TestCase("Foo.cs:1", "Foo.cs", 1)]
        [TestCase("Foo.cs:149-160", "Foo.cs", 149)]
        [TestCase("Foo.cs:0", "Foo.cs", null)]
        [TestCase("Foo.cs:99999999999999999999", "Foo.cs", null)]
        public void SplitFileLine_TakesTheTrailingLine(string filePath, string path, int? line)
        {
            var (actualPath, actualLine) = GetSymbolInfo.SplitFileLine(filePath);

            Assert.That(actualPath, Is.EqualTo(path));
            Assert.That(actualLine, Is.EqualTo(line));
        }

        [TestCase(@"Src\Models\Foo.cs")]
        [TestCase(@"C:\Repo\Src\Foo.cs")]
        [TestCase("C:120")]
        [TestCase("Src:Models")]
        [TestCase("Foo.cs:")]
        [TestCase("Foo.cs:-5")]
        [TestCase("")]
        [TestCase(null)]
        public void SplitFileLine_LeavesAnythingElseAlone(string filePath)
        {
            var (path, line) = GetSymbolInfo.SplitFileLine(filePath);

            Assert.That(path, Is.EqualTo(filePath));
            Assert.That(line, Is.Null);
        }

        [TestCase(5, 10, 20, 5)]
        [TestCase(10, 10, 20, 0)]
        [TestCase(15, 10, 20, 0)]
        [TestCase(20, 10, 20, 0)]
        [TestCase(21, 10, 20, 1)]
        [TestCase(300, 10, 20, 280)]
        public void LineDistance_IsZeroInsideTheDeclaration(int line, int startLine, int endLine, int expected)
        {
            Assert.That(GetSymbolInfo.LineDistance(line, startLine, endLine), Is.EqualTo(expected));
        }

        // ---- selected declaration --------------------------------------------------------

        [Test]
        public void MoveDefinitionFirst_PutsTheSelectedDeclarationFirst()
        {
            var definitions = new List<GetSymbolInfo.DefinitionItem>
            {
                new GetSymbolInfo.DefinitionItem { Line = 10, Column = 9, EndLine = 12 },
                new GetSymbolInfo.DefinitionItem { Line = 30, Column = 9, EndLine = 34 },
                new GetSymbolInfo.DefinitionItem { Line = 50, Column = 9, EndLine = 51 }
            };

            GetSymbolInfo.MoveDefinitionFirst(definitions, 30, 9);

            Assert.That(definitions.Select(d => d.Line), Is.EqualTo(new[] { 30, 10, 50 }));
        }

        [Test]
        public void MoveDefinitionFirst_KeepsTheListWhenNothingMatches()
        {
            var definitions = new List<GetSymbolInfo.DefinitionItem>
            {
                new GetSymbolInfo.DefinitionItem { Line = 10, Column = 9 },
                new GetSymbolInfo.DefinitionItem { Line = 30, Column = 9 }
            };

            GetSymbolInfo.MoveDefinitionFirst(definitions, 30, 5);
            GetSymbolInfo.MoveDefinitionFirst(definitions, 10, 9);
            GetSymbolInfo.MoveDefinitionFirst(null, 10, 9);

            Assert.That(definitions.Select(d => d.Line), Is.EqualTo(new[] { 10, 30 }));
        }

        [Test]
        public void NearestDeclarationNote_SaysTheLineWasNotInsideOne()
        {
            Assert.That(GetSymbolInfo.BuildNearestDeclarationNote(300, "Name"),
                Is.EqualTo("Line 300 is not inside a declaration of 'Name': the nearest one was taken."));
        }

        [TestCase(@"Src\Models\Foo.cs", true)]
        [TestCase(@"Src\Models\Foo.CS", true)]
        [TestCase(@"Fixtures\reader-ranges-fixture.md", false)]
        [TestCase(@"Resources\js\app.js", false)]
        [TestCase(@"LMLocal.csproj", false)]
        [TestCase("", false)]
        [TestCase(null, false)]
        public void IsCSharpSourceFile_AcceptsOnlyCsExtension(string filePath, bool expected)
        {
            Assert.That(GetSymbolInfo.IsCSharpSourceFile(filePath), Is.EqualTo(expected));
        }

        [Test]
        public void BuildIgnoredNonCSharpFileNote_NamesThePathAndExplainsFallback()
        {
            string note = GetSymbolInfo.BuildIgnoredNonCSharpFileNote(@"Fixtures\reader-ranges-fixture.md");

            Assert.That(note, Is.EqualTo(
                @"Ignored file_path 'Fixtures\reader-ranges-fixture.md' because it is not a C# source file (.cs); searched the whole solution instead."));
        }

        // ---- schema ----------------------------------------------------------------------

        [Test]
        public void Schema_DescribesTheFileLineForm()
        {
            var info = Tool().GetToolInfo();

            Assert.That(info.Parameters.Properties["file_path"].Description, Does.Contain("'file:line' selects the declaration at or nearest to that line"));
            Assert.That(info.Description, Does.Contain("'file:line' in file_path, the declaration at or nearest to that line"));
            Assert.That(info.Description, Does.Contain("gives the 'file:line' of another one"));
        }
    }
}
