using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using LMLocal.Infrastructure.Persistence;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure
{
    [TestFixture]
    public class ConfigFileWriterTests
    {
        [Test]
        public async Task WriteAllTextAsync_CreatesTheFile_AndRemovesTheTempFile()
        {
            var fs = new InMemoryFileSystem();

            await ConfigFileWriter.WriteAllTextAsync(fs, "settings.json", "{\"a\":1}");

            Assert.That(await fs.ReadAllTextAsync("settings.json"), Is.EqualTo("{\"a\":1}"));
            Assert.That(fs.FileExists("settings.json.tmp"), Is.False);
        }

        [Test]
        public async Task WriteAllTextAsync_ReplacesAnExistingFile()
        {
            var fs = new InMemoryFileSystem();
            await fs.WriteAllBytesAsync("providers.json", Encoding.UTF8.GetBytes("{\"a\":1}"));

            await ConfigFileWriter.WriteAllTextAsync(fs, "providers.json", "{\"a\":2}");

            Assert.That(await fs.ReadAllTextAsync("providers.json"), Is.EqualTo("{\"a\":2}"));
            Assert.That(fs.FileExists("providers.json.tmp"), Is.False);
            Assert.That(fs.FileExists("providers.json.bak"), Is.False);
        }

        [Test]
        public async Task WriteAllTextAsync_KeepsACopyOfAnUnparsableFile()
        {
            var fs = new InMemoryFileSystem();
            await fs.WriteAllBytesAsync("providers.json", Encoding.UTF8.GetBytes("{ broken"));

            await ConfigFileWriter.WriteAllTextAsync(fs, "providers.json", "{\"a\":2}");

            Assert.That(await fs.ReadAllTextAsync("providers.json.broken"), Is.EqualTo("{ broken"));
            Assert.That(await fs.ReadAllTextAsync("providers.json"), Is.EqualTo("{\"a\":2}"));
        }

        [Test]
        public async Task WriteAllTextAsync_KeepsACopy_WhenExtraTextFollowsTheJson()
        {
            var fs = new InMemoryFileSystem();
            await fs.WriteAllBytesAsync("providers.json", Encoding.UTF8.GetBytes("{\"a\":1}}"));

            await ConfigFileWriter.WriteAllTextAsync(fs, "providers.json", "{\"a\":2}");

            Assert.That(await fs.ReadAllTextAsync("providers.json.broken"), Is.EqualTo("{\"a\":1}}"));
        }

        [Test]
        public async Task WriteAllTextAsync_KeepsACopy_WhenTheParserRejectsTheFile()
        {
            var fs = new InMemoryFileSystem();
            await fs.WriteAllBytesAsync("providers.json", Encoding.UTF8.GetBytes("{\"a\":1}"));

            await ConfigFileWriter.WriteAllTextAsync(fs, "providers.json", "{\"a\":2}", parsePrevious: _ => throw new FormatException());

            Assert.That(await fs.ReadAllTextAsync("providers.json.broken"), Is.EqualTo("{\"a\":1}"));
        }

        [Test]
        public async Task WriteAllTextAsync_DoesNotKeepACopyOfAValidFile()
        {
            var fs = new InMemoryFileSystem();
            await fs.WriteAllBytesAsync("providers.json", Encoding.UTF8.GetBytes("{\"a\":1}"));

            await ConfigFileWriter.WriteAllTextAsync(fs, "providers.json", "{\"a\":2}");

            Assert.That(fs.FileExists("providers.json.broken"), Is.False);
        }

        [Test]
        public async Task WriteAllTextAsync_AcceptsComments_BecauseSubAgentsIsEditedByHand()
        {
            var fs = new InMemoryFileSystem();
            await fs.WriteAllBytesAsync("subagents.json", Encoding.UTF8.GetBytes("{\n  // keep this note\n  \"a\": 1\n}"));

            await ConfigFileWriter.WriteAllTextAsync(fs, "subagents.json", "{\"a\":2}");

            Assert.That(fs.FileExists("subagents.json.broken"), Is.False);
        }

        [Test]
        public void WriteAllTextAsync_LeavesThePreviousFileIntact_WhenTheTempFileCannotBeWritten()
        {
            string folder = Path.Combine(Path.GetTempPath(), "lmlocal-writer-tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);

            try
            {
                string path = Path.Combine(folder, "providers.json");
                File.WriteAllText(path, "{\"a\":1}");
                Directory.CreateDirectory(path + ".tmp");

                var fs = new DefaultFileSystem();

                Assert.That(async () => await ConfigFileWriter.WriteAllTextAsync(fs, path, "{\"a\":2}"), Throws.Exception);
                Assert.That(File.ReadAllText(path), Is.EqualTo("{\"a\":1}"));
            }
            finally
            {
                Directory.Delete(folder, recursive: true);
            }
        }
    }
}
