using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Application.SubAgents.ReadRefs;
using LMLocal.Tests.Unit.Infrastructure;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Application.SubAgents
{
    [TestFixture]
    public class ReadRefExpanderTests
    {
        private const string RelativePath = @"src\Program.cs";
        private const string AbsolutePath = @"C:\sol\src\Program.cs";

        private static ReadRefExpander CreateExpander(ReadLedger ledger, InMemoryFileSystem fileSystem)
        {
            return new ReadRefExpander(ledger, fileSystem);
        }

        private static void WriteFile(InMemoryFileSystem fileSystem, int lineCount)
        {
            var sb = new StringBuilder();
            for (int i = 1; i <= lineCount; i++)
            {
                if (i > 1)
                    sb.Append('\n');
                sb.Append("line " + i);
            }

            fileSystem.WriteAllBytesAsync(AbsolutePath, Encoding.UTF8.GetBytes(sb.ToString())).Wait();
        }

        [TestCase(
            "The limit stops tool execution. Cancellation stops the run.\n@missing.cs:1",
            "@src\\Program.cs:1-10",
            "The limit stops tool execution.", "Cancellation stops the run.", 0,
            TestName = "UnresolvedRetryComparison_OnlyReferenceReplacesRequestedAnalysis")]
        [TestCase(
            "Here is the requested file, from its beginning to its end, as previously described.\n@missing.cs:1-10",
            "@src\\Program.cs:1-10",
            "line 1\n", "line 10\n", 0,
            TestName = "UnresolvedRetryComparison_OnlyReferenceSuppliesTheRequestedFile")]
        [TestCase(
            "The limit stops tool execution. Cancellation stops the run.\n@missing.cs:1",
            "The limit stops tool execution.\n@src\\Program.cs:1-10",
            "The limit stops tool execution.", "Cancellation stops the run.", 0,
            TestName = "UnresolvedRetryComparison_ReferenceFixedButOneRequestedFactDropped")]
        [TestCase(
            "The call stops when the budget runs out. The following lines should show the exact condition and how the run ends.\n@missing.cs:1",
            "Tool execution stops. The final answer still runs.\n@src\\Program.cs:1-10",
            "The final answer still runs.", "line 10\n", 0,
            TestName = "UnresolvedRetryComparison_ConciseCorrectionSuppliesRequestedEvidence")]
        [TestCase(
            "The final answer runs.\n@missing.cs:1",
            "The final answer still runs after the tool budget expires.\n@src\\Program.cs:1-10\n@missing.cs:1\n@another.cs:1",
            "after the tool budget expires.", "line 10\n", 2,
            TestName = "UnresolvedRetryComparison_RequestedEvidenceWithMoreUnresolvedRefs")]
        public async Task UnresolvedRetryComparison_ReportAnswerSelectionRules(
            string first, string retry, string requiredText, string additionalRequiredText, int retryUnresolvedRefs)
        {
            var fileSystem = new InMemoryFileSystem();
            WriteFile(fileSystem, 10);
            var ledger = new ReadLedger();
            var expander = CreateExpander(ledger, fileSystem);
            var firstResult = await expander.ExpandAsync(first, CancellationToken.None);
            ledger.Add(new ReadRecord(RelativePath, 1, 10, AbsolutePath));
            var retryResult = await expander.ExpandAsync(retry, CancellationToken.None);

            bool CoversRequest(ReadExpandResult answer) =>
                answer.Content.Contains(requiredText) && answer.Content.Contains(additionalRequiredText);

            Assert.That(firstResult.UnresolvedRefCount, Is.EqualTo(1));
            Assert.That(retryResult.ExpandedRefCount, Is.EqualTo(1));
            Assert.That(retryResult.UnresolvedRefCount, Is.EqualTo(retryUnresolvedRefs));
            Assert.That(CoversRequest(firstResult), Is.Not.EqualTo(CoversRequest(retryResult)),
                "Exactly one answer should cover both requested items in this comparison.");

            TestContext.WriteLine($"Covers request: first={CoversRequest(firstResult)}, retry={CoversRequest(retryResult)}");
            TestContext.WriteLine($"Always use retry: {CoversRequest(retryResult)}");
            TestContext.WriteLine($"Prefer fewer unresolved refs: {CoversRequest(firstResult.UnresolvedRefCount < retryResult.UnresolvedRefCount ? firstResult : retryResult)}");
            TestContext.WriteLine($"Prefer more raw characters: {CoversRequest(first.Length > retry.Length ? firstResult : retryResult)}");
            TestContext.WriteLine($"Keep first if retry loses all prose: {CoversRequest(HasProse(first) && !HasProse(retry) ? firstResult : retryResult)}");
        }

        private static bool HasProse(string answer)
        {
            foreach (var marker in FileRefMarker.ParseAll(answer, out _).Reverse())
                answer = answer.Remove(marker.StartIndex, marker.Length);

            return answer.Any(char.IsLetterOrDigit);
        }

        [Test]
        public async Task Expand_LedgeredMarker_IsReplacedWithRenderedContent()
        {
            var fileSystem = new InMemoryFileSystem();
            WriteFile(fileSystem, 10);

            var ledger = new ReadLedger();
            ledger.Add(new ReadRecord(RelativePath, 1, 10, AbsolutePath));

            var expander = CreateExpander(ledger, fileSystem);
            var result = await expander.ExpandAsync("Before\n@src\\Program.cs:1-10\nAfter", CancellationToken.None);

            Assert.That(result.ExpandedRefCount, Is.EqualTo(1));
            Assert.That(result.UnresolvedRefCount, Is.EqualTo(0));
            Assert.That(result.MalformedRefCount, Is.EqualTo(0));
            Assert.That(result.Content, Does.Contain("File: src\\Program.cs, lines 1-10"));
            Assert.That(result.Content, Does.Contain("````csharp\nline 1\n"));
            Assert.That(result.Content, Does.Contain("line 10\n````"));
            Assert.That(result.Content, Does.Not.Contain("1: line 1"));
            Assert.That(result.Content, Does.Not.Contain("@src\\Program.cs:1-10"));
            Assert.That(result.Content, Does.StartWith("Before"));
            Assert.That(result.Content, Does.EndWith("After"));
            Assert.That(result.Content, Does.Contain("````csharp"));
        }

        [TestCase(@"@C:\sol\src\Program.cs:2-4")]
        [TestCase("@C:/sol/src/Program.cs:2-4")]
        [TestCase(@"`@c:\SOL\src\Program.cs:2-4`")]
        public async Task Expand_AbsolutePathMarker_IsResolvedLikeRelative(string marker)
        {
            var fileSystem = new InMemoryFileSystem();
            WriteFile(fileSystem, 10);

            var ledger = new ReadLedger();
            ledger.Add(new ReadRecord(RelativePath, 1, 10, AbsolutePath));

            var result = await CreateExpander(ledger, fileSystem).ExpandAsync("Before\n" + marker + "\nAfter", CancellationToken.None);

            Assert.That(result.ExpandedRefCount, Is.EqualTo(1));
            Assert.That(result.UnresolvedRefCount, Is.EqualTo(0));
            Assert.That(result.MalformedRefCount, Is.EqualTo(0));
            Assert.That(result.Content, Does.Contain("File: src\\Program.cs, lines 2-4"), "header uses the solution-relative path");
            Assert.That(result.Content, Does.Contain("line 2\nline 3\nline 4\n"));
        }

        [Test]
        public async Task Expand_AbsolutePathOfAnotherFile_StaysUnresolved()
        {
            var fileSystem = new InMemoryFileSystem();
            WriteFile(fileSystem, 10);

            var ledger = new ReadLedger();
            ledger.Add(new ReadRecord(RelativePath, 1, 10, AbsolutePath));

            var result = await CreateExpander(ledger, fileSystem).ExpandAsync(@"@D:\other\src\Program.cs:2-4", CancellationToken.None);

            Assert.That(result.ExpandedRefCount, Is.EqualTo(0));
            Assert.That(result.UnresolvedRefCount, Is.EqualTo(1));
            Assert.That(result.Content, Is.EqualTo(@"@D:\other\src\Program.cs:2-4"));
        }

        [Test]
        public async Task Expand_AbsolutePathMarker_BeyondReadRange_StaysUnresolved()
        {
            var fileSystem = new InMemoryFileSystem();
            WriteFile(fileSystem, 200);

            var ledger = new ReadLedger();
            ledger.Add(new ReadRecord(RelativePath, 1, 50, AbsolutePath));

            var result = await CreateExpander(ledger, fileSystem).ExpandAsync(@"@C:\sol\src\Program.cs:1-120", CancellationToken.None);

            Assert.That(result.ExpandedRefCount, Is.EqualTo(0));
            Assert.That(result.UnresolvedRefCount, Is.EqualTo(1));
        }

        [Test]
        public async Task Expand_SubRangeOfRecordedRead_IsResolved()
        {
            var fileSystem = new InMemoryFileSystem();
            WriteFile(fileSystem, 200);

            var ledger = new ReadLedger();
            ledger.Add(new ReadRecord(RelativePath, 1, 200, AbsolutePath));

            var expander = CreateExpander(ledger, fileSystem);
            var result = await expander.ExpandAsync("@src\\Program.cs:30-39", CancellationToken.None);

            Assert.That(result.ExpandedRefCount, Is.EqualTo(1));
            Assert.That(result.Content, Does.Contain("File: src\\Program.cs, lines 30-39"));
            Assert.That(result.Content, Does.Contain("````csharp\nline 30\n"));
            Assert.That(result.Content, Does.Contain("line 39\n````"));
            Assert.That(result.Content, Does.Not.Contain("line 29"));
            Assert.That(result.Content, Does.Not.Contain("line 40"));
        }

        [Test]
        public async Task Expand_UnledgeredMarker_IsLeftUntouched()
        {
            var fileSystem = new InMemoryFileSystem();
            WriteFile(fileSystem, 10);

            var ledger = new ReadLedger(); // empty on purpose
            var expander = CreateExpander(ledger, fileSystem);

            var result = await expander.ExpandAsync("keep @src\\Program.cs:1-10 as-is", CancellationToken.None);

            Assert.That(result.ExpandedRefCount, Is.EqualTo(0));
            Assert.That(result.UnresolvedRefCount, Is.EqualTo(1));
            Assert.That(result.Content, Is.EqualTo("keep @src\\Program.cs:1-10 as-is"));
        }

        [Test]
        public async Task Expand_FabricatedRangeOutsideRecordedRead_IsLeftUntouched()
        {
            var fileSystem = new InMemoryFileSystem();
            WriteFile(fileSystem, 200);

            var ledger = new ReadLedger();
            ledger.Add(new ReadRecord(RelativePath, 1, 50, AbsolutePath)); // only 1..50 were actually read

            var expander = CreateExpander(ledger, fileSystem);
            var result = await expander.ExpandAsync("@src\\Program.cs:51-60", CancellationToken.None);

            Assert.That(result.ExpandedRefCount, Is.EqualTo(0));
            Assert.That(result.UnresolvedRefCount, Is.EqualTo(1));
            Assert.That(result.Content, Is.EqualTo("@src\\Program.cs:51-60"));
        }

        [Test]
        public async Task Expand_MarkerWithJsonEscapedBackslashes_IsResolved()
        {
            var fileSystem = new InMemoryFileSystem();
            WriteFile(fileSystem, 10);

            var ledger = new ReadLedger();
            ledger.Add(new ReadRecord(RelativePath, 1, 10, AbsolutePath));

            var expander = CreateExpander(ledger, fileSystem);
            // The model copied the ref out of the (JSON) tool payload, so backslashes are doubled.
            var result = await expander.ExpandAsync(@"@src\\Program.cs:1-10", CancellationToken.None);

            Assert.That(result.ExpandedRefCount, Is.EqualTo(1));
            Assert.That(result.Content, Does.Contain("File: src\\Program.cs, lines 1-10"));
        }

        [Test]
        public async Task Expand_NoMarkers_IsNoOp()
        {
            var fileSystem = new InMemoryFileSystem();
            var ledger = new ReadLedger();
            var expander = CreateExpander(ledger, fileSystem);

            const string content = "plain answer without any markers";
            var result = await expander.ExpandAsync(content, CancellationToken.None);

            Assert.That(result.Content, Is.EqualTo(content));
            Assert.That(result.ExpandedRefCount, Is.EqualTo(0));
            Assert.That(result.UnresolvedRefCount, Is.EqualTo(0));
        }

        [Test]
        public async Task Expand_MultipleMarkers_AreExpandedInOrder()
        {
            var fileSystem = new InMemoryFileSystem();
            WriteFile(fileSystem, 20);

            var ledger = new ReadLedger();
            ledger.Add(new ReadRecord(RelativePath, 1, 20, AbsolutePath));

            var expander = CreateExpander(ledger, fileSystem);
            var result = await expander.ExpandAsync("@src\\Program.cs:1-2 then @src\\Program.cs:19-20", CancellationToken.None);

            Assert.That(result.ExpandedRefCount, Is.EqualTo(2));

            int first = result.Content.IndexOf("File: src\\Program.cs, lines 1-2", System.StringComparison.Ordinal);
            int second = result.Content.IndexOf("File: src\\Program.cs, lines 19-20", System.StringComparison.Ordinal);
            Assert.That(first, Is.GreaterThanOrEqualTo(0));
            Assert.That(second, Is.GreaterThan(first));
        }

        [Test]
        public async Task Expand_NotRecursive_ContentContainingMarkersIsNotRescanned()
        {
            var fileSystem = new InMemoryFileSystem();
            // The file itself literally contains a marker-like line.
            fileSystem.WriteAllBytesAsync(AbsolutePath, Encoding.UTF8.GetBytes("@evil.cs:1-2\nsecond")).Wait();

            var ledger = new ReadLedger();
            ledger.Add(new ReadRecord(RelativePath, 1, 2, AbsolutePath));

            var expander = CreateExpander(ledger, fileSystem);
            var result = await expander.ExpandAsync("@src\\Program.cs:1-2", CancellationToken.None);

            Assert.That(result.ExpandedRefCount, Is.EqualTo(1));
            Assert.That(result.Content, Does.Contain("@evil.cs:1-2"));
        }

        [Test]
        public async Task Expand_RendersVerbatimBlockWithFileHeader()
        {
            var fileSystem = new InMemoryFileSystem();
            WriteFile(fileSystem, 10);

            var ledger = new ReadLedger();
            ledger.Add(new ReadRecord(RelativePath, 1, 10, AbsolutePath));

            var expander = CreateExpander(ledger, fileSystem);
            var result = await expander.ExpandAsync("@src\\Program.cs:1-10", CancellationToken.None);

            // The runner prints the "File: <path>, lines <start>-<end>" header and a verbatim fenced block
            // (no line-number prefixes), so the content can be copied straight into an edit tool.
            Assert.That(result.Content, Does.StartWith("File: src\\Program.cs, lines 1-10\n````csharp\nline 1\n"));
            Assert.That(result.Content, Does.EndWith("line 10\n````"));
            Assert.That(result.Content, Does.Not.Contain("1: line 1"));
        }

        [Test]
        public async Task Expand_MarkerWithoutRecordedAbsolutePath_IsLeftUntouched()
        {
            var fileSystem = new InMemoryFileSystem();
            WriteFile(fileSystem, 10);

            var ledger = new ReadLedger();
            ledger.Add(new ReadRecord(RelativePath, 1, 10)); // no absolute path captured

            var expander = CreateExpander(ledger, fileSystem);
            var result = await expander.ExpandAsync("@src\\Program.cs:1-10", CancellationToken.None);

            Assert.That(result.ExpandedRefCount, Is.EqualTo(0));
            Assert.That(result.UnresolvedRefCount, Is.EqualTo(1));
        }

        [Test]
        public async Task Expand_PagedReads_SingleMarkerForUnionIsResolved()
        {
            var fileSystem = new InMemoryFileSystem();
            WriteFile(fileSystem, 160);

            var ledger = new ReadLedger();
            ledger.Add(new ReadRecord(RelativePath, 1, 80, AbsolutePath));
            ledger.Add(new ReadRecord(RelativePath, 81, 160, AbsolutePath));

            var expander = CreateExpander(ledger, fileSystem);
            var result = await expander.ExpandAsync("@src\\Program.cs:1-160", CancellationToken.None);

            Assert.That(result.ExpandedRefCount, Is.EqualTo(1));
            Assert.That(result.Content, Does.Contain("File: src\\Program.cs, lines 1-160"));
            Assert.That(result.Content, Does.Contain("````csharp\nline 1\n"));
            Assert.That(result.Content, Does.Contain("line 160\n````"));
        }

        [Test]
        public async Task Expand_PreservesLeadingMarkdownQuotePrefix_Verbatim()
        {
            var fileSystem = new InMemoryFileSystem();
            const string fileContent = "> line a\n>   line b\n> - line c";
            fileSystem.WriteAllBytesAsync(AbsolutePath, Encoding.UTF8.GetBytes(fileContent)).Wait();

            var ledger = new ReadLedger();
            ledger.Add(new ReadRecord(RelativePath, 1, 3, AbsolutePath));

            var expander = CreateExpander(ledger, fileSystem);
            var result = await expander.ExpandAsync("@src\\Program.cs:1-3", CancellationToken.None);

            Assert.That(result.ExpandedRefCount, Is.EqualTo(1));
            // Leading '>' and indentation survive verbatim - no line numbers, no trimming.
            Assert.That(result.Content, Does.Contain("````csharp\n> line a\n>   line b\n> - line c\n````"));
            Assert.That(result.Content, Does.Not.Contain("1: >"));
        }

        [Test]
        public async Task Expand_WindowReadMarkerToTotalLines_ExpandsWholeRangeFromDisk()
        {
            var fileSystem = new InMemoryFileSystem();
            WriteFile(fileSystem, 254);

            var ledger = new ReadLedger();
            ledger.Add(new ReadRecord(RelativePath, 1, 200, AbsolutePath, totalLines: 254));

            var result = await CreateExpander(ledger, fileSystem).ExpandAsync("@src\\Program.cs:1-254", CancellationToken.None);

            Assert.That(result.ExpandedRefCount, Is.EqualTo(1));
            Assert.That(result.UnresolvedRefCount, Is.EqualTo(0));
            Assert.That(result.Content, Does.Contain("File: src\\Program.cs, lines 1-254"));
            Assert.That(result.Content, Does.Contain("line 201\n"));
            Assert.That(result.Content, Does.Contain("line 254\n````"));
        }

        [Test]
        public async Task Expand_MarkerPastEndOfFile_IsRenderedWithActualRange()
        {
            var fileSystem = new InMemoryFileSystem();
            WriteFile(fileSystem, 41);

            var ledger = new ReadLedger();
            ledger.Add(new ReadRecord(RelativePath, 1, 41, AbsolutePath, totalLines: 41, reachedEnd: true));

            var result = await CreateExpander(ledger, fileSystem).ExpandAsync("@src\\Program.cs:1-60", CancellationToken.None);

            Assert.That(result.ExpandedRefCount, Is.EqualTo(1));
            Assert.That(result.Content, Does.Contain("File: src\\Program.cs, lines 1-41"));
            Assert.That(result.Content, Does.Not.Contain("lines 1-60"));
            Assert.That(result.Content, Does.Contain("line 41\n````"));
        }

        [Test]
        public async Task Expand_TooManyUnreadLines_StaysUnresolved()
        {
            var fileSystem = new InMemoryFileSystem();
            WriteFile(fileSystem, 1000);

            var ledger = new ReadLedger();
            ledger.Add(new ReadRecord(RelativePath, 1, 200, AbsolutePath, totalLines: 1000));

            var answer = "The whole file follows:\n@src\\Program.cs:1-1000";
            var result = await CreateExpander(ledger, fileSystem).ExpandAsync(answer, CancellationToken.None);

            Assert.That(result.ExpandedRefCount, Is.EqualTo(0));
            Assert.That(result.UnresolvedRefCount, Is.EqualTo(1));
            Assert.That(result.Content, Is.EqualTo(answer));
        }

        [Test]
        public async Task Expand_MarkerOnlyAnswer_ExpandsWholeFileBeyondTheReadWindow()
        {
            var fileSystem = new InMemoryFileSystem();
            WriteFile(fileSystem, 748);

            var ledger = new ReadLedger();
            ledger.Add(new ReadRecord(RelativePath, 1, 200, AbsolutePath, totalLines: 748));

            var result = await CreateExpander(ledger, fileSystem).ExpandAsync("@src\\Program.cs:1-748", CancellationToken.None);

            Assert.That(result.ExpandedRefCount, Is.EqualTo(1));
            Assert.That(result.UnresolvedRefCount, Is.EqualTo(0));
            Assert.That(result.Content, Does.Contain("File: src\\Program.cs, lines 1-748"));
            Assert.That(result.Content, Does.Contain("line 748\n````"));
        }

        [Test]
        public async Task Expand_MarkerListOnlyAnswer_ExpandsEveryMarker()
        {
            var fileSystem = new InMemoryFileSystem();
            WriteFile(fileSystem, 748);
            fileSystem.WriteAllBytesAsync(@"C:\sol\src\Small.cs", Encoding.UTF8.GetBytes("small 1\nsmall 2")).Wait();

            var ledger = new ReadLedger();
            ledger.Add(new ReadRecord(RelativePath, 1, 200, AbsolutePath, totalLines: 748));
            ledger.Add(new ReadRecord(@"src\Small.cs", 1, 2, @"C:\sol\src\Small.cs", totalLines: 2));

            var result = await CreateExpander(ledger, fileSystem).ExpandAsync("- @src\\Program.cs:1-748\n- @src\\Small.cs:1-2", CancellationToken.None);

            Assert.That(result.ExpandedRefCount, Is.EqualTo(2));
            Assert.That(result.UnresolvedRefCount, Is.EqualTo(0));
            Assert.That(result.Content, Does.Contain("line 748\n````"));
            Assert.That(result.Content, Does.Contain("small 2\n````"));
        }

        [Test]
        public async Task Expand_MarkerNextToProse_KeepsTheUnreadLimit()
        {
            var fileSystem = new InMemoryFileSystem();
            WriteFile(fileSystem, 748);

            var ledger = new ReadLedger();
            ledger.Add(new ReadRecord(RelativePath, 1, 200, AbsolutePath, totalLines: 748));

            var answer = "The file builds the request:\n@src\\Program.cs:1-748";
            var result = await CreateExpander(ledger, fileSystem).ExpandAsync(answer, CancellationToken.None);

            Assert.That(result.ExpandedRefCount, Is.EqualTo(0));
            Assert.That(result.UnresolvedRefCount, Is.EqualTo(1));
            Assert.That(result.UnresolvedRefs, Is.EqualTo(new[] { "@src\\Program.cs:1-748" }));
        }

        [TestCase("1. @src\\Program.cs:1-748")]
        [TestCase("  - @src\\Program.cs:1-748\r\n\r\n")]
        [TestCase(", @src\\Program.cs:1-748")]
        public async Task Expand_MarkerWithListPunctuationOnly_ExpandsBeyondTheReadWindow(string answer)
        {
            var result = await ExpandAfterWindowRead(answer);

            Assert.That(result.ExpandedRefCount, Is.EqualTo(1));
            Assert.That(result.UnresolvedRefCount, Is.EqualTo(0));
        }

        [Test]
        public async Task Expand_ProseLineBeforeMarkerList_KeepsTheUnreadLimit()
        {
            var result = await ExpandAfterWindowRead("The file follows below.\r\n\r\n- @src\\Program.cs:1-748");

            Assert.That(result.ExpandedRefCount, Is.EqualTo(0));
            Assert.That(result.UnresolvedRefCount, Is.EqualTo(1));
        }

        private async Task<ReadExpandResult> ExpandAfterWindowRead(string answer)
        {
            var fileSystem = new InMemoryFileSystem();
            WriteFile(fileSystem, 748);

            var ledger = new ReadLedger();
            ledger.Add(new ReadRecord(RelativePath, 1, 200, AbsolutePath, totalLines: 748));

            return await CreateExpander(ledger, fileSystem).ExpandAsync(answer, CancellationToken.None);
        }

        [Test]
        public async Task Expand_TailMarkerAfterTailRead_ExpandsTheLastLines()
        {
            var fileSystem = new InMemoryFileSystem();
            WriteFile(fileSystem, 58);

            var ledger = new ReadLedger();
            ledger.Add(new ReadRecord(RelativePath, 49, 58, AbsolutePath, totalLines: 58, reachedEnd: true));

            var result = await CreateExpander(ledger, fileSystem).ExpandAsync("@src\\Program.cs:-10", CancellationToken.None);

            Assert.That(result.ExpandedRefCount, Is.EqualTo(1));
            Assert.That(result.UnresolvedRefCount, Is.EqualTo(0));
            Assert.That(result.Content, Does.Contain("File: src\\Program.cs, lines 49-58"));
            Assert.That(result.Content, Does.Contain("line 58\n````"));
            Assert.That(result.Content, Does.Not.Contain("line 48\n"));
        }

        [Test]
        public async Task Expand_TailMarkerOfFileNeverRead_StaysUnresolved()
        {
            var fileSystem = new InMemoryFileSystem();
            WriteFile(fileSystem, 58);

            var ledger = new ReadLedger();
            ledger.Add(new ReadRecord(RelativePath, 1, 58, AbsolutePath, totalLines: 58, reachedEnd: true));

            var result = await CreateExpander(ledger, fileSystem).ExpandAsync("@src\\Other.cs:-10", CancellationToken.None);

            Assert.That(result.ExpandedRefCount, Is.EqualTo(0));
            Assert.That(result.UnresolvedRefCount, Is.EqualTo(1));
            Assert.That(result.UnresolvedRefs, Is.EqualTo(new[] { "@src\\Other.cs:-10" }));
            Assert.That(result.Content, Is.EqualTo("@src\\Other.cs:-10"));
        }

        private static int CountBlocks(string content)
            => content.Split(new[] { "````csharp\n" }, System.StringSplitOptions.None).Length - 1;

        [Test]
        public async Task Expand_ConsecutiveSingleLineMarkersOfOneFile_RendersOneBlock()
        {
            var fileSystem = new InMemoryFileSystem();
            WriteFile(fileSystem, 80);

            var ledger = new ReadLedger();
            ledger.Add(new ReadRecord(RelativePath, 72, 80, AbsolutePath));

            var answer = string.Join("\n", Enumerable.Range(72, 9).Select(line => "@src\\Program.cs:" + line));
            var result = await CreateExpander(ledger, fileSystem).ExpandAsync(answer, CancellationToken.None);

            Assert.That(result.ExpandedRefCount, Is.EqualTo(9));
            Assert.That(result.UnresolvedRefCount, Is.EqualTo(0));
            Assert.That(CountBlocks(result.Content), Is.EqualTo(1));
            Assert.That(result.Content, Does.StartWith("File: src\\Program.cs, lines 72-80\n````csharp\nline 72\n"));
            Assert.That(result.Content, Does.EndWith("line 80\n````"));
        }

        [Test]
        public async Task Expand_ConsecutiveMarkersWithListBullets_RendersOneBlock()
        {
            var fileSystem = new InMemoryFileSystem();
            WriteFile(fileSystem, 80);

            var ledger = new ReadLedger();
            ledger.Add(new ReadRecord(RelativePath, 72, 80, AbsolutePath));

            var answer = string.Join("\n", Enumerable.Range(72, 9).Select(line => "- @src\\Program.cs:" + line));
            var result = await CreateExpander(ledger, fileSystem).ExpandAsync(answer, CancellationToken.None);

            Assert.That(result.ExpandedRefCount, Is.EqualTo(9));
            Assert.That(CountBlocks(result.Content), Is.EqualTo(1));
            Assert.That(result.Content, Does.Contain("File: src\\Program.cs, lines 72-80"));
            Assert.That(result.Content, Does.EndWith("line 80\n````"));
            Assert.That(result.Content, Does.Not.Contain("\n- "), "list bullets between grouped markers are dropped");
        }

        [Test]
        public async Task Expand_MarkersWithGap_RendersSeparateBlocks()
        {
            var fileSystem = new InMemoryFileSystem();
            WriteFile(fileSystem, 30);

            var ledger = new ReadLedger();
            ledger.Add(new ReadRecord(RelativePath, 1, 30, AbsolutePath));

            var result = await CreateExpander(ledger, fileSystem).ExpandAsync("@src\\Program.cs:10\n@src\\Program.cs:20", CancellationToken.None);

            Assert.That(result.ExpandedRefCount, Is.EqualTo(2));
            Assert.That(CountBlocks(result.Content), Is.EqualTo(2));
            Assert.That(result.Content, Does.Contain("File: src\\Program.cs, lines 10-10\n````csharp\nline 10\n"));
            Assert.That(result.Content, Does.Contain("File: src\\Program.cs, lines 20-20\n````csharp\nline 20\n"));
        }

        [Test]
        public async Task Expand_MarkersInDescendingOrderWithGap_KeepAnswerOrder()
        {
            var fileSystem = new InMemoryFileSystem();
            WriteFile(fileSystem, 30);

            var ledger = new ReadLedger();
            ledger.Add(new ReadRecord(RelativePath, 1, 30, AbsolutePath));

            var result = await CreateExpander(ledger, fileSystem).ExpandAsync("- @src\\Program.cs:20\n- @src\\Program.cs:5", CancellationToken.None);

            Assert.That(result.ExpandedRefCount, Is.EqualTo(2));
            Assert.That(CountBlocks(result.Content), Is.EqualTo(2));
            int first = result.Content.IndexOf("lines 20-20", System.StringComparison.Ordinal);
            int second = result.Content.IndexOf("lines 5-5", System.StringComparison.Ordinal);
            Assert.That(first, Is.GreaterThanOrEqualTo(0));
            Assert.That(second, Is.GreaterThan(first), "blocks keep the order of the answer");
            Assert.That(result.Content, Does.Contain("\n- File: src\\Program.cs, lines 5-5"), "the bullet of a separate item is kept");
        }

        [Test]
        public async Task Expand_AdjacentMarkersInDescendingOrder_RendersOneBlock()
        {
            var fileSystem = new InMemoryFileSystem();
            WriteFile(fileSystem, 30);

            var ledger = new ReadLedger();
            ledger.Add(new ReadRecord(RelativePath, 1, 30, AbsolutePath));

            var result = await CreateExpander(ledger, fileSystem).ExpandAsync("@src\\Program.cs:21\n@src\\Program.cs:20", CancellationToken.None);

            Assert.That(result.ExpandedRefCount, Is.EqualTo(2));
            Assert.That(CountBlocks(result.Content), Is.EqualTo(1));
            Assert.That(result.Content, Does.StartWith("File: src\\Program.cs, lines 20-21\n````csharp\nline 20\nline 21\n"));
        }

        [Test]
        public async Task Expand_MarkersOfDifferentFiles_RendersSeparateBlocks()
        {
            var fileSystem = new InMemoryFileSystem();
            WriteFile(fileSystem, 10);
            fileSystem.WriteAllBytesAsync(@"C:\sol\src\Other.cs", Encoding.UTF8.GetBytes("other 1\nother 2")).Wait();

            var ledger = new ReadLedger();
            ledger.Add(new ReadRecord(RelativePath, 1, 10, AbsolutePath));
            ledger.Add(new ReadRecord(@"src\Other.cs", 1, 2, @"C:\sol\src\Other.cs"));

            var result = await CreateExpander(ledger, fileSystem).ExpandAsync("@src\\Program.cs:1\n@src\\Other.cs:1", CancellationToken.None);

            Assert.That(result.ExpandedRefCount, Is.EqualTo(2));
            Assert.That(CountBlocks(result.Content), Is.EqualTo(2));
            Assert.That(result.Content, Does.Contain("File: src\\Program.cs, lines 1-1"));
            Assert.That(result.Content, Does.Contain("File: src\\Other.cs, lines 1-1"));
        }

        [Test]
        public async Task Expand_MarkersSeparatedByProse_RendersSeparateBlocks()
        {
            var fileSystem = new InMemoryFileSystem();
            WriteFile(fileSystem, 20);

            var ledger = new ReadLedger();
            ledger.Add(new ReadRecord(RelativePath, 1, 20, AbsolutePath));

            var result = await CreateExpander(ledger, fileSystem).ExpandAsync(
                "@src\\Program.cs:1-5\nThe next range:\n@src\\Program.cs:6-10", CancellationToken.None);

            Assert.That(result.ExpandedRefCount, Is.EqualTo(2));
            Assert.That(CountBlocks(result.Content), Is.EqualTo(2));
            Assert.That(result.Content, Does.Contain("The next range:"));
            Assert.That(result.Content, Does.Contain("File: src\\Program.cs, lines 1-5"));
            Assert.That(result.Content, Does.Contain("File: src\\Program.cs, lines 6-10"));
        }

        [Test]
        public async Task Expand_MarkerWithAdjacentRanges_RendersOneBlock()
        {
            var fileSystem = new InMemoryFileSystem();
            WriteFile(fileSystem, 30);

            var ledger = new ReadLedger();
            ledger.Add(new ReadRecord(RelativePath, 1, 30, AbsolutePath));

            var result = await CreateExpander(ledger, fileSystem).ExpandAsync("@src\\Program.cs:10-20,21-30", CancellationToken.None);

            Assert.That(result.ExpandedRefCount, Is.EqualTo(1));
            Assert.That(CountBlocks(result.Content), Is.EqualTo(1));
            Assert.That(result.Content, Does.StartWith("File: src\\Program.cs, lines 10-30\n````csharp\nline 10\n"));
            Assert.That(result.Content, Does.EndWith("line 30\n````"));
        }

        [Test]
        public async Task Expand_RepeatedMarker_SaysShownAbove()
        {
            var fileSystem = new InMemoryFileSystem();
            WriteFile(fileSystem, 20);

            var ledger = new ReadLedger();
            ledger.Add(new ReadRecord(RelativePath, 1, 20, AbsolutePath));

            var result = await CreateExpander(ledger, fileSystem).ExpandAsync(
                "@src\\Program.cs:10-20\nAs noted earlier:\n@src\\Program.cs:10-20", CancellationToken.None);

            Assert.That(result.ExpandedRefCount, Is.EqualTo(2));
            Assert.That(result.UnresolvedRefCount, Is.EqualTo(0));
            Assert.That(CountBlocks(result.Content), Is.EqualTo(1));
            Assert.That(result.Content, Does.Contain("File: src\\Program.cs, lines 10-20 (shown above)"));
        }

        [Test]
        public async Task Expand_PartlyRepeatedMarker_RendersOnlyNewLines()
        {
            var fileSystem = new InMemoryFileSystem();
            WriteFile(fileSystem, 30);

            var ledger = new ReadLedger();
            ledger.Add(new ReadRecord(RelativePath, 1, 30, AbsolutePath));

            var result = await CreateExpander(ledger, fileSystem).ExpandAsync(
                "@src\\Program.cs:10-20\nAs noted earlier:\n@src\\Program.cs:15-25", CancellationToken.None);

            Assert.That(result.ExpandedRefCount, Is.EqualTo(2));
            Assert.That(CountBlocks(result.Content), Is.EqualTo(2));
            Assert.That(result.Content, Does.Contain("File: src\\Program.cs, lines 21-25\n````csharp\nline 21\n"));
            Assert.That(result.Content, Does.EndWith("line 25\n````"));
        }

        [Test]
        public async Task Expand_UnresolvedMarkerInsideRun_KeepsItAndSplitsTheGroup()
        {
            var fileSystem = new InMemoryFileSystem();
            WriteFile(fileSystem, 10);

            var ledger = new ReadLedger();
            ledger.Add(new ReadRecord(RelativePath, 1, 10, AbsolutePath));

            var result = await CreateExpander(ledger, fileSystem).ExpandAsync(
                "@src\\Program.cs:1\n@missing.cs:1\n@src\\Program.cs:2", CancellationToken.None);

            Assert.That(result.ExpandedRefCount, Is.EqualTo(2));
            Assert.That(result.UnresolvedRefCount, Is.EqualTo(1));
            Assert.That(result.UnresolvedRefs, Is.EqualTo(new[] { "@missing.cs:1" }));
            Assert.That(result.Content, Does.Contain("@missing.cs:1"));
            Assert.That(CountBlocks(result.Content), Is.EqualTo(2));
            Assert.That(result.Content, Does.Contain("File: src\\Program.cs, lines 1-1"));
            Assert.That(result.Content, Does.Contain("File: src\\Program.cs, lines 2-2"));
        }
    }
}
