using System.Text;
using System.Threading.Tasks;
using LMLocal.Core.Models;
using LMLocal.Application.Abstractions.Ports;
using NUnit.Framework;
using LMLocal.Infrastructure.Settings;

namespace LMLocal.Tests.Unit.Infrastructure
{
    [TestFixture]
    public class AppSettingsEqualityTests
    {
        [Test]
        public void AppSettings_Equals_IsCaseInsensitiveForLmStudioBaseUrl()
        {
            var a = new AppSettings { LmStudioBaseUrl = "HTTP://LOCALHOST:1234" };
            var b = new AppSettings { LmStudioBaseUrl = "http://localhost:1234" };
            Assert.That(a.Equals(b), Is.True);
            Assert.That(b.Equals(a), Is.True);
            Assert.That(a.Equals((object)b), Is.True);
            Assert.That(a.GetHashCode(), Is.EqualTo(b.GetHashCode()));
        }

        [Test]
        public async Task SettingsManager_SaveAsync_DoesNotRaiseEvent_WhenOnlyUrlCaseDiffers()
        {
            var fs = new InMemoryFileSystem();
            var path = "settings.json";
            var initialJson = "{\"LmStudioBaseUrl\":\"http://example.com\",\"AutoLoadOnStartup\":true,\"EnableHistoryCompression\":true,\"EnableHistoryCompaction\":true,\"Theme\":0,\"StreamInactivityTimeoutSeconds\":20,\"EnableChatLogging\":false}";
            await fs.WriteAllBytesAsync(path, Encoding.UTF8.GetBytes(initialJson));

            var manager = new SettingsManager(path, fs);
            AppSettings observed = null;
            manager.SettingsChanged += s => observed = s;

            var loaded = await manager.LoadAsync();
            Assert.That(loaded.LmStudioBaseUrl, Is.EqualTo("http://example.com"));
            Assert.That(observed, Is.Not.Null);

            observed = null;
            var toSave = new AppSettings { LmStudioBaseUrl = "HTTP://EXAMPLE.COM", AutoLoadOnStartup = loaded.AutoLoadOnStartup, EnableHistoryCompaction = loaded.EnableHistoryCompaction, Theme = loaded.Theme, StreamInactivityTimeoutSeconds = loaded.StreamInactivityTimeoutSeconds, EnableChatLogging = loaded.EnableChatLogging };
            await manager.SaveAsync(toSave);
            Assert.That(manager.Current.LmStudioBaseUrl, Is.EqualTo("HTTP://EXAMPLE.COM"));
            Assert.That(observed, Is.Null);
        }
        [Test]
        public void AppSettings_Equals_IsCaseInsensitiveForKnowledgeBasePaths()
        {
            var a = new AppSettings { KnowledgeBasePaths = "./; ./DOCS" };
            var b = new AppSettings { KnowledgeBasePaths = "./; ./docs" };
            Assert.That(a.Equals(b), Is.True);
            Assert.That(b.Equals(a), Is.True);
            Assert.That(a.Equals((object)b), Is.True);
            Assert.That(a.GetHashCode(), Is.EqualTo(b.GetHashCode()));
        }

        [Test]
        public void AppSettings_Equals_IsFalseForDifferentKnowledgeBasePaths()
        {
            var a = new AppSettings { KnowledgeBasePaths = "./; ./docs" };
            var b = new AppSettings { KnowledgeBasePaths = "./custom" };
            Assert.That(a.Equals(b), Is.False);
            Assert.That(a.GetHashCode(), Is.Not.EqualTo(b.GetHashCode()));
        }

        [Test]
        public void AppSettings_Equals_EmptyKnowledgeBasePathsDistinctFromSet()
        {
            var a = new AppSettings { KnowledgeBasePaths = "" };
            var b = new AppSettings { KnowledgeBasePaths = "./; ./docs" };
            Assert.That(a.Equals(b), Is.False);
        }

        [Test]
        public void AppSettings_Equals_IsCaseInsensitiveForTrustedServerCertificatePath()
        {
            var a = new AppSettings { TrustedServerCertificatePath = "C:\\CERTS\\MY-SERVER.CER" };
            var b = new AppSettings { TrustedServerCertificatePath = "c:\\certs\\my-server.cer" };
            Assert.That(a.Equals(b), Is.True);
            Assert.That(b.Equals(a), Is.True);
            Assert.That(a.Equals((object)b), Is.True);
            Assert.That(a.GetHashCode(), Is.EqualTo(b.GetHashCode()));
        }

        [Test]
        public void AppSettings_Equals_IsFalseForDifferentTrustedServerCertificatePaths()
        {
            var a = new AppSettings { TrustedServerCertificatePath = "C:\\certs\\a.cer" };
            var b = new AppSettings { TrustedServerCertificatePath = "C:\\certs\\b.cer" };
            Assert.That(a.Equals(b), Is.False);
            Assert.That(a.GetHashCode(), Is.Not.EqualTo(b.GetHashCode()));
        }

        [Test]
        public void AppSettings_Equals_IncludesRateLimitSettings()
        {
            var a = new AppSettings();
            var b = new AppSettings();

            Assert.That(a.EnableRateLimitHandling, Is.False, "rate-limit retry is off by default");
            Assert.That(a.Equals(b), Is.True);
            Assert.That(a.GetHashCode(), Is.EqualTo(b.GetHashCode()));

            b.EnableRateLimitHandling = true;
            Assert.That(a.Equals(b), Is.False);

            b.EnableRateLimitHandling = false;
            Assert.That(a.Equals(b), Is.True);
        }

        [Test]
        public void AppSettings_Equals_IncludesDebuggerContextSetting()
        {
            var a = new AppSettings();
            var b = new AppSettings();

            Assert.That(a.EnableDebuggerContext, Is.False, "the debugger banner is off by default");
            Assert.That(a.Equals(b), Is.True);
            Assert.That(a.GetHashCode(), Is.EqualTo(b.GetHashCode()));

            b.EnableDebuggerContext = true;
            Assert.That(a.Equals(b), Is.False);
            Assert.That(a.GetHashCode(), Is.Not.EqualTo(b.GetHashCode()));

            b.EnableDebuggerContext = false;
            Assert.That(a.Equals(b), Is.True);
        }

        [Test]
        public void AppSettings_Equals_IncludesTheSkillsSetting()
        {
            var a = new AppSettings();
            var b = new AppSettings();

            Assert.That(a.Skills, Is.EqualTo("auto"), "every skills folder is used by default");
            Assert.That(a.Equals(b), Is.True);
            Assert.That(a.GetHashCode(), Is.EqualTo(b.GetHashCode()));

            b.Skills = "off";
            Assert.That(a.Equals(b), Is.False);
            Assert.That(a.GetHashCode(), Is.Not.EqualTo(b.GetHashCode()));

            b.Skills = "AUTO";
            Assert.That(a.Equals(b), Is.True, "the setting is compared without case");
            Assert.That(a.GetHashCode(), Is.EqualTo(b.GetHashCode()));
        }

        [Test]
        public void AppSettings_Equals_IncludesKeepChatOnSolutionChange()
        {
            var a = new AppSettings();
            var b = new AppSettings();

            Assert.That(a.KeepChatOnSolutionChange, Is.False, "the chat is replaced with the chat of the opened solution by default");
            Assert.That(a.Equals(b), Is.True);
            Assert.That(a.GetHashCode(), Is.EqualTo(b.GetHashCode()));

            b.KeepChatOnSolutionChange = true;
            Assert.That(a.Equals(b), Is.False);
            Assert.That(a.GetHashCode(), Is.Not.EqualTo(b.GetHashCode()));

            b.KeepChatOnSolutionChange = false;
            Assert.That(a.Equals(b), Is.True);
        }

        [Test]
        public void AppSettings_Equals_IncludesRunCommandSettings()
        {
            var a = new AppSettings();
            var b = new AppSettings();

            Assert.That(a.EnableRunCommand, Is.False, "running commands is off by default");
            Assert.That(a.RunCommandApprovalMode, Is.EqualTo("ask"), "every command is confirmed by default");
            Assert.That(a.Equals(b), Is.True);
            Assert.That(a.GetHashCode(), Is.EqualTo(b.GetHashCode()));

            b.EnableRunCommand = true;
            Assert.That(a.Equals(b), Is.False);
            Assert.That(a.GetHashCode(), Is.Not.EqualTo(b.GetHashCode()));

            b.EnableRunCommand = false;
            Assert.That(a.Equals(b), Is.True);

            b.RunCommandApprovalMode = "allow";
            Assert.That(a.Equals(b), Is.False);
            Assert.That(a.GetHashCode(), Is.Not.EqualTo(b.GetHashCode()));

            b.RunCommandApprovalMode = "ASK";
            Assert.That(a.Equals(b), Is.True, "the mode is compared without case");
            Assert.That(a.GetHashCode(), Is.EqualTo(b.GetHashCode()));
        }

        [Test]
        public void AppSettings_Equals_IncludesChangesPanelSettings()
        {
            var a = new AppSettings();
            var b = new AppSettings();

            Assert.That(a.ChangesPanelMode, Is.EqualTo("panel"), "the panel is shown as before by default");
            Assert.That(a.KeepChangesMode, Is.EqualTo("accepted"), "every change stays discardable by default");
            Assert.That(a.ReplacedAnswerMode, Is.EqualTo("keep"), "a replaced answer keeps its files by default");
            Assert.That(a.Equals(b), Is.True);
            Assert.That(a.GetHashCode(), Is.EqualTo(b.GetHashCode()));

            b.ChangesPanelMode = "button";
            Assert.That(a.Equals(b), Is.False);
            Assert.That(a.GetHashCode(), Is.Not.EqualTo(b.GetHashCode()));

            b.ChangesPanelMode = "PANEL";
            Assert.That(a.Equals(b), Is.True, "the mode is compared without case");
            Assert.That(a.GetHashCode(), Is.EqualTo(b.GetHashCode()));

            b.KeepChangesMode = "last-request";
            Assert.That(a.Equals(b), Is.False);
            Assert.That(a.GetHashCode(), Is.Not.EqualTo(b.GetHashCode()));

            b.KeepChangesMode = "ACCEPTED";
            Assert.That(a.Equals(b), Is.True, "the mode is compared without case");
            Assert.That(a.GetHashCode(), Is.EqualTo(b.GetHashCode()));

            b.ReplacedAnswerMode = "discard";
            Assert.That(a.Equals(b), Is.False);
            Assert.That(a.GetHashCode(), Is.Not.EqualTo(b.GetHashCode()));

            b.ReplacedAnswerMode = "KEEP";
            Assert.That(a.Equals(b), Is.True, "the mode is compared without case");
            Assert.That(a.GetHashCode(), Is.EqualTo(b.GetHashCode()));
        }
    }
}
