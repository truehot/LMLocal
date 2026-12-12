using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Scripting;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Tooling
{
    /// <summary>Tests of <see cref="BoundedLineReader"/>: the same lines as TextReader.ReadLine, with long lines cut.</summary>
    [TestFixture]
    public class BoundedLineReaderTests
    {
        [TestCase("a\nb")]
        [TestCase("a\r\nb\r\n")]
        [TestCase("a\rb")]
        [TestCase("a\r")]
        [TestCase("\n\n")]
        [TestCase("")]
        [TestCase("one line")]
        public void ReadLine_GivesTheLinesOfTextReader(string text)
        {
            Assert.That(ReadAll(text, 100), Is.EqualTo(Expected(text)));
        }

        [Test]
        public void ReadLine_CrLfSplitBetweenBuffers_IsOneBreak()
        {
            string text = new string('x', 8191) + "\r\ny";

            Assert.That(ReadAll(text, 10000), Is.EqualTo(new[] { new string('x', 8191), "y" }));
        }

        [Test]
        public void ReadLine_LongLine_IsCutAndKeepsItsLength()
        {
            var reader = new BoundedLineReader(new StringReader(new string('x', 20000) + "\nxy"), 5);

            BoundedLine first = reader.ReadLine();
            BoundedLine second = reader.ReadLine();

            Assert.That(first.Text, Is.EqualTo("xxxxx"));
            Assert.That(first.Length, Is.EqualTo(20000));
            Assert.That(first.IsCut, Is.True);
            Assert.That(second.Text, Is.EqualTo("xy"));
            Assert.That(second.IsCut, Is.False);
            Assert.That(reader.ReadLine(), Is.Null);
        }

        [Test]
        public async Task ReadLineAsync_GivesTheSameLines()
        {
            var reader = new BoundedLineReader(new StringReader("a\r\nbb\rccc\n"), 2);
            var lines = new List<string>();
            BoundedLine line;
            while ((line = await reader.ReadLineAsync()) != null)
                lines.Add(line.Text + "/" + line.Length);

            Assert.That(lines, Is.EqualTo(new[] { "a/1", "bb/2", "cc/3" }));
        }

        [TestCase("a\r\n", true)]
        [TestCase("a\nb", false)]
        public void EndOfStream_AfterTheFirstLine(string text, bool expected)
        {
            var reader = new BoundedLineReader(new StringReader(text), 10);
            reader.ReadLine();

            Assert.That(reader.EndOfStream, Is.EqualTo(expected));
        }

        private static List<string> ReadAll(string text, int max)
        {
            var reader = new BoundedLineReader(new StringReader(text), max);
            var lines = new List<string>();
            BoundedLine line;
            while ((line = reader.ReadLine()) != null)
                lines.Add(line.Text);
            return lines;
        }

        private static List<string> Expected(string text)
        {
            var reader = new StringReader(text);
            var lines = new List<string>();
            string line;
            while ((line = reader.ReadLine()) != null)
                lines.Add(line);
            return lines;
        }
    }
}
