using System;
using System.Linq;
using LMLocal.Application.SubAgents;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Application.SubAgents
{
    /// <summary>Catches an answer that loops: three identical blocks in a row and at least 1500 characters of them.</summary>
    [TestFixture]
    public class RepeatedAnswerDetectorTests
    {
        private static readonly string[] Block = BuildBlock(53);

        [Test]
        public void Add_BlockRepeatedThreeTimes_FiresOnTheThirdCopyOnly()
        {
            var detector = new RepeatedAnswerDetector();
            string copy = string.Join("\n", Block) + "\n";

            Assert.That(detector.Add(copy), Is.False, "the first copy is just text");
            Assert.That(detector.Add(copy), Is.False, "two copies are not a loop yet");
            Assert.That(detector.Fired, Is.False);

            Assert.That(detector.Add(copy), Is.True);
            Assert.That(detector.BlockLines, Is.EqualTo(Block.Length));
            Assert.That(detector.FirstLine, Is.EqualTo(Block[0]));
        }

        [Test]
        public void Add_TextCutMidLine_FiresAsIfItCameInOnePiece()
        {
            var detector = new RepeatedAnswerDetector();
            string text = RepeatCopies(3);
            int thirdCopyStart = text.Length / 3 * 2;
            const int piece = 37;

            Feed(detector, text, 0, thirdCopyStart, piece);

            Assert.That(detector.Fired, Is.False, "the third copy has to arrive in full");

            Feed(detector, text, thirdCopyStart, text.Length, piece);

            Assert.That(detector.Fired, Is.True);
            Assert.That(detector.BlockLines, Is.EqualTo(Block.Length));
            Assert.That(detector.FirstLine, Is.EqualTo(Block[0]));
        }

        [Test]
        public void Add_OrdinaryTextBeforeTheLoop_FiresOnTheLoop()
        {
            var detector = new RepeatedAnswerDetector();
            string copy = string.Join("\n", Block) + "\n";

            Assert.That(detector.Add("Here are the matches I found:\n\n" + copy), Is.False);
            Assert.That(detector.Add(copy), Is.False);
            Assert.That(detector.Add(copy), Is.True);
            Assert.That(detector.BlockLines, Is.EqualTo(Block.Length));
        }

        [Test]
        public void Add_OneShortLineRepeats_FiresOnlyAt1500Chars()
        {
            const string line = "123: abcde";
            var detector = new RepeatedAnswerDetector();
            int linesThatFit = RepeatedAnswerDetector.MinRepeatedChars / line.Length;

            for (int i = 0; i < linesThatFit - 1; i++)
                Assert.That(detector.Add(line + "\n"), Is.False, $"repetition {i + 1} is still below the character limit");

            Assert.That(detector.Add(line + "\n"), Is.True);
            Assert.That(detector.BlockLines, Is.EqualTo(1), "a single repeated line reads as one line in the error");
            Assert.That(detector.FirstLine, Is.EqualTo(line));
        }

        [Test]
        public void Add_PathsDifferingOnlyByLineNumbers_DoesNotFire()
        {
            var detector = new RepeatedAnswerDetector();

            for (int line = 1; line <= 600; line++)
                detector.Add($@"LMLocal\Application\ChatSessionStream\StreamProcessor.cs:{line}" + "\n");

            Assert.That(detector.Fired, Is.False);
        }

        [Test]
        public void Add_CodeWithFrequentBracesAndReturns_DoesNotFire()
        {
            var detector = new RepeatedAnswerDetector();

            for (int method = 1; method <= 60; method++)
            {
                detector.Add($"private void Method{method}()\n{{\n    DoWork({method});\n    return;\n}}\n\n");
                Assert.That(detector.Fired, Is.False, $"method {method} was taken for a loop");
            }
        }

        [Test]
        public void Add_BlankLinesAndWindowsLineEndsBetweenCopies_FireAsUsual()
        {
            var detector = new RepeatedAnswerDetector();

            for (int copy = 0; copy < 3; copy++)
            {
                string text = RepeatWithPadding(copy);
                Assert.That(detector.Add(text), Is.EqualTo(copy == 2), $"copy {copy + 1}");
            }

            Assert.That(detector.BlockLines, Is.EqualTo(Block.Length));
        }

        private static string[] BuildBlock(int lines)
        {
            return Enumerable.Range(1, lines)
                .Select(line => $@"LMLocal\Application\ChatSessionStream\StreamProcessor.cs:{line}")
                .ToArray();
        }

        private static string RepeatCopies(int copies)
        {
            string copy = string.Join("\n", Block) + "\n";
            return string.Concat(Enumerable.Repeat(copy, copies));
        }

        /// <summary>One copy with blank lines after every line and trailing whitespace that differs per copy.</summary>
        private static string RepeatWithPadding(int copy)
        {
            string padding = copy == 0 ? "  " : copy == 1 ? string.Empty : "\t ";
            return string.Join("\r\n\r\n", Block.Select(line => line + padding)) + "\r\n";
        }

        private static void Feed(RepeatedAnswerDetector detector, string text, int from, int to, int piece)
        {
            for (int start = from; start < to; start += piece)
                detector.Add(text.Substring(start, Math.Min(piece, to - start)));
        }
    }
}
