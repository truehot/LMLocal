using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Infrastructure.Security;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure
{
    [TestFixture]
    public class ApiKeyProtectionServiceTests
    {
        private const string SettingsFile = "settings.json";
        private const string ProvidersFile = "providers.json";
        private const string SubAgentsFile = "subagents.json";

        private InMemoryFileSystem _fs;
        private InMemoryKeyFile _settings;
        private InMemoryKeyFile _providers;
        private InMemoryKeyFile _subAgents;
        private string _lockFolder;

        [SetUp]
        public void SetUp()
        {
            _fs = new InMemoryFileSystem();
            _settings = new InMemoryKeyFile(_fs, SettingsFile) { IsSettingsFile = true };
            _providers = new InMemoryKeyFile(_fs, ProvidersFile);
            _subAgents = new InMemoryKeyFile(_fs, SubAgentsFile);
            _lockFolder = Path.Combine(Path.GetTempPath(), "lmlocal-service-tests", Guid.NewGuid().ToString("N"));
        }

        [TearDown]
        public void TearDown()
        {
            try { Directory.Delete(_lockFolder, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        private ApiKeyProtectionService CreateService()
        {
            return new ApiKeyProtectionService(CreateLock(), _settings, _providers, _subAgents);
        }

        private ApiKeyFileLock CreateLock()
        {
            return new ApiKeyFileLock(Path.Combine(_lockFolder, "api-keys.lock"), TimeSpan.FromMilliseconds(500));
        }

        private async Task WritePlainFilesAsync()
        {
            await WriteAsync(SettingsFile, "{\"ApiKey\":\"sk-main\",\"ProtectApiKeysOnDisk\":false}");
            await WriteAsync(ProvidersFile, "{\"providers\":[{\"customApiKey\":\"sk-profile\"}]}");
            await WriteAsync(SubAgentsFile, "{\"customApiKey\":\"sk-agent\"}");
        }

        private Task WriteAsync(string path, string json)
        {
            return _fs.WriteAllBytesAsync(path, Encoding.UTF8.GetBytes(json));
        }

        [Test]
        public async Task SetModeAsync_EncryptsEveryFile_AndStoresTheFlag()
        {
            await WritePlainFilesAsync();

            ApiKeyProtectionResult result = await CreateService().SetModeAsync(true);

            Assert.That(result.Success, Is.True);
            Assert.That(result.Error, Is.Null);
            Assert.That(result.Status.Protected, Is.True);
            Assert.That(await _fs.ReadAllTextAsync(SettingsFile), Does.Contain(ApiKeyProtection.ValuePrefix));
            Assert.That(await _fs.ReadAllTextAsync(ProvidersFile), Does.Contain(ApiKeyProtection.ValuePrefix));
            Assert.That(await _fs.ReadAllTextAsync(SubAgentsFile), Does.Contain(ApiKeyProtection.ValuePrefix));
            Assert.That(result.Status.Files.TrueForAll(file => file.MismatchedKeys == 0), Is.True);
        }

        [Test]
        public async Task SetModeAsync_DecryptsEveryFile_AndClearsTheFlag()
        {
            await WritePlainFilesAsync();
            ApiKeyProtectionService service = CreateService();
            await service.SetModeAsync(true);

            ApiKeyProtectionResult result = await service.SetModeAsync(false);

            Assert.That(result.Success, Is.True);
            Assert.That(result.Status.Protected, Is.False);
            Assert.That(await _fs.ReadAllTextAsync(SettingsFile), Does.Contain("sk-main"));
            Assert.That(await _fs.ReadAllTextAsync(ProvidersFile), Does.Contain("sk-profile"));
            Assert.That(await _fs.ReadAllTextAsync(SubAgentsFile), Does.Contain("sk-agent"));
            Assert.That(await _fs.ReadAllTextAsync(SettingsFile), Does.Contain("\"ProtectApiKeysOnDisk\": false"));
        }

        [Test]
        public async Task SetModeAsync_LeavesTheModeUnchanged_WhenSettingsCannotBeRewritten()
        {
            await WritePlainFilesAsync();
            _settings.Readable = false;

            ApiKeyProtectionResult result = await CreateService().SetModeAsync(true);

            Assert.That(result.Success, Is.False);
            Assert.That(result.Status.Protected, Is.False);
            Assert.That(await _fs.ReadAllTextAsync(ProvidersFile), Does.Not.Contain(ApiKeyProtection.ValuePrefix));
        }

        [TestCase(true)]
        [TestCase(false)]
        public async Task SetModeAsync_RestoresThePreviousMode_WhenAFileFails(bool protect)
        {
            await WritePlainFilesAsync();
            ApiKeyProtectionService service = CreateService();
            await service.SetModeAsync(!protect);
            _subAgents.Rewritable = false;

            ApiKeyProtectionResult result = await service.SetModeAsync(protect);

            Assert.That(result.Success, Is.False);
            Assert.That(result.Error, Does.Contain("not changed").And.Contain(SubAgentsFile));
            Assert.That(result.Status.Protected, Is.EqualTo(!protect));
            Assert.That(result.Status.Files.TrueForAll(file => file.MismatchedKeys == 0), Is.True);
        }

        [Test]
        public async Task SetModeAsync_RestoresThePreviousMode_WhenAFileStillHoldsPlainKeys()
        {
            await WritePlainFilesAsync();
            _providers.SkipConversion = true;

            ApiKeyProtectionResult result = await CreateService().SetModeAsync(true);

            Assert.That(result.Success, Is.False);
            Assert.That(result.Error, Does.Contain(ProvidersFile));
            Assert.That(result.Status.Protected, Is.False);
            Assert.That(await _fs.ReadAllTextAsync(SubAgentsFile), Does.Contain("sk-agent"));
        }

        [Test]
        public async Task SetModeAsync_WritesNothing_WhenAFileIsNotValidJson()
        {
            await WritePlainFilesAsync();
            await WriteAsync(SubAgentsFile, "{ broken");
            string settingsBefore = await _fs.ReadAllTextAsync(SettingsFile);

            ApiKeyProtectionResult result = await CreateService().SetModeAsync(true);

            Assert.That(result.Success, Is.False);
            Assert.That(result.Error, Does.Contain(SubAgentsFile));
            Assert.That(await _fs.ReadAllTextAsync(SettingsFile), Is.EqualTo(settingsBefore));
            Assert.That(await _fs.ReadAllTextAsync(SubAgentsFile), Is.EqualTo("{ broken"));
        }

        [Test]
        public async Task SetModeAsync_KeepsTheOtherFilesInTheNewMode_WhenSettingsCannotBeRestored()
        {
            await WritePlainFilesAsync();
            _settings.RewritesLeft = 1;
            _subAgents.Rewritable = false;

            ApiKeyProtectionResult result = await CreateService().SetModeAsync(true);

            Assert.That(result.Success, Is.False);
            Assert.That(result.Error, Does.Contain("not fully restored").And.Contain(SettingsFile));
            Assert.That(result.Status.Protected, Is.True);
            Assert.That(await _fs.ReadAllTextAsync(ProvidersFile), Does.Contain(ApiKeyProtection.ValuePrefix));
        }

        [Test]
        public async Task SetModeAsync_Succeeds_WhenAKeyCannotBeDecryptedHere()
        {
            await WritePlainFilesAsync();
            await WriteAsync(ProvidersFile, "{\"providers\":[{\"customApiKey\":\"" + ApiKeyProtection.ValuePrefix + "AAAA\"}]}");

            ApiKeyProtectionResult result = await CreateService().SetModeAsync(false);

            Assert.That(result.Success, Is.True);
            Assert.That(result.Status.Files.Find(file => file.FileName == ProvidersFile).UnreadableKeys, Is.EqualTo(1));
        }

        [Test]
        public async Task SetModeAsync_Succeeds_AfterAFailedAttempt()
        {
            await WritePlainFilesAsync();
            _providers.Rewritable = false;
            ApiKeyProtectionService service = CreateService();
            await service.SetModeAsync(true);

            _providers.Rewritable = true;
            ApiKeyProtectionResult result = await service.SetModeAsync(true);

            Assert.That(result.Success, Is.True);
            Assert.That(await _fs.ReadAllTextAsync(ProvidersFile), Does.Contain(ApiKeyProtection.ValuePrefix));
        }

        [Test]
        public async Task GetStatusAsync_ReportsPlainText_WhenNothingIsEncrypted()
        {
            await WritePlainFilesAsync();

            ApiKeyProtectionStatus status = await CreateService().GetStatusAsync();

            Assert.That(status.Protected, Is.False);
            Assert.That(status.Error, Is.Null);
            Assert.That(status.Files.Count, Is.EqualTo(3));
            Assert.That(status.Files.TrueForAll(file => file.MismatchedKeys == 0), Is.True);
        }

        [Test]
        public async Task GetStatusAsync_ReportsMissingFiles()
        {
            ApiKeyProtectionStatus status = await CreateService().GetStatusAsync();

            Assert.That(status.Protected, Is.False);
            Assert.That(status.Files.Count, Is.EqualTo(3));
            Assert.That(status.Files.TrueForAll(file => file.Readable && file.MismatchedKeys == 0), Is.True);
        }

        [Test]
        public async Task GetStatusAsync_ReportsKeysThatCannotBeDecryptedHere()
        {
            await WriteAsync(ProvidersFile, "{\"providers\":[{\"customApiKey\":\"" + ApiKeyProtection.ValuePrefix + "AAAA\"}]}");

            ApiKeyProtectionStatus status = await CreateService().GetStatusAsync();

            Assert.That(status.Files.Find(file => file.FileName == ProvidersFile).UnreadableKeys, Is.EqualTo(1));
        }

        [Test]
        public async Task SetModeAsync_EncryptsAndDecryptsTheModelKeyOfScriptsJson()
        {
            var settingsManager = new Moq.Mock<LMLocal.Application.Abstractions.Ports.ISettingsManager>();
            settingsManager.SetupGet(s => s.LocalAppDataFolder).Returns("LMLocalChatServiceTests");
            var scripts = new LMLocal.Infrastructure.Tooling.Scripts.ScriptsConfigManager(_fs, settingsManager.Object, null, SettingsFile);
            await WriteAsync(SettingsFile, "{\"ApiKey\":\"sk-main\",\"ProtectApiKeysOnDisk\":false}");
            await WriteAsync(scripts.FilePath, "{\"EnableScripts\":true,\"Model\":{\"providerType\":\"lmstudio\",\"baseUrl\":\"http://localhost:1234\",\"apiKey\":\"sk-script\",\"modelId\":\"m\"}}");

            var service = new ApiKeyProtectionService(CreateLock(), _settings, _providers, _subAgents, scripts);

            ApiKeyProtectionResult result = await service.SetModeAsync(true);

            Assert.That(result.Success, Is.True, result.Error);
            string protectedJson = await _fs.ReadAllTextAsync(scripts.FilePath);
            Assert.That(protectedJson, Does.Contain(ApiKeyProtection.ValuePrefix));
            Assert.That(protectedJson, Does.Not.Contain("sk-script"));

            ApiKeyProtectionResult back = await service.SetModeAsync(false);

            Assert.That(back.Success, Is.True, back.Error);
            Assert.That(await _fs.ReadAllTextAsync(scripts.FilePath), Does.Contain("sk-script"));
        }

        private class InMemoryKeyFile : IApiKeyFile
        {
            private readonly InMemoryFileSystem _fs;

            public InMemoryKeyFile(InMemoryFileSystem fs, string path)
            {
                _fs = fs;
                FilePath = path;
            }

            public string FilePath { get; }

            public bool IsSettingsFile { get; set; }

            public bool Readable { get; set; } = true;

            public bool Rewritable { get; set; } = true;

            public bool SkipConversion { get; set; }

            public int RewritesLeft { get; set; } = int.MaxValue;

            public async Task<string> ReadRawAsync(CancellationToken cancellationToken = default)
            {
                if (!Readable)
                    throw new IOException("cannot read " + FilePath);

                if (!_fs.FileExists(FilePath))
                    return null;

                return await _fs.ReadAllTextAsync(FilePath, cancellationToken).ConfigureAwait(false);
            }

            public async Task<bool> RewriteKeysAsync(bool protect, CancellationToken cancellationToken = default)
            {
                if (!Rewritable || RewritesLeft-- <= 0)
                    return false;

                if (SkipConversion)
                    return true;

                string raw = await ReadRawAsync(cancellationToken).ConfigureAwait(false);
                if (raw == null)
                    return true;

                if (IsSettingsFile)
                {
                    raw = ApiKeyProtection.SetModeFlag(raw, protect);
                    if (raw == null)
                        return false;
                }

                string rewritten = protect ? ApiKeyProtection.ProtectJson(raw) : ApiKeyProtection.UnprotectJson(raw);
                await _fs.WriteAllBytesAsync(FilePath, Encoding.UTF8.GetBytes(rewritten), cancellationToken).ConfigureAwait(false);
                return true;
            }
        }
    }
}
