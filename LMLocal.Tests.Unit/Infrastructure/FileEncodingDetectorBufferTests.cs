using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using LMLocal.Infrastructure.Persistence;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure
{
    /// <summary>
    /// Sequential and parallel calls of <see cref="FileEncodingDetector"/>: the probe buffer of one call never leaks into another.
    /// </summary>
    [TestFixture]
    public class FileEncodingDetectorBufferTests
    {
        private const int LongLength = 8 * 1024 + 32;

        [Test]
        public void Detect_LongFileThenShortUtf8File_KeepsBothVerdicts()
        {
            var longFile = new byte[LongLength];
            for (int i = 0; i < longFile.Length; i++) longFile[i] = (byte)'a';
            longFile[LongLength - 2] = 0xE2;   // start of a three-byte sequence that runs past the probe window
            longFile[LongLength - 1] = 0x86;

            var first = FileEncodingDetector.Detect(new MemoryStream(longFile));
            var second = FileEncodingDetector.Detect(new MemoryStream(Encoding.UTF8.GetBytes("alpha")));

            Assert.That(first.Source, Is.EqualTo(EncodingSource.Utf8Probe));
            Assert.That(second.Source, Is.EqualTo(EncodingSource.Utf8Probe));
            Assert.That(second.HasBom, Is.False);
            Assert.That(second.PreambleLength, Is.Zero);
        }

        [Test]
        public void Detect_BomFileThenFileWithoutBom_KeepsBothVerdicts()
        {
            var withBom = Concat(Encoding.UTF8.GetPreamble(), Encoding.UTF8.GetBytes(new string('a', LongLength)));

            var first = FileEncodingDetector.Detect(new MemoryStream(withBom));
            var second = FileEncodingDetector.Detect(new MemoryStream(Encoding.UTF8.GetBytes("alpha")));

            Assert.That(first.Source, Is.EqualTo(EncodingSource.Bom));
            Assert.That(first.PreambleLength, Is.EqualTo(3));
            Assert.That(second.Source, Is.EqualTo(EncodingSource.Utf8Probe));
            Assert.That(second.PreambleLength, Is.Zero);
        }

        [Test]
        public void Detect_NonUtf8FileThenShortUtf8File_DoesNotReuseTheOldBytes()
        {
            var ansi = new byte[LongLength];
            for (int i = 0; i < ansi.Length; i++) ansi[i] = 0xFF;

            FileEncodingDetector.Detect(new MemoryStream(ansi));

            using (var stream = new MemoryStream(Encoding.UTF8.GetBytes("alpha")))
            {
                var detection = FileEncodingDetector.Detect(stream);

                Assert.That(detection.Source, Is.EqualTo(EncodingSource.Utf8Probe));
                Assert.That(detection.HasBom, Is.False);
                using (var reader = new StreamReader(stream, detection.Encoding, detectEncodingFromByteOrderMarks: false))
                    Assert.That(reader.ReadToEnd(), Is.EqualTo("alpha"));
            }
        }

        [Test]
        public void Detect_ParallelCalls_EachSeesOnlyItsOwnBytes()
        {
            const int calls = 64;
            var results = new bool[calls];
            var tasks = new List<Task>();

            for (int i = 0; i < calls; i++)
            {
                int index = i;
                tasks.Add(Task.Run(() =>
                {
                    switch (index % 3)
                    {
                        case 0:
                            var utf16 = Concat(Encoding.Unicode.GetPreamble(), Encoding.Unicode.GetBytes("alpha" + new string('c', LongLength)));
                            var utf16Detection = FileEncodingDetector.Detect(new MemoryStream(utf16));
                            results[index] = utf16Detection.Source == EncodingSource.Bom && utf16Detection.PreambleLength == 2;
                            break;
                        case 1:
                            var withBom = Concat(Encoding.UTF8.GetPreamble(), Encoding.UTF8.GetBytes(new string('b', LongLength)));
                            var bomDetection = FileEncodingDetector.Detect(new MemoryStream(withBom));
                            results[index] = bomDetection.Source == EncodingSource.Bom && bomDetection.PreambleLength == 3;
                            break;
                        default:
                            var plain = FileEncodingDetector.Detect(new MemoryStream(Encoding.UTF8.GetBytes("alpha")));
                            results[index] = plain.Source == EncodingSource.Utf8Probe && plain.PreambleLength == 0;
                            break;
                    }
                }));
            }

            Task.WaitAll(tasks.ToArray());

            Assert.That(results.All(result => result), Is.True, "each parallel call must classify its own stream");
        }

        private static byte[] Concat(byte[] first, byte[] second)
        {
            var result = new byte[first.Length + second.Length];
            Buffer.BlockCopy(first, 0, result, 0, first.Length);
            Buffer.BlockCopy(second, 0, result, first.Length, second.Length);
            return result;
        }
    }
}
