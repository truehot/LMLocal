using System.Text;
using System.Threading.Tasks;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.Settings;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure
{
    /// <summary>
    /// The three changes panel settings keep the behaviour the chat always had when the file has no value for them, so an
    /// older settings file shows the panel, keeps every change until it is accepted and leaves the files of a replaced answer alone.
    /// </summary>
    [TestFixture]
    public class SettingsChangesModesTests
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
        public async Task LoadAsync_FileWithoutTheFields_UsesTheDefaults()
        {
            var loaded = await LoadAsync("{" + BaseJson + "}");

            Assert.That(loaded.ChangesPanelMode, Is.EqualTo(ChangesPanelModes.Panel));
            Assert.That(loaded.KeepChangesMode, Is.EqualTo(KeepChangesModes.Accepted));
            Assert.That(loaded.ReplacedAnswerMode, Is.EqualTo(ReplacedAnswerModes.Keep));
        }

        [Test]
        public async Task LoadAsync_EmptyFile_UsesTheDefaults()
        {
            var loaded = await LoadAsync(string.Empty);

            Assert.That(loaded.ChangesPanelMode, Is.EqualTo(ChangesPanelModes.Panel));
            Assert.That(loaded.KeepChangesMode, Is.EqualTo(KeepChangesModes.Accepted));
            Assert.That(loaded.ReplacedAnswerMode, Is.EqualTo(ReplacedAnswerModes.Keep));
        }

        [TestCase(ChangesPanelModes.Panel)]
        [TestCase(ChangesPanelModes.Button)]
        [TestCase(ChangesPanelModes.Hidden)]
        public async Task LoadAsync_KnownChangesPanelMode_IsPreserved(string mode)
        {
            var loaded = await LoadAsync("{" + BaseJson + ",\"ChangesPanelMode\":\"" + mode + "\"}");

            Assert.That(loaded.ChangesPanelMode, Is.EqualTo(mode));
        }

        [TestCase(KeepChangesModes.Accepted)]
        [TestCase(KeepChangesModes.LastRequest)]
        public async Task LoadAsync_KnownKeepChangesMode_IsPreserved(string mode)
        {
            var loaded = await LoadAsync("{" + BaseJson + ",\"KeepChangesMode\":\"" + mode + "\"}");

            Assert.That(loaded.KeepChangesMode, Is.EqualTo(mode));
        }

        [TestCase(ReplacedAnswerModes.Keep)]
        [TestCase(ReplacedAnswerModes.Discard)]
        public async Task LoadAsync_KnownReplacedAnswerMode_IsPreserved(string mode)
        {
            var loaded = await LoadAsync("{" + BaseJson + ",\"ReplacedAnswerMode\":\"" + mode + "\"}");

            Assert.That(loaded.ReplacedAnswerMode, Is.EqualTo(mode));
        }

        [TestCase(" BUTTON ", ChangesPanelModes.Button)]
        [TestCase("Hidden", ChangesPanelModes.Hidden)]
        [TestCase("PANEL", ChangesPanelModes.Panel)]
        public async Task LoadAsync_ChangesPanelMode_IsTrimmedAndLowerCased(string value, string expected)
        {
            var loaded = await LoadAsync("{" + BaseJson + ",\"ChangesPanelMode\":\"" + value + "\"}");

            Assert.That(loaded.ChangesPanelMode, Is.EqualTo(expected));
        }

        [TestCase(" LAST-REQUEST ", KeepChangesModes.LastRequest)]
        [TestCase("Accepted", KeepChangesModes.Accepted)]
        public async Task LoadAsync_KeepChangesMode_IsTrimmedAndLowerCased(string value, string expected)
        {
            var loaded = await LoadAsync("{" + BaseJson + ",\"KeepChangesMode\":\"" + value + "\"}");

            Assert.That(loaded.KeepChangesMode, Is.EqualTo(expected));
        }

        [TestCase(" DISCARD ", ReplacedAnswerModes.Discard)]
        [TestCase("Keep", ReplacedAnswerModes.Keep)]
        public async Task LoadAsync_ReplacedAnswerMode_IsTrimmedAndLowerCased(string value, string expected)
        {
            var loaded = await LoadAsync("{" + BaseJson + ",\"ReplacedAnswerMode\":\"" + value + "\"}");

            Assert.That(loaded.ReplacedAnswerMode, Is.EqualTo(expected));
        }

        [TestCase("bogus")]
        [TestCase("")]
        public async Task LoadAsync_UnknownChangesPanelMode_FallsBackToPanel(string value)
        {
            var loaded = await LoadAsync("{" + BaseJson + ",\"ChangesPanelMode\":\"" + value + "\"}");

            Assert.That(loaded.ChangesPanelMode, Is.EqualTo(ChangesPanelModes.Panel));
        }

        [TestCase("bogus")]
        [TestCase("last")]
        [TestCase("")]
        public async Task LoadAsync_UnknownKeepChangesMode_FallsBackToAccepted(string value)
        {
            var loaded = await LoadAsync("{" + BaseJson + ",\"KeepChangesMode\":\"" + value + "\"}");

            Assert.That(loaded.KeepChangesMode, Is.EqualTo(KeepChangesModes.Accepted));
        }

        [TestCase("bogus")]
        [TestCase("rollback")]
        [TestCase("")]
        public async Task LoadAsync_UnknownReplacedAnswerMode_FallsBackToKeep(string value)
        {
            var loaded = await LoadAsync("{" + BaseJson + ",\"ReplacedAnswerMode\":\"" + value + "\"}");

            Assert.That(loaded.ReplacedAnswerMode, Is.EqualTo(ReplacedAnswerModes.Keep));
        }

        [Test]
        public void Normalize_WithoutAValue_UsesTheDefaults()
        {
            Assert.That(ChangesPanelModes.Normalize(null), Is.EqualTo(ChangesPanelModes.Panel));
            Assert.That(ChangesPanelModes.Normalize("   "), Is.EqualTo(ChangesPanelModes.Panel));
            Assert.That(KeepChangesModes.Normalize(null), Is.EqualTo(KeepChangesModes.Accepted));
            Assert.That(KeepChangesModes.Normalize("   "), Is.EqualTo(KeepChangesModes.Accepted));
            Assert.That(ReplacedAnswerModes.Normalize(null), Is.EqualTo(ReplacedAnswerModes.Keep));
            Assert.That(ReplacedAnswerModes.Normalize("   "), Is.EqualTo(ReplacedAnswerModes.Keep));
        }

        [Test]
        public async Task SaveAsync_PersistsTheModes()
        {
            var fs = new InMemoryFileSystem();
            const string path = "settings.json";
            var manager = new SettingsManager(path, fs);

            await manager.SaveAsync(new AppSettings
            {
                ChangesPanelMode = ChangesPanelModes.Button,
                KeepChangesMode = KeepChangesModes.LastRequest,
                ReplacedAnswerMode = ReplacedAnswerModes.Discard
            });

            string written = fs.ReadAllText(path);
            Assert.That(written, Does.Contain("\"ChangesPanelMode\": \"button\""));
            Assert.That(written, Does.Contain("\"KeepChangesMode\": \"last-request\""));
            Assert.That(written, Does.Contain("\"ReplacedAnswerMode\": \"discard\""));
        }

        [Test]
        public async Task SaveAsync_UnknownModes_WriteTheDefaults()
        {
            var fs = new InMemoryFileSystem();
            const string path = "settings.json";
            var manager = new SettingsManager(path, fs);

            await manager.SaveAsync(new AppSettings
            {
                ChangesPanelMode = "bogus",
                KeepChangesMode = "bogus",
                ReplacedAnswerMode = "bogus"
            });

            string written = fs.ReadAllText(path);
            Assert.That(written, Does.Contain("\"ChangesPanelMode\": \"panel\""));
            Assert.That(written, Does.Contain("\"KeepChangesMode\": \"accepted\""));
            Assert.That(written, Does.Contain("\"ReplacedAnswerMode\": \"keep\""));
        }

        [Test]
        public async Task SaveAsync_ThenLoad_KeepsTheModes()
        {
            var fs = new InMemoryFileSystem();
            const string path = "settings.json";
            var manager = new SettingsManager(path, fs);

            await manager.SaveAsync(new AppSettings
            {
                ChangesPanelMode = ChangesPanelModes.Hidden,
                KeepChangesMode = KeepChangesModes.LastRequest,
                ReplacedAnswerMode = ReplacedAnswerModes.Discard
            });
            var loaded = await manager.LoadAsync();

            Assert.That(loaded.ChangesPanelMode, Is.EqualTo(ChangesPanelModes.Hidden));
            Assert.That(loaded.KeepChangesMode, Is.EqualTo(KeepChangesModes.LastRequest));
            Assert.That(loaded.ReplacedAnswerMode, Is.EqualTo(ReplacedAnswerModes.Discard));
        }
    }
}
