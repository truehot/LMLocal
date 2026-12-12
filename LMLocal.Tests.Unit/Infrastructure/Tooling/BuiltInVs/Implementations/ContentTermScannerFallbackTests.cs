using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Infrastructure.Persistence;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Search;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Search.FileContent;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Tooling.BuiltInVs.Implementations
{
    /// <summary>
    /// Fallback handling of <see cref="ContentTermScanner"/>: fallback matches are dropped as soon as a literal match exists,
    /// files without matches stay out of the result, and the found term is matched without searching the line twice.
    /// </summary>
    [TestFixture]
    public class ContentTermScannerFallbackTests
    {
        private const string SolutionDir = @"C:\sol";

        [Test]
        public async Task Scan_LiteralMatchInALaterFile_DropsTheEarlierFallbackMatches()
        {
            var fs = await FileSystemWith(
                (@"C:\sol\A.cs", "Foo here"),
                (@"C:\sol\B.cs", "Foo OR Bar here"));

            var results = await Scan(fs, new[] { @"C:\sol\A.cs", @"C:\sol\B.cs" }, "Foo OR Bar");

            Assert.That(results[0].FallbackNote, Is.Null);
            Assert.That(results[0].Results.Select(r => r.FilePath), Is.EqualTo(new[] { "B.cs" }));
            Assert.That(results[0].Results[0].Matches.Select(m => m.MatchedTerm), Is.EqualTo(new string[] { null }));
        }

        [Test]
        public async Task Scan_LiteralFileUnreadable_KeepsTheFallbackMatchesAndTheNote()
        {
            var fs = await FileSystemWith((@"C:\sol\A.cs", "Foo here"));

            var results = await Scan(fs, new[] { @"C:\sol\A.cs", @"C:\sol\Gone.cs" }, "Foo OR Bar");

            Assert.That(results[0].FallbackNote, Does.Contain("split"));
            Assert.That(results[0].Results.Select(r => r.FilePath), Is.EqualTo(new[] { "A.cs" }));
            Assert.That(results[0].Results[0].Matches.Select(m => m.MatchedTerm), Is.EqualTo(new[] { "Foo" }));
        }

        [Test]
        public async Task Scan_FilesWithoutMatches_AreAbsentForEveryText()
        {
            var fs = await FileSystemWith(
                (@"C:\sol\A.cs", "alpha"),
                (@"C:\sol\B.cs", "beta"),
                (@"C:\sol\C.cs", "gamma"));

            var results = await Scan(fs, new[] { @"C:\sol\A.cs", @"C:\sol\B.cs", @"C:\sol\C.cs" }, "alpha", "missing");

            Assert.That(results[0].Results.Select(r => r.FilePath), Is.EqualTo(new[] { "A.cs" }));
            Assert.That(results[1].Results, Is.Empty);
            Assert.That(results[1].FallbackNote, Is.Null);
        }

        [Test]
        public async Task Scan_FallbackMatch_IsRankedFromTheFoundTerm()
        {
            var fs = await FileSystemWith((@"C:\sol\A.cs", "class Gadget {}\nWidgety"));

            var results = await Scan(fs, new[] { @"C:\sol\A.cs" }, "Widget OR class");

            var result = results[0].Results.Single();
            Assert.That(result.Matches.Select(m => m.MatchedTerm), Is.EqualTo(new[] { "class", "Widget" }));
            Assert.That(result.Matches[0].IsExactWord, Is.True);
            Assert.That(result.Matches[0].DeclarationKind, Is.Not.Null, "the found term must be classified like a literal match");
            Assert.That(result.Matches[1].IsExactWord, Is.False, "the found term starts inside 'Widgety'");
            Assert.That(result.Matches[1].DeclarationKind, Is.Null, "a line that is no declaration has no kind");
            Assert.That(result.Score, Is.GreaterThan(1));
        }

        [Test]
        public async Task Scan_TermRepeatedInOneLine_IsOneMatch()
        {
            var fs = await FileSystemWith((@"C:\sol\A.cs", "Foo Foo Foo"));

            var results = await Scan(fs, new[] { @"C:\sol\A.cs" }, "Foo OR Bar");

            Assert.That(results[0].Results.Single().Matches.Count, Is.EqualTo(1));
        }

        [Test]
        public async Task Scan_TwoFallbackTermsInOneLine_TakesTheFirstOfTheQuery()
        {
            var fs = await FileSystemWith((@"C:\sol\A.cs", "Alpha then Zeta"));

            var results = await Scan(fs, new[] { @"C:\sol\A.cs" }, "Zeta OR Alpha");

            var match = results[0].Results.Single().Matches.Single();
            Assert.That(match.MatchedTerm, Is.EqualTo("Zeta"), "the term order of the query decides, not its position in the line");
            Assert.That(match.IsExactWord, Is.True);
        }

        // Seen 11.12: a JSON-escaped task text was searched literally and matched nothing.
        [Test]
        public async Task Scan_JsonEscapedText_FindsTheUnescapedLineAndNotesIt()
        {
            var fs = await FileSystemWith((@"C:\sol\A.cs", "Description = \"Builds the solution\","));

            var results = await Scan(fs, new[] { @"C:\sol\A.cs" }, "Description = \\\"Builds");

            Assert.That(results[0].FallbackNote, Does.Contain("looks JSON-escaped"));
            Assert.That(results[0].Results.Single().Matches.Single().LineNumber, Is.EqualTo(1));
        }

        [Test]
        public async Task Scan_TextWithEscapingThatIsInTheFile_IsFoundWithoutANote()
        {
            var fs = await FileSystemWith((@"C:\sol\A.cs", "x = \"a \\\"b\\\"\""));

            var results = await Scan(fs, new[] { @"C:\sol\A.cs" }, "a \\\"b\\\"");

            Assert.That(results[0].FallbackNote, Is.Null);
            Assert.That(results[0].Results.Single().Matches.Single().MatchedTerm, Is.Null);
        }

        [Test]
        public void FindTerm_ReportsThePositionOfTheFoundTerm()
        {
            var fallback = SearchQueryFallback.Create("Zeta OR Alpha");

            Assert.That(fallback.FindTerm("Alpha then Zeta", out int index), Is.EqualTo("Zeta"));
            Assert.That(index, Is.EqualTo(11));

            Assert.That(fallback.FindTerm("nothing here", out index), Is.Null);
            Assert.That(index, Is.EqualTo(-1));
        }

        private static async Task<InMemoryFileSystem> FileSystemWith(params (string Path, string Content)[] files)
        {
            var fs = new InMemoryFileSystem();
            foreach (var (path, content) in files)
                await fs.WriteAllBytesAsync(path, Encoding.UTF8.GetBytes(content));
            return fs;
        }

        private static Task<List<TermScanResult>> Scan(IFileSystem fs, IReadOnlyList<string> files, params string[] terms)
        {
            return ContentTermScanner.ScanAsync(fs, files, terms, needRanking: true, toRelativePath: p => p.Substring(SolutionDir.Length + 1), CancellationToken.None);
        }
    }
}
