using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using LMLocal.ScriptHost.Api;
using LMLocal.ScriptHost.Protocol;
using Newtonsoft.Json;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Tooling
{
    /// <summary>
    /// Tests of the read calls of the script process: a file is read page by page from the host, and a read the script leaves
    /// on the way is closed.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class ScriptHostReadLinesTests
    {
        private const int PageSize = 1000;

        [TestCase(0)]
        [TestCase(3)]
        [TestCase(PageSize)]
        [TestCase(PageSize + 500)]
        [TestCase(PageSize * 2)]
        public void ReadLines_ReturnsEveryLine_IncludingThePageThatEndsTheFile(int count)
        {
            List<string> file = Enumerable.Range(1, count).Select(i => "line " + i).ToList();
            FakeHost host = FakeHost.Serving(file);

            List<string> lines = Files.ReadLines("data:log.txt").ToList();

            Assert.That(lines, Is.EqualTo(file));
            Assert.That(host.Offsets, Is.EqualTo(Enumerable.Range(0, Math.Max(1, (count + PageSize - 1) / PageSize)).Select(page => page * PageSize)),
                "One call per page, and none after the page marked as the end of the file");
        }

        [Test]
        public void ReadLines_EmptyPageWithoutEndMark_Stops()
        {
            FakeHost host = FakeHost.Answering(call => new BrokerReply { Lines = new List<string>(), EndOfStream = false });

            Assert.That(Scratch.ReadLines("x.txt").ToList(), Is.Empty);
            Assert.That(host.Offsets, Is.EqualTo(new[] { 0 }));
        }

        [Test]
        public void ReadLines_TakeFirst_ReadsOnlyThePagesItNeeds()
        {
            List<string> file = Enumerable.Range(1, PageSize * 3).Select(i => "line " + i).ToList();
            FakeHost host = FakeHost.Serving(file);

            List<string> lines = Solution.ReadLines("a.cs").Take(PageSize + 1).ToList();

            Assert.That(lines.Last(), Is.EqualTo("line " + (PageSize + 1)));
            Assert.That(host.Offsets, Is.EqualTo(new[] { 0, PageSize }));
        }

        [TestCase(40, new[] { "40" })]
        [TestCase(PageSize, new[] { "1000" })]
        [TestCase(PageSize + 1, new[] { "1000", "1" })]
        public void ReadLines_WithACount_AsksForNoMoreLinesAndClosesTheRead(int count, string[] sizes)
        {
            FakeHost host = FakeHost.Serving(Enumerable.Range(1, PageSize * 3).Select(i => "line " + i).ToList());

            List<string> lines = Files.ReadLines("data:log.txt", count).ToList();

            Assert.That(lines, Has.Count.EqualTo(count));
            Assert.That(lines.Last(), Is.EqualTo("line " + count));
            Assert.That(host.Received.Where(call => call.Call == "files.read_lines").Select(call => call.Arguments[2]), Is.EqualTo(sizes));
            Assert.That(host.Calls.Last(), Is.EqualTo("files.close_lines"));
        }

        [Test]
        public void ReadLines_WithACountOverTheFile_ReturnsTheWholeFile()
        {
            FakeHost host = FakeHost.Serving(new List<string> { "a", "b" });

            Assert.That(Solution.ReadLines("a.cs", 40).ToList(), Is.EqualTo(new[] { "a", "b" }));
            Assert.That(host.Calls, Is.EqualTo(new[] { "solution.read_lines" }));
        }

        [TestCase(0)]
        [TestCase(-5)]
        public void ReadLines_WithoutLinesToRead_AsksTheHostForNothing(int count)
        {
            FakeHost host = FakeHost.Serving(new List<string> { "a" });

            Assert.That(Scratch.ReadLines("x.txt", count).ToList(), Is.Empty);
            Assert.That(host.Calls, Is.Empty);
        }

        [Test]
        public void ReadLines_LeftOnTheWay_ClosesTheReadOnTheHost()
        {
            List<string> file = Enumerable.Range(1, PageSize * 3).Select(i => "line " + i).ToList();
            FakeHost host = FakeHost.Serving(file);

            List<string> lines = Solution.ReadLines("a.cs").Take(5).ToList();

            Assert.That(lines.Count, Is.EqualTo(5));
            Assert.That(host.Calls, Is.EqualTo(new[] { "solution.read_lines", "solution.close_lines" }));
            Assert.That(host.Received[1].Arguments, Is.EqualTo(new[] { "a.cs" }));
        }

        [Test]
        public void ReadLines_ReadToTheEnd_SendsNoCloseCall()
        {
            FakeHost host = FakeHost.Serving(Enumerable.Range(1, 10).Select(i => "line " + i).ToList());

            List<string> lines = Solution.ReadLines("a.cs").ToList();

            Assert.That(lines.Count, Is.EqualTo(10));
            Assert.That(host.Calls, Is.EqualTo(new[] { "solution.read_lines" }));
        }

        [TestCase("", new string[0])]
        [TestCase("a", new[] { "a" })]
        [TestCase("a\n", new[] { "a" })]
        [TestCase("\n", new[] { "" })]
        [TestCase("a\n\n", new[] { "a", "" })]
        public void ReadAllLines_EmptyTextAndTrailingBreak_MatchFileReadAllLines(string text, string[] expected)
        {
            FakeHost.Answering(call => new BrokerReply { Value = text });

            Assert.That(Solution.ReadAllLines("a.cs"), Is.EqualTo(expected));
        }

        [Test]
        public void ReadTailLines_NegativeCount_AsksForNoLines()
        {
            FakeHost host = FakeHost.Answering(call => new BrokerReply { Lines = new List<string>() });

            string[] lines = Scratch.ReadTailLines("x.txt", -5);

            Assert.That(lines, Is.Empty);
            Assert.That(host.Received.Single().Arguments, Is.EqualTo(new[] { "x.txt", "0" }));
        }

        [Test]
        public void ReadTailLines_KeepsTheEmptyLastLine()
        {
            FakeHost.Answering(call => new BrokerReply { Lines = new List<string> { "a", "" } });

            Assert.That(Solution.ReadTailLines("a.cs", 2), Is.EqualTo(new[] { "a", "" }));
        }

        /// <summary>Stands in for the host on the broker channel: records each call the script sends and answers it.</summary>
        private sealed class FakeHost : TextReader
        {
            private readonly MemoryStream _sent = new MemoryStream();
            private readonly Func<BrokerCall, BrokerReply> _answer;
            private readonly StreamWriter _output;

            private FakeHost(Func<BrokerCall, BrokerReply> answer)
            {
                _answer = answer;
                _output = new StreamWriter(_sent, new UTF8Encoding(false));
            }

            /// <summary>Offsets the script asked for, one per <c>read_lines</c> call.</summary>
            internal List<int> Offsets { get; } = new List<int>();

            /// <summary>Every call the script sent, in order.</summary>
            internal List<BrokerCall> Received { get; } = new List<BrokerCall>();

            internal IEnumerable<string> Calls => Received.Select(call => call.Call);

            /// <summary>Answers <c>read_lines</c> calls the way the host does: a page from the offset, marked as the end when it reaches the last line.</summary>
            internal static FakeHost Serving(List<string> file)
            {
                return Answering(call =>
                {
                    if (!call.Call.EndsWith(".read_lines", StringComparison.Ordinal))
                        return new BrokerReply();

                    int offset = int.Parse(call.Arguments[1]);
                    int size = int.Parse(call.Arguments[2]);
                    List<string> page = file.Skip(offset).Take(size).ToList();
                    return new BrokerReply { Lines = page, EndOfStream = offset + page.Count >= file.Count };
                });
            }

            internal static FakeHost Answering(Func<BrokerCall, BrokerReply> answer)
            {
                var host = new FakeHost(answer);
                Type channel = typeof(Files).Assembly.GetType("LMLocal.ScriptHost.BrokerChannel", throwOnError: true);
                channel.GetMethod("Initialize", BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, new object[] { host._output, host });
                return host;
            }

            public override string ReadLine()
            {
                string sent = Encoding.UTF8.GetString(_sent.ToArray());
                string last = sent.TrimEnd('\r', '\n').Split('\n').Last().TrimEnd('\r');
                BrokerCall call = JsonConvert.DeserializeObject<BrokerCall>(last);
                Received.Add(call);

                if (call.Call.EndsWith(".read_lines", StringComparison.Ordinal))
                    Offsets.Add(int.Parse(call.Arguments[1]));

                BrokerReply reply = _answer(call);
                reply.Id = call.Id;
                reply.Ok = true;
                return JsonConvert.SerializeObject(reply);
            }
        }
    }
}
