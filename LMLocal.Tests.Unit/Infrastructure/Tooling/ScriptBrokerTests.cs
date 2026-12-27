using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Scripting;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Tooling
{
    /// <summary>
    /// Tests of <see cref="ScriptBroker"/>: what a script may read and write, on real folders, including a junction that
    /// leads out of the solution.
    /// </summary>
    [TestFixture]
    public class ScriptBrokerTests
    {
        private string _root;
        private string _solution;
        private string _outside;
        private string _logs;
        private string _scratch;
        private ScriptBroker _broker;
        private int _id;

        [SetUp]
        public void SetUp()
        {
            _root = Path.Combine(Path.GetTempPath(), "lmlocal-broker-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            _solution = Path.Combine(_root, "sln");
            _outside = Path.Combine(_root, "outside");
            _logs = Path.Combine(_root, "logs");
            _scratch = Path.Combine(_root, "scratch");

            Directory.CreateDirectory(Path.Combine(_solution, "src"));
            Directory.CreateDirectory(Path.Combine(_solution, "obj"));
            Directory.CreateDirectory(_outside);
            Directory.CreateDirectory(_logs);
            File.WriteAllText(Path.Combine(_solution, "src", "a.cs"), "class A {}");
            File.WriteAllText(Path.Combine(_solution, "obj", "gen.cs"), "gen");
            File.WriteAllText(Path.Combine(_solution, "big.txt"), string.Join("\n", Enumerable.Range(1, 2500).Select(i => "line " + i)));
            File.WriteAllText(Path.Combine(_outside, "secret.txt"), "SECRET");
            File.WriteAllText(Path.Combine(_logs, "x.jsonl"), "{\"a\":1}\n{\"a\":2}");

            _broker = CreateBroker(maxTransferBytes: 128L * 1024 * 1024);
        }

        [TearDown]
        public void TearDown()
        {
            _broker?.Dispose();

            foreach (string link in new[] { Path.Combine(_solution, "link"), Path.Combine(_root, "chatlink") })
            {
                if (Directory.Exists(link))
                    Directory.Delete(link);
            }

            if (Directory.Exists(_root))
                Directory.Delete(_root, true);
        }

        private ScriptBroker CreateBroker(long maxTransferBytes, int maxLineChars = 1000000, long maxPageChars = 4L * 1024 * 1024, int maxFoundFiles = 2000)
        {
            return new ScriptBroker(new ScriptBrokerOptions
            {
                SolutionDirectory = _solution,
                ScratchFolder = _scratch,
                ReadFolders = new Dictionary<string, string> { ["logs"] = _logs },
                MaxTransferBytes = maxTransferBytes,
                MaxLineChars = maxLineChars,
                MaxPageChars = maxPageChars,
                MaxFoundFiles = maxFoundFiles
            });
        }

        private ScriptReplyMessage Call(string call, params string[] args)
        {
            return _broker.Handle(new ScriptCallMessage { Id = ++_id, Call = call, Arguments = args.ToList() });
        }

        [Test]
        public void ReadAllText_FileInsideSolution_ReturnsText()
        {
            ScriptReplyMessage reply = Call("solution.read_all_text", "src/a.cs");

            Assert.That(reply.Ok, Is.True, reply.Error);
            Assert.That(reply.Value, Is.EqualTo("class A {}"));
        }

        [TestCase("../outside/secret.txt")]
        [TestCase("logs:../outside/secret.txt")]
        public void ReadAllText_PathLeavingTheRoot_IsRejected(string path)
        {
            string call = path.StartsWith("logs:", StringComparison.Ordinal) ? "files.read_all_text" : "solution.read_all_text";

            ScriptReplyMessage reply = Call(call, path);

            Assert.That(reply.Ok, Is.False);
        }

        [Test]
        public void ReadAllText_AbsolutePathOutside_IsRejected()
        {
            ScriptReplyMessage reply = Call("solution.read_all_text", Path.Combine(_outside, "secret.txt"));

            Assert.That(reply.Ok, Is.False);
        }

        [Test]
        public void ReadAllText_ThroughJunctionLeadingOutside_IsRejected()
        {
            CreateJunction(Path.Combine(_solution, "link"), _outside);

            ScriptReplyMessage read = Call("solution.read_all_text", "link/secret.txt");
            ScriptReplyMessage exists = Call("solution.exists", "link/secret.txt");

            Assert.That(read.Ok, Is.False);
            Assert.That(read.Value, Is.Null);
            Assert.That(exists.Found, Is.False);
        }

        [Test]
        public void FindFiles_SkipsBuildFoldersAndJunctions()
        {
            CreateJunction(Path.Combine(_solution, "link"), _outside);
            File.WriteAllText(Path.Combine(_outside, "leak.cs"), "x");

            ScriptReplyMessage all = Call("solution.find_files", "**/*.cs");
            ScriptReplyMessage byName = Call("solution.find_files", "*.txt");

            Assert.That(all.Entries.Select(e => e.Path), Is.EqualTo(new[] { "src/a.cs" }));
            Assert.That(byName.Entries.Select(e => e.Path), Is.EqualTo(new[] { "big.txt" }));
        }

        [Test]
        public void Files_Alias_ReadsAndFindsAndDescribes()
        {
            ScriptReplyMessage read = Call("files.read_all_text", "logs:x.jsonl");
            ScriptReplyMessage found = Call("files.find_files", "logs:*.jsonl");
            ScriptReplyMessage info = Call("files.get_info", "logs:x.jsonl");
            ScriptReplyMessage unknown = Call("files.read_all_text", "nope:x.jsonl");

            Assert.That(read.Ok, Is.True, read.Error);
            Assert.That(found.Entries.Select(e => e.Path), Is.EqualTo(new[] { "logs:x.jsonl" }));
            Assert.That(info.Size, Is.EqualTo(15));
            Assert.That(unknown.Ok, Is.False);
        }

        [Test]
        public void ReadLines_ByPages_ReturnsEveryLineOnce()
        {
            ScriptReplyMessage first = Call("solution.read_lines", "big.txt", "0", "1000");
            ScriptReplyMessage second = Call("solution.read_lines", "big.txt", "1000", "1000");
            ScriptReplyMessage last = Call("solution.read_lines", "big.txt", "2000", "1000");
            ScriptReplyMessage tail = Call("solution.read_tail_lines", "big.txt", "3");

            Assert.That(first.Lines.Count, Is.EqualTo(1000));
            Assert.That(first.EndOfStream, Is.False);
            Assert.That(second.Lines[0], Is.EqualTo("line 1001"));
            Assert.That(last.Lines.Count, Is.EqualTo(500));
            Assert.That(last.EndOfStream, Is.True);
            Assert.That(tail.Lines, Is.EqualTo(new[] { "line 2498", "line 2499", "line 2500" }));
        }

        [Test]
        public void ReadAllText_ReadFolderOverTheChatFolder_ReadsOnlyItsLogs()
        {
            string chat = Path.Combine(_root, "LMLocalChat");
            Directory.CreateDirectory(Path.Combine(chat, "ChatHistory"));
            File.WriteAllText(Path.Combine(chat, "providers.json"), "KEY");
            File.WriteAllText(Path.Combine(chat, "ChatHistory", "s.jsonl"), "{}");
            _broker.Dispose();
            _broker = new ScriptBroker(new ScriptBrokerOptions
            {
                SolutionDirectory = _solution,
                ScratchFolder = _scratch,
                ReadFolders = new Dictionary<string, string> { ["chat"] = chat },
                ProtectedFolder = chat
            });

            ScriptReplyMessage keys = Call("files.read_all_text", "chat:providers.json");
            ScriptReplyMessage log = Call("files.read_all_text", "chat:ChatHistory/s.jsonl");

            Assert.That(keys.Ok, Is.False);
            Assert.That(keys.Error, Does.Contain("provider and MCP keys"));
            Assert.That(log.Ok, Is.True, log.Error);
        }

        [Test]
        public void ReadLines_LineOverTheLimit_IsRefusedWithItsNumber()
        {
            File.WriteAllText(Path.Combine(_solution, "long.txt"), "short\n" + new string('x', 50) + "\nend");
            _broker.Dispose();
            _broker = CreateBroker(128L * 1024 * 1024, maxLineChars: 10);

            ScriptReplyMessage reply = Call("solution.read_lines", "long.txt", "0", "100");

            Assert.That(reply.Ok, Is.False);
            Assert.That(reply.Error, Does.Contain("Line 2").And.Contain("50 characters"));
        }

        [Test]
        public void ReadLines_PageOverTheCharLimit_EndsEarlyAndTheNextPageContinues()
        {
            _broker.Dispose();
            _broker = CreateBroker(128L * 1024 * 1024, maxPageChars: 100);

            ScriptReplyMessage first = Call("solution.read_lines", "big.txt", "0", "1000");
            ScriptReplyMessage second = Call("solution.read_lines", "big.txt", first.Lines.Count.ToString(), "1000");

            Assert.That(first.Lines.Count, Is.LessThan(20));
            Assert.That(first.EndOfStream, Is.False);
            Assert.That(second.Lines[0], Is.EqualTo("line " + (first.Lines.Count + 1)));
        }

        [Test]
        public void ReadTailLines_LineOverTheLimit_IsRefused()
        {
            File.WriteAllText(Path.Combine(_solution, "long.txt"), "a\n" + new string('x', 50));
            _broker.Dispose();
            _broker = CreateBroker(128L * 1024 * 1024, maxLineChars: 10);

            ScriptReplyMessage reply = Call("solution.read_tail_lines", "long.txt", "2");

            Assert.That(reply.Ok, Is.False);
            Assert.That(reply.Error, Does.Contain("50 characters"));
        }

        [Test]
        public void Handle_StoppedRun_EndsALongSkip()
        {
            using (var stop = new System.Threading.CancellationTokenSource())
            {
                stop.Cancel();
                var call = new ScriptCallMessage { Id = 1, Call = "solution.read_lines", Arguments = new List<string> { "big.txt", "2048", "10" } };

                Assert.Throws<OperationCanceledException>(() => _broker.Handle(call, stop.Token));
            }
        }

        [TestCase("a\nb\nc", 2, "b\nc")]
        [TestCase("a\nb\nc\n", 2, "b\nc")]
        [TestCase("a\r\nb\r\nc\r\n", 2, "b\nc")]
        [TestCase("a\nb", 5, "a\nb")]
        [TestCase("", 3, "")]
        [TestCase("﻿first\nsecond", 2, "first\nsecond")]
        public void FindTailStart_ReturnsTheLastLines(string content, int wanted, string expected)
        {
            byte[] bytes = new System.Text.UTF8Encoding(false).GetBytes(content);

            using (var stream = new MemoryStream(bytes))
            {
                stream.Position = ScriptBroker.FindTailStart(stream, wanted);
                var lines = new List<string>();
                using (var reader = new StreamReader(stream, System.Text.Encoding.UTF8, true))
                {
                    string line;
                    while ((line = reader.ReadLine()) != null)
                        lines.Add(line);
                }

                Assert.That(string.Join("\n", lines), Is.EqualTo(expected));
            }
        }

        [Test]
        public void FindTailStart_LargeFile_FindsTheTailAcrossChunks()
        {
            var text = new System.Text.StringBuilder();
            for (int i = 1; i <= 50000; i++)
                text.Append("line ").Append(i).Append('\n');

            using (var stream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(text.ToString())))
            {
                long start = ScriptBroker.FindTailStart(stream, 2);
                stream.Position = start;
                string tail = new StreamReader(stream).ReadToEnd();

                Assert.That(tail, Is.EqualTo("line 49999\nline 50000\n"));
            }
        }

        [Test]
        public void Scratch_WriteAppendDelete_LeavesNoTemporaryFiles()
        {
            Assert.That(Call("scratch.write_all_text", "r.txt", "hello").Ok, Is.True);
            Assert.That(Call("scratch.write_all_text", "r.txt", "hello2").Ok, Is.True);
            Assert.That(Call("scratch.append_all_text", "r.txt", "+more").Ok, Is.True);

            Assert.That(File.ReadAllText(Path.Combine(_scratch, "r.txt")), Is.EqualTo("hello2+more"));
            Assert.That(_broker.ScratchWritten, Is.EqualTo(new[] { "scratch:r.txt" }));

            Assert.That(Call("scratch.delete", "r.txt").Ok, Is.True);
            Assert.That(Directory.GetFiles(_scratch), Is.Empty);
        }

        [TestCase("solution.write_all_text", "src/a.cs")]
        [TestCase("files.write_all_text", "logs:x.jsonl")]
        [TestCase("scratch.write_all_text", "a/b.txt")]
        [TestCase("scratch.write_all_text", "../escape.txt")]
        public void Write_OutsideScratchOrBadName_IsRejected(string call, string path)
        {
            ScriptReplyMessage reply = Call(call, path, "x");

            Assert.That(reply.Ok, Is.False);
        }

        [Test]
        public void ReadAllText_OverTransferLimit_IsRejected()
        {
            _broker.Dispose();
            _broker = CreateBroker(maxTransferBytes: 10000);

            ScriptReplyMessage reply = Call("solution.read_all_text", "big.txt");

            Assert.That(reply.Ok, Is.False);
        }

        [Test]
        public void Solution_WithoutOpenSolution_ExplainsIt()
        {
            using (var broker = new ScriptBroker(new ScriptBrokerOptions { ScratchFolder = _scratch }))
            {
                ScriptReplyMessage reply = broker.Handle(new ScriptCallMessage { Id = 1, Call = "solution.read_all_text", Arguments = new List<string> { "a" } });

                Assert.That(reply.Ok, Is.False);
                Assert.That(reply.Error, Does.Contain("No solution"));
            }
        }

        [Test]
        public void Scratch_NamesAndReads_WorkWithAndWithoutThePrefix()
        {
            Assert.That(Call("scratch.write_all_text", "a.txt", "one").Ok, Is.True);
            Assert.That(Call("scratch.write_all_text", "scratch:b.txt", "two").Ok, Is.True, "a name copied from scratch_written is accepted");

            ScriptReplyMessage found = Call("scratch.find_files", "*");
            ScriptReplyMessage byName = Call("scratch.read_all_text", "a.txt");
            ScriptReplyMessage byPrefix = Call("scratch.read_all_text", "scratch:a.txt");
            ScriptReplyMessage info = Call("scratch.get_info", "a.txt");

            Assert.That(found.Entries.Select(e => e.Path), Is.EqualTo(new[] { "a.txt", "b.txt" }));
            Assert.That(byName.Value, Is.EqualTo("one"));
            Assert.That(byPrefix.Ok, Is.True, byPrefix.Error);
            Assert.That(byPrefix.Value, Is.EqualTo("one"));
            Assert.That(File.ReadAllText(Path.Combine(_scratch, "b.txt")), Is.EqualTo("two"));
            Assert.That(info.Value, Is.EqualTo("a.txt"));
            Assert.That(_broker.ScratchWritten, Is.EqualTo(new[] { "scratch:a.txt", "scratch:b.txt" }), "the result of the run keeps the prefix, without doubling it");
        }

        [Test]
        public void FindFiles_Scratch_HidesTemporaryFilesButNotDotNames()
        {
            Directory.CreateDirectory(_scratch);
            File.WriteAllText(Path.Combine(_scratch, ScriptScratch.NewTemporaryName()), "x");
            File.WriteAllText(Path.Combine(_scratch, "kept.txt"), "y");
            Assert.That(Call("scratch.write_all_text", ".data", "z").Ok, Is.True);

            ScriptReplyMessage found = Call("scratch.find_files", "*");

            Assert.That(found.Entries.Select(e => e.Path), Is.EquivalentTo(new[] { "kept.txt", ".data" }));
        }

        [Test]
        public void WriteScratch_DotNames_CountAgainstTheFileLimit()
        {
            _broker.Dispose();
            _broker = new ScriptBroker(new ScriptBrokerOptions { ScratchFolder = _scratch, MaxTransferBytes = 1024, MaxScratchFiles = 2 });
            Directory.CreateDirectory(_scratch);
            File.WriteAllText(Path.Combine(_scratch, ScriptScratch.NewTemporaryName()), "x");

            Assert.That(Call("scratch.write_all_text", ".a", "1").Ok, Is.True);
            Assert.That(Call("scratch.write_all_text", ".b", "2").Ok, Is.True);
            ScriptReplyMessage third = Call("scratch.write_all_text", ".c", "3");

            Assert.That(third.Ok, Is.False);
            Assert.That(third.Error, Does.Contain("2 files"));
        }

        [Test]
        public void WriteScratch_TemporaryFileName_IsRefused()
        {
            ScriptReplyMessage reply = Call("scratch.write_all_text", ".0123456789abcdef0123456789abcdef.tmp", "x");

            Assert.That(reply.Ok, Is.False);
            Assert.That(reply.Error, Does.Contain("reserved"));
        }

        [Test]
        public void ReadTailLines_EmptyLines_SpendTheirLineBreaks()
        {
            File.WriteAllText(Path.Combine(_solution, "empty-lines.txt"), new string('\n', 1000));
            _broker.Dispose();
            _broker = CreateBroker(maxTransferBytes: 500);

            ScriptReplyMessage reply = Call("solution.read_tail_lines", "empty-lines.txt", "1000");

            Assert.That(reply.Ok, Is.False, "1000 lines cost their 1000 line breaks, like ReadLines counts them");
            Assert.That(reply.Error, Does.Contain("limit of 500"));
        }

        [Test]
        public void ReadLines_ContinuesAfterAScratchWrite_FromTheNewContent()
        {
            string content = string.Join("\n", Enumerable.Range(1, 2500).Select(i => "line " + i));
            Assert.That(Call("scratch.write_all_text", "big.txt", content).Ok, Is.True);

            ScriptReplyMessage first = Call("scratch.read_lines", "big.txt", "0", "1000");
            ScriptReplyMessage written = Call("scratch.write_all_text", "big.txt", "fresh\nnext");
            ScriptReplyMessage second = Call("scratch.read_lines", "big.txt", "1000", "1000");

            Assert.That(first.Lines.Count, Is.EqualTo(1000));
            Assert.That(written.Ok, Is.True, written.Error);
            Assert.That(second.Ok, Is.True, second.Error);
            Assert.That(second.Lines, Is.Empty, "the rewritten file has no line 1001");
            Assert.That(second.EndOfStream, Is.True);
        }

        [Test]
        public void ReadLines_DeleteDuringARead_FreesTheNameForANewFile()
        {
            string content = string.Join("\n", Enumerable.Range(1, 2500).Select(i => "line " + i));
            Assert.That(Call("scratch.write_all_text", "big.txt", content).Ok, Is.True);

            ScriptReplyMessage first = Call("scratch.read_lines", "big.txt", "0", "1000");
            ScriptReplyMessage deleted = Call("scratch.delete", "big.txt");
            ScriptReplyMessage written = Call("scratch.write_all_text", "big.txt", "fresh");
            ScriptReplyMessage again = Call("scratch.read_lines", "big.txt", "0", "1000");

            Assert.That(first.Lines.Count, Is.EqualTo(1000));
            Assert.That(deleted.Ok, Is.True, deleted.Error);
            Assert.That(written.Ok, Is.True, written.Error);
            Assert.That(again.Lines, Is.EqualTo(new[] { "fresh" }));
            Assert.That(again.EndOfStream, Is.True);
        }

        [Test]
        public void ReadLines_MoreOpenFilesThanTheLimit_KeepsReadingFromTheOffset()
        {
            int count = ScriptBroker.MaxOpenCursors + 4;
            string content = string.Join("\n", Enumerable.Range(1, 2500).Select(i => "line " + i));

            for (int i = 0; i < count; i++)
                File.WriteAllText(Path.Combine(_solution, "log" + i + ".txt"), content);

            for (int i = 0; i < count; i++)
                Assert.That(Call("solution.read_lines", "log" + i + ".txt", "0", "1000").Lines.Count, Is.EqualTo(1000), "page 1 of log" + i);

            ScriptReplyMessage second = Call("solution.read_lines", "log0.txt", "1000", "1000");

            Assert.That(second.Lines.Count, Is.EqualTo(1000));
            Assert.That(second.Lines[0], Is.EqualTo("line 1001"));
        }

        [Test]
        public void FindFiles_ReadFolderOverTheChatFolder_ShowsOnlyLogFiles()
        {
            string chat = Path.Combine(_root, "LMLocalChat");
            Directory.CreateDirectory(Path.Combine(chat, "ChatHistory"));
            Directory.CreateDirectory(Path.Combine(chat, "EBWebView", "Default"));
            File.WriteAllText(Path.Combine(chat, "providers.json"), "KEY");
            File.WriteAllText(Path.Combine(chat, "mcp.json"), "KEY");
            File.WriteAllText(Path.Combine(chat, "EBWebView", "Default", "Cookies"), "cookie");
            File.WriteAllText(Path.Combine(chat, "ChatHistory", "s.jsonl"), "{}");
            _broker.Dispose();
            _broker = new ScriptBroker(new ScriptBrokerOptions
            {
                SolutionDirectory = _solution,
                ScratchFolder = _scratch,
                ReadFolders = new Dictionary<string, string> { ["chat"] = chat },
                ProtectedFolder = chat
            });

            ScriptReplyMessage found = Call("files.find_files", "chat:*");

            Assert.That(found.Ok, Is.True, found.Error);
            Assert.That(found.Entries.Select(e => e.Path), Is.EqualTo(new[] { "chat:ChatHistory/s.jsonl" }));
        }

        [Test]
        public void FindFiles_RootReachingTheChatFolderThroughAJunction_ShowsNoKeys()
        {
            string chat = Path.Combine(_root, "LMLocalChat");
            Directory.CreateDirectory(chat);
            File.WriteAllText(Path.Combine(chat, "providers.json"), "KEY");
            string link = Path.Combine(_root, "chatlink");
            CreateJunction(link, chat);
            _broker.Dispose();
            _broker = new ScriptBroker(new ScriptBrokerOptions
            {
                ScratchFolder = _scratch,
                ReadFolders = new Dictionary<string, string> { ["chat"] = link },
                ProtectedFolder = chat
            });

            ScriptReplyMessage found = Call("files.find_files", "*");

            Assert.That(found.Ok, Is.True, found.Error);
            Assert.That(found.Entries, Is.Empty);
        }

        [Test]
        public void FindFiles_MoreFilesThanTheLimit_ReturnsTheNewest()
        {
            for (int i = 0; i < 6; i++)
            {
                string path = Path.Combine(_solution, "old" + i + ".txt");
                File.WriteAllText(path, "x");
                File.SetLastWriteTimeUtc(path, new DateTime(2030, 1, 1, 8, 0, 0, DateTimeKind.Utc).AddHours(i));
            }

            _broker.Dispose();
            _broker = CreateBroker(128L * 1024 * 1024, maxFoundFiles: 3);

            ScriptReplyMessage found = Call("solution.find_files", "*.txt");

            Assert.That(found.Entries.Select(e => e.Path), Is.EqualTo(new[] { "old5.txt", "old4.txt", "old3.txt" }));
        }

        [Test]
        public void FindFiles_ReadFolderOverTheParentOfTheChatFolder_ShowsNoKeys()
        {
            string chat = Path.Combine(_root, "LMLocalChat");
            Directory.CreateDirectory(Path.Combine(chat, "ChatHistory"));
            Directory.CreateDirectory(Path.Combine(chat, "WebViewData"));
            File.WriteAllText(Path.Combine(chat, "providers.json"), "KEY");
            File.WriteAllText(Path.Combine(chat, "WebViewData", "Cookies"), "cookie");
            File.WriteAllText(Path.Combine(chat, "ChatHistory", "s.jsonl"), "{}");
            _broker.Dispose();
            _broker = new ScriptBroker(new ScriptBrokerOptions
            {
                ScratchFolder = _scratch,
                ReadFolders = new Dictionary<string, string> { ["all"] = _root },
                ProtectedFolder = chat
            });

            ScriptReplyMessage found = Call("files.find_files", "all:**");
            string[] paths = found.Entries.Select(entry => entry.Path).ToArray();

            Assert.That(found.Ok, Is.True, found.Error);
            Assert.That(paths, Does.Contain("all:LMLocalChat/ChatHistory/s.jsonl"));
            Assert.That(paths, Does.Not.Contain("all:LMLocalChat/providers.json"));
            Assert.That(paths, Does.Not.Contain("all:LMLocalChat/WebViewData/Cookies"));
        }

        [Test]
        public void Handle_CancelledDuringTheSkip_ClosesTheFileAtOnce()
        {
            string path = Path.Combine(_solution, "big.txt");
            using (var stop = new System.Threading.CancellationTokenSource())
            {
                int checks = 0;
                bool cancelledDuringTheSkip = false;
                _broker.ReadCheckpoint = () =>
                {
                    if (++checks == 2)
                    {
                        cancelledDuringTheSkip = true;
                        stop.Cancel();
                    }
                };
                var call = new ScriptCallMessage { Id = 1, Call = "solution.read_lines", Arguments = new List<string> { "big.txt", "2048", "10" } };

                Assert.Throws<OperationCanceledException>(() => _broker.Handle(call, stop.Token));

                Assert.That(cancelledDuringTheSkip, Is.True, "the cancellation happened at the checkpoint of the skip, after the file was opened");
                AssertFileIsFree(path);

                _broker.ReadCheckpoint = null;
                ScriptReplyMessage next = Call("solution.read_lines", "big.txt", "0", "5");
                Assert.That(next.Ok, Is.True, next.Error);
            }
        }

        [Test]
        public void Handle_CancelledWhileReadingAPage_ClosesTheFileAtOnce()
        {
            string path = Path.Combine(_solution, "big.txt");
            using (var stop = new System.Threading.CancellationTokenSource())
            {
                int checks = 0;
                _broker.ReadCheckpoint = () =>
                {
                    if (++checks == 2)
                        stop.Cancel();
                };
                var call = new ScriptCallMessage { Id = 1, Call = "solution.read_lines", Arguments = new List<string> { "big.txt", "0", "1000" } };

                Assert.Throws<OperationCanceledException>(() => _broker.Handle(call, stop.Token));

                Assert.That(checks, Is.GreaterThanOrEqualTo(2), "the page read reached its checkpoint after the file was opened");
                AssertFileIsFree(path);

                _broker.ReadCheckpoint = null;
                ScriptReplyMessage next = Call("solution.read_lines", "big.txt", "0", "10");
                Assert.That(next.Ok, Is.True, next.Error);
                Assert.That(next.Lines[0], Is.EqualTo("line 1"), "the cancelled read left no cursor behind");
            }
        }

        [Test]
        public void ReadLines_FailureAfterTheCursorWasRegistered_ClosesTheFileAtOnce()
        {
            string path = Path.Combine(_solution, "big.txt");
            _broker.Dispose();
            _broker = CreateBroker(maxTransferBytes: 100);

            ScriptReplyMessage first = Call("solution.read_lines", "big.txt", "0", "5");
            Assert.That(first.Ok, Is.True, first.Error);

            ScriptReplyMessage second = Call("solution.read_lines", "big.txt", "5", "100");
            Assert.That(second.Ok, Is.False);
            Assert.That(second.Error, Does.Contain("limit"));

            AssertFileIsFree(path);
        }

        [Test]
        public void FindTailStart_CancelledToken_EndsTheRead()
        {
            using (var stream = new MemoryStream(new byte[200 * 1024]))
            using (var stop = new System.Threading.CancellationTokenSource())
            {
                stop.Cancel();

                Assert.Throws<OperationCanceledException>(() => ScriptBroker.FindTailStart(stream, 2, stop.Token));
            }
        }

        [TestCase("solution.read_all_text", "")]
        [TestCase("files.read_all_text", "drive:")]
        public void ReadAllText_RootIsADriveRoot_ReadsTheFile(string call, string prefix)
        {
            string drive = Path.GetPathRoot(_solution);
            string relative = Path.Combine(_solution, "src", "a.cs").Substring(drive.Length).Replace('\\', '/');
            _broker.Dispose();
            _broker = new ScriptBroker(new ScriptBrokerOptions
            {
                SolutionDirectory = drive,
                ScratchFolder = _scratch,
                ReadFolders = new Dictionary<string, string> { ["drive"] = drive }
            });

            // "C:" without a separator means the current folder of the drive, so the current folder must not be its root here.
            string current = Environment.CurrentDirectory;
            Environment.CurrentDirectory = _outside;
            try
            {
                ScriptReplyMessage reply = Call(call, prefix + relative);

                Assert.That(reply.Ok, Is.True, reply.Error);
                Assert.That(reply.Value, Is.EqualTo("class A {}"));
            }
            finally
            {
                Environment.CurrentDirectory = current;
            }
        }

        [Test]
        public void RealPathOfDirectory_DriveRoot_KeepsItsSeparator()
        {
            string drive = Path.GetPathRoot(_solution);

            Assert.That(RealPath.OfDirectory(drive), Is.EqualTo(drive).IgnoreCase);
        }

        private static void AssertFileIsFree(string path)
        {
            using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
            {
            }
        }

        private static void CreateJunction(string link, string target)
        {
            var info = new ProcessStartInfo("cmd.exe", "/c mklink /J \"" + link + "\" \"" + target + "\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using (Process process = Process.Start(info))
                process.WaitForExit();

            if (!Directory.Exists(link))
                Assert.Ignore("A junction could not be created on this machine.");
        }
    }
}
