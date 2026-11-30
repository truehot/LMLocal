using System.Text;
using System.Threading.Tasks;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.Settings;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure
{
    /// <summary>
    /// ReviewMode decides how Review All shows the changed files; a missing, empty or unknown value falls back to the
    /// separate compare tabs the chat always opened, so an older settings file keeps the behaviour it had.
    /// </summary>
    [TestFixture]
    public class SettingsReviewModeTests
    {
        private const string BaseJson =
            "\"LmStudioBaseUrl\":\"http://test\",\"AutoLoadOnStartup\":true,\"Theme\":0,\"StreamInactivityTimeoutSeconds\":20";

        private static async Task<AppSettings> LoadAsync(string json)
        {
            var fs = new InMemoryFileSystem();
            const string path = "settings.json";
            await fs.WriteAllBytesAsync(path, Encoding.UTF8.GetBytes(json));

            var manager = new SettingsManager(path, fs);
            return await manager.LoadAsync();
        }

        [Test]
        public async Task LoadAsync_FileWithoutTheField_UsesSeparate()
        {
            var loaded = await LoadAsync("{" + BaseJson + "}");

            Assert.That(loaded.ReviewMode, Is.EqualTo(ReviewModes.Separate));
        }

        [TestCase(ReviewModes.Separate)]
        [TestCase(ReviewModes.Combined)]
        [TestCase(ReviewModes.CombinedChanges)]
        public async Task LoadAsync_KnownMode_IsPreserved(string mode)
        {
            var loaded = await LoadAsync("{" + BaseJson + ",\"ReviewMode\":\"" + mode + "\"}");

            Assert.That(loaded.ReviewMode, Is.EqualTo(mode));
        }

        [TestCase(" COMBINED ", ReviewModes.Combined)]
        [TestCase("Combined-Changes", ReviewModes.CombinedChanges)]
        [TestCase("SEPARATE", ReviewModes.Separate)]
        public async Task LoadAsync_ModeIsTrimmedAndLowerCased(string value, string expected)
        {
            var loaded = await LoadAsync("{" + BaseJson + ",\"ReviewMode\":\"" + value + "\"}");

            Assert.That(loaded.ReviewMode, Is.EqualTo(expected));
        }

        [TestCase("bogus")]
        [TestCase("combined-files")]
        [TestCase("")]
        public async Task LoadAsync_UnknownMode_FallsBackToSeparate(string value)
        {
            var loaded = await LoadAsync("{" + BaseJson + ",\"ReviewMode\":\"" + value + "\"}");

            Assert.That(loaded.ReviewMode, Is.EqualTo(ReviewModes.Separate));
        }

        [Test]
        public async Task LoadAsync_EmptyFile_UsesSeparate()
        {
            var loaded = await LoadAsync(string.Empty);

            Assert.That(loaded.ReviewMode, Is.EqualTo(ReviewModes.Separate));
        }

        [Test]
        public void Normalize_WithoutAValue_UsesSeparate()
        {
            Assert.That(ReviewModes.Normalize(null), Is.EqualTo(ReviewModes.Separate));
            Assert.That(ReviewModes.Normalize("   "), Is.EqualTo(ReviewModes.Separate));
        }

        [Test]
        public async Task SaveAsync_PersistsTheMode()
        {
            var fs = new InMemoryFileSystem();
            const string path = "settings.json";
            var manager = new SettingsManager(path, fs);

            await manager.SaveAsync(new AppSettings { ReviewMode = ReviewModes.CombinedChanges });

            Assert.That(fs.ReadAllText(path), Does.Contain("\"ReviewMode\": \"combined-changes\""));
        }

        [Test]
        public async Task SaveAsync_UnknownMode_WritesSeparate()
        {
            var fs = new InMemoryFileSystem();
            const string path = "settings.json";
            var manager = new SettingsManager(path, fs);

            await manager.SaveAsync(new AppSettings { ReviewMode = "bogus" });

            Assert.That(fs.ReadAllText(path), Does.Contain("\"ReviewMode\": \"separate\""));
        }

        [Test]
        public async Task SaveAsync_ThenLoad_KeepsTheMode()
        {
            var fs = new InMemoryFileSystem();
            const string path = "settings.json";
            var manager = new SettingsManager(path, fs);

            await manager.SaveAsync(new AppSettings { ReviewMode = ReviewModes.Combined });
            var loaded = await manager.LoadAsync();

            Assert.That(loaded.ReviewMode, Is.EqualTo(ReviewModes.Combined));
        }
    }
}
