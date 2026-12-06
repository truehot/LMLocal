using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.Providers;
using LMLocal.Infrastructure.Security;
using LMLocal.Infrastructure.Settings;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure
{
    [TestFixture]
    public class ApiKeyStorageManagerTests
    {
        private const string SettingsPath = "settings.json";

        private static string ProvidersPath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "LMLocalChat",
            "providers.json");

        private static ApiKeyFileLock CreateFileLock()
        {
            return new ApiKeyFileLock(
                Path.Combine(Path.GetTempPath(), "lmlocal-manager-tests", Guid.NewGuid().ToString("N"), "api-keys.lock"),
                TimeSpan.FromMilliseconds(500));
        }

        private static async Task<InMemoryFileSystem> CreateFileSystemAsync(bool protect)
        {
            var fs = new InMemoryFileSystem();
            string json = protect ? "{\"ProtectApiKeysOnDisk\":true}" : "{\"ProtectApiKeysOnDisk\":false}";
            await fs.WriteAllBytesAsync(SettingsPath, Encoding.UTF8.GetBytes(json));
            return fs;
        }

        [Test]
        public async Task SaveAsync_EncryptsTheKey_WhenTheModeOnDiskIsOn()
        {
            var fs = await CreateFileSystemAsync(protect: true);
            var manager = new SettingsManager(SettingsPath, fs, CreateFileLock());

            await manager.SaveAsync(new AppSettings { ApiKey = "sk-secret" });

            string raw = await fs.ReadAllTextAsync(SettingsPath);
            Assert.That(raw, Does.Contain(ApiKeyProtection.ValuePrefix));
            Assert.That(raw, Does.Not.Contain("sk-secret"));
            Assert.That(raw, Does.Contain("\"ProtectApiKeysOnDisk\": true"));

            var reloaded = await new SettingsManager(SettingsPath, fs).LoadAsync();
            Assert.That(reloaded.ApiKey, Is.EqualTo("sk-secret"));
        }

        [Test]
        public async Task SaveAsync_KeepsStaleProtectionFlagFromDisablingTheEncryption()
        {
            var fs = await CreateFileSystemAsync(protect: true);
            var manager = new SettingsManager(SettingsPath, fs, CreateFileLock());
            var settings = new AppSettings { ApiKey = "sk-secret" };
            settings.ProtectApiKeysOnDisk = false;

            await manager.SaveAsync(settings);

            Assert.That(manager.Current.ProtectApiKeysOnDisk, Is.True);
            Assert.That(await fs.ReadAllTextAsync(SettingsPath), Does.Contain(ApiKeyProtection.ValuePrefix));
        }

        [Test]
        public async Task SaveAsync_KeepsThePlainKey_WhenTheModeOnDiskIsOff()
        {
            var fs = await CreateFileSystemAsync(protect: false);
            var manager = new SettingsManager(SettingsPath, fs, CreateFileLock());

            await manager.SaveAsync(new AppSettings { ApiKey = "sk-plain" });

            string raw = await fs.ReadAllTextAsync(SettingsPath);
            Assert.That(raw, Does.Contain("sk-plain"));
            Assert.That(raw, Does.Not.Contain(ApiKeyProtection.ValuePrefix));
        }

        [Test]
        public async Task RewriteKeysAsync_EncryptsAndDecryptsTheFile()
        {
            var fs = await CreateFileSystemAsync(protect: false);
            var manager = new SettingsManager(SettingsPath, fs, CreateFileLock());
            await manager.LoadAsync();
            await manager.SaveAsync(new AppSettings { ApiKey = "sk-secret" });

            Assert.That(await manager.RewriteKeysAsync(protect: true), Is.True);

            string raw = await fs.ReadAllTextAsync(SettingsPath);
            Assert.That(raw, Does.Contain(ApiKeyProtection.ValuePrefix));
            Assert.That(raw, Does.Contain("\"ProtectApiKeysOnDisk\": true"));

            Assert.That(await manager.RewriteKeysAsync(protect: false), Is.True);

            raw = await fs.ReadAllTextAsync(SettingsPath);
            Assert.That(raw, Does.Not.Contain(ApiKeyProtection.ValuePrefix));
            Assert.That(raw, Does.Contain("sk-secret"));
            Assert.That(raw, Does.Contain("\"ProtectApiKeysOnDisk\": false"));
        }

        [Test]
        public async Task RewriteKeysAsync_LeavesAnUnparsableFileUntouched()
        {
            var fs = new InMemoryFileSystem();
            await fs.WriteAllBytesAsync(SettingsPath, Encoding.UTF8.GetBytes("{ broken"));
            var manager = new SettingsManager(SettingsPath, fs, CreateFileLock());

            Assert.That(await manager.RewriteKeysAsync(protect: true), Is.False);
            Assert.That(await fs.ReadAllTextAsync(SettingsPath), Is.EqualTo("{ broken"));
        }

        [Test]
        public async Task Providers_UpdateAsync_EncryptsTheKeyAndGetAsyncReturnsItPlain()
        {
            var fs = await CreateFileSystemAsync(protect: true);
            var settingsManager = new SettingsManager(SettingsPath, fs);
            var manager = new ProvidersConfigManager(fs, settingsManager, CreateFileLock(), SettingsPath);

            await manager.UpdateAsync(new ProvidersConfigFile
            {
                Providers = new List<CustomProvider>
                {
                    new CustomProvider
                    {
                        Id = 42,
                        ProviderName = "Profile",
                        ProviderType = "openai",
                        CustomBaseUrl = "https://example.test/",
                        CustomApiKey = "sk-profile"
                    }
                }
            });

            string raw = await fs.ReadAllTextAsync(ProvidersPath);
            Assert.That(raw, Does.Contain(ApiKeyProtection.ValuePrefix));
            Assert.That(raw, Does.Not.Contain("sk-profile"));

            var reloaded = await manager.GetAsync();
            Assert.That(reloaded.Providers[0].CustomApiKey, Is.EqualTo("sk-profile"));
        }

        [Test]
        public async Task Providers_UpdateAsync_KeepsAKeyThatCannotBeDecrypted()
        {
            var fs = await CreateFileSystemAsync(protect: false);
            var settingsManager = new SettingsManager(SettingsPath, fs);
            var manager = new ProvidersConfigManager(fs, settingsManager, CreateFileLock(), SettingsPath);
            string undecryptable = ApiKeyProtection.ValuePrefix + "AAAA";

            await manager.UpdateAsync(new ProvidersConfigFile
            {
                Providers = new List<CustomProvider>
                {
                    new CustomProvider { Id = 7, ProviderName = "Moved", ProviderType = "openai", CustomBaseUrl = "https://example.test/", CustomApiKey = undecryptable }
                }
            });

            var reloaded = await manager.GetAsync();
            Assert.That(reloaded.Providers[0].CustomApiKey, Is.EqualTo(undecryptable));
        }

        [Test]
        public async Task Providers_UpdateAsync_KeepsACopy_WhenAValueHasTheWrongType()
        {
            const string broken = "{\"providers\":[{\"id\":\"abc\"}]}";
            var fs = await CreateFileSystemAsync(protect: false);
            await fs.WriteAllBytesAsync(ProvidersPath, Encoding.UTF8.GetBytes(broken));
            var settingsManager = new SettingsManager(SettingsPath, fs);
            var manager = new ProvidersConfigManager(fs, settingsManager, CreateFileLock(), SettingsPath);

            await manager.UpdateAsync(new ProvidersConfigFile { Providers = new List<CustomProvider>() });

            Assert.That(await fs.ReadAllTextAsync(ProvidersPath + ".broken"), Is.EqualTo(broken));
        }

        [Test]
        public async Task Providers_RewriteKeysAsync_AcceptsAnEmptyFile()
        {
            var fs = await CreateFileSystemAsync(protect: false);
            await fs.WriteAllBytesAsync(ProvidersPath, new byte[0]);
            var settingsManager = new SettingsManager(SettingsPath, fs);
            var manager = new ProvidersConfigManager(fs, settingsManager, CreateFileLock(), SettingsPath);

            Assert.That(await manager.RewriteKeysAsync(protect: true), Is.True);
        }

        [Test]
        public async Task Providers_RewriteKeysAsync_ReportsAnUnparsableFile()
        {
            var fs = await CreateFileSystemAsync(protect: false);
            await fs.WriteAllBytesAsync(ProvidersPath, Encoding.UTF8.GetBytes("{ broken"));
            var settingsManager = new SettingsManager(SettingsPath, fs);
            var manager = new ProvidersConfigManager(fs, settingsManager, CreateFileLock(), SettingsPath);

            Assert.That(await manager.RewriteKeysAsync(protect: true), Is.False);
            Assert.That(await fs.ReadAllTextAsync(ProvidersPath), Is.EqualTo("{ broken"));
        }
    }
}
