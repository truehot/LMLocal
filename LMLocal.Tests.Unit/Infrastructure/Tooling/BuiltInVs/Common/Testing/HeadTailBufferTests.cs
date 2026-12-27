using System;
using System.Threading.Tasks;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Tooling.BuiltInVs.Common.Testing
{
    [TestFixture]
    public class HeadTailBufferTests
    {
        [Test]
        public void ToString_WithinTheCap_ReturnsEveryLine()
        {
            var buffer = new HeadTailBuffer(1000);
            buffer.AppendLine("first");
            buffer.AppendLine("second");

            Assert.That(buffer.Truncated, Is.False);
            Assert.That(buffer.ToString(), Is.EqualTo("first" + Environment.NewLine + "second" + Environment.NewLine));
        }

        [Test]
        public void ToString_OverTheCap_KeepsTheBeginningAndTheRunSummaryAtTheEnd()
        {
            var buffer = new HeadTailBuffer(4000);
            buffer.AppendLine("Starting test execution, please wait...");
            for (int i = 0; i < 2000; i++)
                buffer.AppendLine("     at Ns.Frame" + i + "()");
            buffer.AppendLine("Failed!  - Failed: 8, Passed: 0, Skipped: 0, Total: 8");

            string text = buffer.ToString();

            Assert.That(buffer.Truncated, Is.True);
            Assert.That(text.Length, Is.LessThanOrEqualTo(4000 + 100));
            Assert.That(text, Does.StartWith("Starting test execution"));
            Assert.That(text, Does.Contain("[output truncated: "));
            Assert.That(text.TrimEnd(), Does.EndWith("Failed!  - Failed: 8, Passed: 0, Skipped: 0, Total: 8"));
        }

        [Test]
        public void ToString_WhileAnotherThreadAppends_DoesNotFail()
        {
            var buffer = new HeadTailBuffer(4000);
            string chunk = new string('x', 500) + "\n";
            Task writer = Task.Run(() =>
            {
                for (int i = 0; i < 20000; i++)
                    buffer.Append(chunk);
            });

            Assert.DoesNotThrow(() =>
            {
                while (!writer.IsCompleted)
                    buffer.ToString();
            });
            Assert.That(writer.Wait(TimeSpan.FromSeconds(30)), Is.True);
        }

        [Test]
        public void ToString_OverTheCap_ReportsTheSkippedChars()
        {
            var buffer = new HeadTailBuffer(400);
            string line = new string('x', 98);
            for (int i = 0; i < 10; i++)
                buffer.AppendLine(line);

            int lineLength = line.Length + Environment.NewLine.Length;
            string text = buffer.ToString();

            // Cap 400: head 300 (three lines), tail 100 (the last line); lines 4-9 are skipped.
            Assert.That(text, Does.Contain($"[output truncated: {6 * lineLength} chars skipped]"));
            Assert.That(text, Does.EndWith(line + Environment.NewLine));
        }

        [Test]
        public void ToString_StreamWithinTheCapButPastTheHeadPart_IsKeptWholeAndNotTruncated()
        {
            var buffer = new HeadTailBuffer(1000);
            string line = new string('x', 98);
            for (int i = 0; i < 8; i++)
                buffer.AppendLine(line);

            Assert.That(buffer.Truncated, Is.False);
            Assert.That(buffer.ToString().Length, Is.EqualTo(8 * (line.Length + Environment.NewLine.Length)));
            Assert.That(buffer.ToString(), Does.Not.Contain("[output truncated"));
        }

        [Test]
        public void ToString_OneLineWithinTheCapButLongerThanTheHeadPart_IsKeptWhole()
        {
            var buffer = new HeadTailBuffer(1000);
            string line = new string('x', 900);
            buffer.AppendLine(line);

            Assert.That(buffer.Truncated, Is.False);
            Assert.That(buffer.ToString(), Is.EqualTo(line + Environment.NewLine));
        }

        [Test]
        public void ToString_OneLineLongerThanTheCap_KeepsItsBeginningAndEnd()
        {
            var buffer = new HeadTailBuffer(1000);
            buffer.AppendLine(new string('a', 750) + new string('b', 500) + new string('c', 248));

            string text = buffer.ToString();

            // 1500 chars with the line break, cap 1000: head 750, tail 250 (the 248 'c' and the line break), 500 skipped.
            Assert.That(buffer.Truncated, Is.True);
            Assert.That(text, Does.StartWith(new string('a', 750) + Environment.NewLine + "[output truncated: 500 chars skipped]"));
            Assert.That(text, Does.EndWith(new string('c', 248) + Environment.NewLine));
            Assert.That(text, Does.Not.Contain("b"));
        }

        [Test]
        public void AppendLine_EmptyOrNull_IsIgnored()
        {
            var buffer = new HeadTailBuffer(100);
            buffer.AppendLine(null);
            buffer.AppendLine(string.Empty);

            Assert.That(buffer.ToString(), Is.Empty);
        }

        [Test]
        public void Append_ChunksWithoutLineBreaks_AreKeptInOrder()
        {
            var buffer = new HeadTailBuffer(1000);
            buffer.Append("abc");
            buffer.Append("de");

            Assert.That(buffer.Truncated, Is.False);
            Assert.That(buffer.ToString(), Is.EqualTo("abcde"));
        }

        [Test]
        public void Append_NullOrEmptyChunk_IsIgnored()
        {
            var buffer = new HeadTailBuffer(100);
            buffer.Append(null);
            buffer.Append(string.Empty);

            Assert.That(buffer.ToString(), Is.Empty);
        }
    }
}
