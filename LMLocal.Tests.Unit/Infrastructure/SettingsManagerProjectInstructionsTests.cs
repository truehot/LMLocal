using System.Text;
using System.Threading.Tasks;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.Settings;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure
{
    /// <summary>An unusable "Project instructions" value is stored and loaded as "auto".</summary>
    [TestFixture]
    public class SettingsManagerProjectInstructionsTests
    {
        [TestCase(null, "auto")]
        [TestCase("", "auto")]
        [TestCase("   ", "auto")]
        [TestCase("unknown", "auto")]
        public async Task SaveAsync_UnusableValue_BecomesAuto(string value, string expected)
        {
            var manager = new SettingsManager("settings.json", new InMemoryFileSystem());

            await manager.SaveAsync(new AppSettings { ProjectInstructions = value }).ConfigureAwait(false);

            Assert.That(manager.Current.ProjectInstructions, Is.EqualTo(expected));
        }

        [TestCase("agents", "agents")]
        [TestCase(" AGENTS ", "agents")]
        [TestCase("Off", "off")]
        [TestCase("lmlocal", "lmlocal")]
        [TestCase("claude", "claude")]
        [TestCase("copilot", "copilot")]
        public async Task SaveAsync_KnownValue_IsKeptNormalized(string value, string expected)
        {
            var manager = new SettingsManager("settings.json", new InMemoryFileSystem());

            await manager.SaveAsync(new AppSettings { ProjectInstructions = value }).ConfigureAwait(false);

            Assert.That(manager.Current.ProjectInstructions, Is.EqualTo(expected));
        }

        [Test]
        public async Task LoadAsync_SettingsFileWithoutTheSetting_BecomesAuto()
        {
            var files = new InMemoryFileSystem();
            const string json = "{\"LmStudioBaseUrl\":\"http://a\",\"Theme\":0}";

            await files.WriteAllBytesAsync("settings.json", Encoding.UTF8.GetBytes(json)).ConfigureAwait(false);

            var manager = new SettingsManager("settings.json", files);

            var loaded = await manager.LoadAsync().ConfigureAwait(false);

            Assert.That(loaded.ProjectInstructions, Is.EqualTo("auto"));
        }
    }
}
