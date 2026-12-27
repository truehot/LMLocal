using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Core.Common;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.Security;
using LMLocal.Infrastructure.Tooling.Scripts;
using LMLocal.Tests.Unit.Infrastructure;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Tooling
{
    /// <summary>
    /// Tests of <see cref="ScriptsConfigFile"/>: defaults, normalization of hand-edited values and the check that keeps the API keys hidden.
    /// </summary>
    [TestFixture]
    public class ScriptsConfigTests
    {
        private static string ChatFolder => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "LMLocalChat");

        [Test]
        public void CreateDefault_ScriptsAreOffAndEveryRunIsConfirmed()
        {
            ScriptsConfigFile config = ScriptsConfigFile.CreateDefault();

            Assert.That(config.EnableScripts, Is.False);
            Assert.That(config.NormalizeApprovalMode(), Is.EqualTo(ToolApprovalModes.Ask));
            Assert.That(config.ScriptFolder, Is.EqualTo(ScriptsConfigFile.DefaultScriptFolder));
            Assert.That(config.TimeoutSeconds, Is.EqualTo(ScriptsConfigFile.DefaultTimeoutSeconds));
            Assert.That(config.MemoryLimitMb, Is.EqualTo(ScriptsConfigFile.DefaultMemoryLimitMb));
            Assert.That(config.Validate(ChatFolder), Is.Null);
        }

        [Test]
        public void CreateDefault_ReadFoldersPointInsideChatFolder()
        {
            ScriptsConfigFile config = ScriptsConfigFile.CreateDefault();

            Assert.That(config.ReadFolders, Is.Not.Empty);
            Assert.That(config.ReadFolders.Select(f => f.Alias), Is.EqualTo(new[] { "chathistory", "subagentslogs", "logs", "usage" }));

            foreach (ScriptsReadFolder folder in config.ReadFolders)
                Assert.That(folder.Path, Does.StartWith(ChatFolder), folder.Alias);
        }

        [TestCase(@"ChatHistory", true)]
        [TestCase(@"usage\", true)]
        [TestCase(@"ChatHistory\no-solution", false)]
        [TestCase(@"Approvals", false)]
        public void GetChatFolderDescription_OnlyForTheLogFolderItself(string inside, bool described)
        {
            string description = ScriptsConfigFile.GetChatFolderDescription(Path.Combine(ChatFolder, inside), ChatFolder);

            Assert.That(description, described ? Is.Not.Null : Is.Null);
        }

        [Test]
        public void GetChatFolderDescription_FolderOutsideTheChatFolder_HasNone()
        {
            Assert.That(ScriptsConfigFile.GetChatFolderDescription(@"D:\Data\ChatHistory", ChatFolder), Is.Null);
        }

        [Test]
        public void Normalize_UnknownApprovalMode_AsksEveryTime()
        {
            var config = new ScriptsConfigFile { ApprovalMode = "whatever" };

            config.Normalize();

            Assert.That(config.ApprovalMode, Is.EqualTo(ToolApprovalModes.Ask));
        }

        [Test]
        public void Normalize_MissingApprovalMode_AsksEveryTime()
        {
            var config = new ScriptsConfigFile();

            config.Normalize();

            Assert.That(config.ApprovalMode, Is.EqualTo(ToolApprovalModes.Ask));
        }

        [Test]
        public void Normalize_OutOfRangeLimits_FallBackIntoRange()
        {
            var config = new ScriptsConfigFile { TimeoutSeconds = 100000, MemoryLimitMb = 0, ScriptFolder = "  ", ReadFolders = null };

            config.Normalize();

            Assert.That(config.TimeoutSeconds, Is.EqualTo(3600));
            Assert.That(config.MemoryLimitMb, Is.EqualTo(ScriptsConfigFile.DefaultMemoryLimitMb));
            Assert.That(config.ScriptFolder, Is.EqualTo(ScriptsConfigFile.DefaultScriptFolder));
            Assert.That(config.ReadFolders, Is.Not.Null);
        }

        [Test]
        public void Validate_ReadFolderEqualToChatFolder_IsRejected()
        {
            var config = new ScriptsConfigFile
            {
                ReadFolders = new List<ScriptsReadFolder> { new ScriptsReadFolder { Alias = "chat", Path = ChatFolder } }
            };

            Assert.That(config.Validate(ChatFolder), Is.Not.Null);
        }

        [Test]
        public void Validate_ReadFolderContainingChatFolder_IsRejected()
        {
            var config = new ScriptsConfigFile
            {
                ReadFolders = new List<ScriptsReadFolder>
                {
                    new ScriptsReadFolder { Alias = "appdata", Path = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData) }
                }
            };

            Assert.That(config.Validate(ChatFolder), Is.Not.Null);
        }

        [TestCase("backup")]
        [TestCase("WebViewData")]
        [TestCase(@"WebViewData\EBWebView")]
        [TestCase("McpApprovals")]
        [TestCase("Approvals")]
        public void Validate_ChatSubfolderOutsideLogs_IsRejected(string subfolder)
        {
            var config = new ScriptsConfigFile
            {
                ReadFolders = new List<ScriptsReadFolder> { new ScriptsReadFolder { Alias = "x", Path = Path.Combine(ChatFolder, subfolder) } }
            };

            Assert.That(config.Validate(ChatFolder), Is.Not.Null);
        }

        [TestCase("ChatHistory")]
        [TestCase(@"ChatHistory\2026-12")]
        [TestCase("ChatHistory_Old")]
        [TestCase("SubAgentsLogs")]
        [TestCase("logs")]
        [TestCase("Usage")]
        public void Validate_ChatLogFolder_IsAccepted(string subfolder)
        {
            var config = new ScriptsConfigFile
            {
                ReadFolders = new List<ScriptsReadFolder> { new ScriptsReadFolder { Alias = "x", Path = Path.Combine(ChatFolder, subfolder) } }
            };

            Assert.That(config.Validate(ChatFolder), Is.Null);
        }

        [Test]
        public void Validate_DefaultConfiguration_IsAccepted()
        {
            Assert.That(ScriptsConfigFile.CreateDefault().Validate(ChatFolder), Is.Null);
        }

        [Test]
        public void Validate_DescriptionOverTheLimit_IsRejected()
        {
            var config = new ScriptsConfigFile
            {
                ReadFolders = new List<ScriptsReadFolder>
                {
                    new ScriptsReadFolder
                    {
                        Alias = "logs",
                        Path = Path.Combine(ChatFolder, "Logs"),
                        Description = new string('x', ScriptsReadFolder.MaxDescriptionLength + 1)
                    }
                }
            };

            Assert.That(config.Validate(ChatFolder), Does.Contain("description"));
        }

        [Test]
        public void Validate_DescriptionWithALineBreak_IsRejected()
        {
            var config = new ScriptsConfigFile
            {
                ReadFolders = new List<ScriptsReadFolder>
                {
                    new ScriptsReadFolder { Alias = "logs", Path = Path.Combine(ChatFolder, "Logs"), Description = "one\ntwo" }
                }
            };

            Assert.That(config.Validate(ChatFolder), Does.Contain("single line"));
        }

        [Test]
        public void Validate_DescriptionOfTheLimitLength_IsAccepted()
        {
            var config = new ScriptsConfigFile
            {
                ReadFolders = new List<ScriptsReadFolder>
                {
                    new ScriptsReadFolder
                    {
                        Alias = "logs",
                        Path = Path.Combine(ChatFolder, "Logs"),
                        Description = new string('x', ScriptsReadFolder.MaxDescriptionLength)
                    }
                }
            };

            Assert.That(config.Validate(ChatFolder), Is.Null);
        }

        [Test]
        public void Validate_RelativeFolder_IsRejected()
        {
            var config = new ScriptsConfigFile
            {
                ReadFolders = new List<ScriptsReadFolder> { new ScriptsReadFolder { Alias = "logs", Path = "Logs" } }
            };

            Assert.That(config.Validate(ChatFolder), Is.Not.Null);
        }

        [Test]
        public void Validate_DuplicateAlias_IsRejected()
        {
            string folder = Path.Combine(ChatFolder, "Logs");

            var config = new ScriptsConfigFile
            {
                ReadFolders = new List<ScriptsReadFolder>
                {
                    new ScriptsReadFolder { Alias = "logs", Path = folder },
                    new ScriptsReadFolder { Alias = "LOGS", Path = folder }
                }
            };

            Assert.That(config.Validate(ChatFolder), Is.Not.Null);
        }

        [Test]
        public void Validate_AliasWithSeparator_IsRejected()
        {
            var config = new ScriptsConfigFile
            {
                ReadFolders = new List<ScriptsReadFolder> { new ScriptsReadFolder { Alias = "a:b", Path = Path.Combine(ChatFolder, "Logs") } }
            };

            Assert.That(config.Validate(ChatFolder), Is.Not.Null);
        }

        [Test]
        public void Normalize_AutoPreset_IsLowerCased()
        {
            var config = new ScriptsConfigFile { ScriptFolder = "  AUTO  " };

            config.Normalize();

            Assert.That(config.ScriptFolder, Is.EqualTo(ScriptsFolderPresets.Auto));
        }

        [Test]
        public void Normalize_WhitespaceScriptFolder_StaysEmpty()
        {
            var config = new ScriptsConfigFile { ScriptFolder = "   " };

            config.Normalize();

            Assert.That(config.ScriptFolder, Is.Empty);
        }

        [TestCase("")]
        [TestCase("auto")]
        [TestCase(".lmlocal/scripts")]
        [TestCase(".claude/scripts")]
        [TestCase(".github/scripts")]
        [TestCase(".agents/scripts")]
        [TestCase("Tools/Scripts")]
        public void Validate_ScriptFolderPresetOrRelativePath_IsAccepted(string folder)
        {
            var config = new ScriptsConfigFile { ScriptFolder = folder };

            Assert.That(config.Validate(ChatFolder), Is.Null);
        }

        [Test]
        public void Validate_ScriptFolderOutsideChatFolder_IsAccepted()
        {
            var config = new ScriptsConfigFile { ScriptFolder = Path.Combine(Path.GetTempPath(), "lmlocal-scripts") };

            Assert.That(config.Validate(ChatFolder), Is.Null);
        }

        [Test]
        public void Validate_ScriptFolderInTheChatScriptsFolder_IsAccepted()
        {
            var config = new ScriptsConfigFile { ScriptFolder = Path.Combine(ChatFolder, "Scripts") };

            Assert.That(config.Validate(ChatFolder), Is.Null);
        }

        [Test]
        public void Validate_ScriptFolderPointingAtChatFolder_IsRejected()
        {
            var config = new ScriptsConfigFile { ScriptFolder = ChatFolder };

            Assert.That(config.Validate(ChatFolder), Is.Not.Null);
        }

        [Test]
        public void Validate_ScriptFolderContainingChatFolder_IsRejected()
        {
            var config = new ScriptsConfigFile { ScriptFolder = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData) };

            Assert.That(config.Validate(ChatFolder), Is.Not.Null);
        }

        [TestCase("backup")]
        [TestCase("WebViewData")]
        [TestCase(@"WebViewData\EBWebView")]
        public void Validate_ScriptFolderInAChatSubfolder_IsRejected(string subfolder)
        {
            var config = new ScriptsConfigFile { ScriptFolder = Path.Combine(ChatFolder, subfolder) };

            Assert.That(config.Validate(ChatFolder), Is.Not.Null);
        }

        [TestCase("../escape")]
        [TestCase(@"..\escape")]
        [TestCase("Scripts/../../escape")]
        public void Validate_RelativeScriptFolderEscapingTheSolution_IsRejected(string folder)
        {
            var config = new ScriptsConfigFile { ScriptFolder = folder };

            Assert.That(config.Validate(ChatFolder), Is.Not.Null);
        }

        [Test]
        public async Task Manager_MissingFile_ReturnsDefaults()
        {
            var manager = new ScriptsConfigManager(new InMemoryFileSystem(), new TestSettingsManager { LocalAppDataFolder = "LMLocalChat" });

            ScriptsConfigFile config = await manager.GetAsync();

            Assert.That(config.EnableScripts, Is.False);
            Assert.That(config.NormalizeApprovalMode(), Is.EqualTo(ToolApprovalModes.Ask));
        }

        [Test]
        public void RemoveUnsafe_DropsOnlyTheFoldersValidateRejects()
        {
            ScriptsConfigFile config = ScriptsConfigFile.CreateDefault();
            config.ReadFolders.Add(new ScriptsReadFolder { Alias = "keys", Path = ChatFolder });
            config.ReadFolders.Add(new ScriptsReadFolder { Alias = "docs", Path = @"C:\Docs" });
            config.ScriptFolder = ChatFolder;

            List<string> problems = config.RemoveUnsafe(ChatFolder);

            Assert.That(problems.Count, Is.EqualTo(2));
            Assert.That(config.ReadFolders.Select(f => f.Alias), Does.Not.Contain("keys").And.Contain("docs").And.Contain("chathistory"));
            Assert.That(config.ScriptFolder, Is.EqualTo(ScriptsConfigFile.DefaultScriptFolder));
            Assert.That(config.Validate(ChatFolder), Is.Null);
        }

        [Test]
        public void RemoveUnsafe_DescriptionOverTheLimit_DropsTheFolderLikeAnyOtherProblem()
        {
            var config = new ScriptsConfigFile
            {
                ReadFolders = new List<ScriptsReadFolder>
                {
                    new ScriptsReadFolder { Alias = "logs", Path = Path.Combine(ChatFolder, "Logs"), Description = new string('x', ScriptsReadFolder.MaxDescriptionLength + 1) }
                }
            };

            List<string> problems = config.RemoveUnsafe(ChatFolder);

            Assert.That(config.ReadFolders, Is.Empty);
            Assert.That(problems, Has.Exactly(1).Items);
        }

        [Test]
        public async Task Manager_HandEditedFileWithTheKeysFolder_IsReadWithoutIt()
        {
            var fileSystem = new InMemoryFileSystem();
            var manager = new ScriptsConfigManager(fileSystem, new TestSettingsManager { LocalAppDataFolder = "LMLocalChat" });
            string keys = manager.ChatFolder.Replace("\\", "\\\\");
            await fileSystem.WriteAllBytesAsync(manager.FilePath, System.Text.Encoding.UTF8.GetBytes(
                "{\"EnableScripts\":true,\"ReadFolders\":[{\"alias\":\"keys\",\"path\":\"" + keys + "\"}]}"));

            ScriptsConfigFile config = await manager.GetAsync();

            Assert.That(config.EnableScripts, Is.True);
            Assert.That(config.ReadFolders, Is.Empty);
        }

        [Test]
        public async Task Manager_SetEnabled_WritesAndReadsBack()
        {
            var fileSystem = new InMemoryFileSystem();
            var manager = new ScriptsConfigManager(fileSystem, new TestSettingsManager { LocalAppDataFolder = "LMLocalChat" });

            await manager.SetEnabledAsync(true);

            Assert.That((await manager.GetAsync()).EnableScripts, Is.True);
            Assert.That(fileSystem.FileExists(manager.FilePath), Is.True);
        }

        [Test]
        public async Task Manager_SetApprovalMode_WritesAndReadsBack()
        {
            var manager = new ScriptsConfigManager(new InMemoryFileSystem(), new TestSettingsManager { LocalAppDataFolder = "LMLocalChat" });

            await manager.SetApprovalModeAsync(ToolApprovalModes.Ask);

            Assert.That((await manager.GetAsync()).NormalizeApprovalMode(), Is.EqualTo(ToolApprovalModes.Ask));
        }

        [Test]
        public async Task Manager_UpdateReadFolderOfChatFolder_Throws()
        {
            var manager = new ScriptsConfigManager(new InMemoryFileSystem(), new TestSettingsManager { LocalAppDataFolder = "LMLocalChat" });

            ScriptsConfigFile config = ScriptsConfigFile.CreateDefault();
            config.ReadFolders.Add(new ScriptsReadFolder { Alias = "keys", Path = ChatFolder });

            Assert.ThrowsAsync<InvalidOperationException>(async () => await manager.UpdateAsync(config));

            Assert.That((await manager.GetAsync()).ReadFolders.Select(f => f.Alias), Has.No.Member("keys"));
        }

        [Test]
        public async Task Manager_ReadsFileWrittenByHand()
        {
            var fileSystem = new InMemoryFileSystem();
            var manager = new ScriptsConfigManager(fileSystem, new TestSettingsManager { LocalAppDataFolder = "LMLocalChat" });

            await manager.UpdateAsync(ScriptsConfigFile.CreateDefault());
            await manager.SetEnabledAsync(true);

            Assert.That((await manager.GetAsync()).EnableScripts, Is.True);
        }

        [Test]
        public void OldFile_WithoutModelFields_KeepsModelCallsOffAndToolsNone()
        {
            ScriptsConfigFile config = "{\"EnableScripts\":true,\"TimeoutSeconds\":600,\"MemoryLimitMb\":512}".FromJson<ScriptsConfigFile>();

            config.Normalize();

            Assert.That(config.EnableModelCalls, Is.False);
            Assert.That(config.ModelToolAccess, Is.EqualTo(ScriptsModelToolAccess.None));
            Assert.That(config.Model, Is.Null);
            Assert.That(config.MaxModelCalls, Is.EqualTo(ScriptsConfigFile.DefaultMaxModelCalls));
            Assert.That(config.TimeoutSeconds, Is.EqualTo(600), "a saved 600 s stays 600 s under the new maximum");
        }

        [TestCase(3600, 3600)]
        [TestCase(4000, 3600)]
        public void Normalize_TimeoutAtOrAboveTheMaximum_IsKeptAt3600(int seconds, int expected)
        {
            var config = new ScriptsConfigFile { TimeoutSeconds = seconds };

            config.Normalize();

            Assert.That(config.TimeoutSeconds, Is.EqualTo(expected));
        }

        [Test]
        public async Task Manager_UpdateReadsBackTheModelConnection()
        {
            var manager = new ScriptsConfigManager(new InMemoryFileSystem(), new TestSettingsManager { LocalAppDataFolder = "LMLocalChat" });

            ScriptsConfigFile config = ScriptsConfigFile.CreateDefault();
            config.EnableModelCalls = true;
            config.ModelToolAccess = ScriptsModelToolAccess.Read;
            config.MaxModelCalls = 25;
            config.Model = new ScriptsModelConfig
            {
                ProviderType = "lmstudio",
                BaseUrl = "http://localhost:1234",
                ApiKey = "sk-script",
                Headers = new Dictionary<string, string> { ["X-Title"] = "scripts" },
                ModelId = "gemma4"
            };

            await manager.UpdateAsync(config);

            ScriptsConfigFile read = await manager.GetAsync();
            Assert.That(read.EnableModelCalls, Is.True);
            Assert.That(read.ModelToolAccess, Is.EqualTo(ScriptsModelToolAccess.Read));
            Assert.That(read.MaxModelCalls, Is.EqualTo(25));
            Assert.That(read.Model.ModelId, Is.EqualTo("gemma4"));
            Assert.That(read.Model.Headers["X-Title"], Is.EqualTo("scripts"));
        }

        [Test]
        public async Task Manager_RewriteKeys_ProtectsAndRestoresTheModelKey()
        {
            var fileSystem = new InMemoryFileSystem();
            var manager = new ScriptsConfigManager(fileSystem, new TestSettingsManager { LocalAppDataFolder = "LMLocalChat" });

            ScriptsConfigFile config = ScriptsConfigFile.CreateDefault();
            config.Model = new ScriptsModelConfig { ProviderType = "lmstudio", BaseUrl = "http://localhost:1234", ApiKey = "sk-script", ModelId = "m" };
            await manager.UpdateAsync(config);

            Assert.That(await manager.RewriteKeysAsync(true), Is.True);
            string raw = await fileSystem.ReadAllTextAsync(manager.FilePath);
            Assert.That(raw, Does.Contain(ApiKeyProtection.ValuePrefix));
            Assert.That(raw, Does.Not.Contain("sk-script"));
            Assert.That((await manager.GetAsync()).Model.ApiKey, Is.EqualTo("sk-script"));

            Assert.That(await manager.RewriteKeysAsync(false), Is.True);
            Assert.That(await fileSystem.ReadAllTextAsync(manager.FilePath), Does.Contain("sk-script"));
        }

        [Test]
        public async Task Manager_ChangingEnabled_KeepsTheProtectedKey()
        {
            var fileSystem = new InMemoryFileSystem();
            await fileSystem.WriteAllBytesAsync("settings.json", System.Text.Encoding.UTF8.GetBytes("{\"ProtectApiKeysOnDisk\":true}"));
            var manager = new ScriptsConfigManager(fileSystem, new TestSettingsManager { LocalAppDataFolder = "LMLocalChat" }, null, "settings.json");

            ScriptsConfigFile config = ScriptsConfigFile.CreateDefault();
            config.Model = new ScriptsModelConfig { ProviderType = "lmstudio", BaseUrl = "http://localhost:1234", ApiKey = "sk-script", ModelId = "m" };
            await manager.UpdateAsync(config);

            string raw = await fileSystem.ReadAllTextAsync(manager.FilePath);
            Assert.That(raw, Does.Contain(ApiKeyProtection.ValuePrefix), "the key is written protected when the settings ask for it");

            await manager.SetEnabledAsync(true);

            raw = await fileSystem.ReadAllTextAsync(manager.FilePath);
            Assert.That(raw, Does.Contain(ApiKeyProtection.ValuePrefix), "turning scripts on keeps the key protected");
            Assert.That(raw, Does.Not.Contain("sk-script"));
            Assert.That((await manager.GetAsync()).Model.ApiKey, Is.EqualTo("sk-script"));
        }

        [Test]
        public async Task Manager_SaveWaitingForTheKeyLock_DoesNotBlockTheKeyRewrite()
        {
            string folder = Path.Combine(Path.GetTempPath(), "lmlocal-scripts-lock-" + Guid.NewGuid().ToString("N"));
            try
            {
                var keyFileLock = new ApiKeyFileLock(Path.Combine(folder, "api-keys.lock"), TimeSpan.FromSeconds(30));
                var manager = new ScriptsConfigManager(new InMemoryFileSystem(), new TestSettingsManager { LocalAppDataFolder = "LMLocalChat" }, keyFileLock, "settings.json");
                Task save;

                using (await keyFileLock.AcquireAsync())
                {
                    save = manager.SetEnabledAsync(true);

                    Task<bool> rewrite = manager.RewriteKeysAsync(true);
                    Task first = await Task.WhenAny(rewrite, Task.Delay(TimeSpan.FromSeconds(5)));

                    Assert.That(first, Is.SameAs(rewrite), "the holder of the key lock must be able to rewrite scripts.json");
                    Assert.That(save.IsCompleted, Is.False, "the save waits for the key lock");
                }

                await save;
                Assert.That((await manager.GetAsync()).EnableScripts, Is.True);
            }
            finally
            {
                if (Directory.Exists(folder))
                    Directory.Delete(folder, true);
            }
        }

        /// <summary>
        /// Settings manager stub that only names the configuration folder.
        /// </summary>
        private sealed class TestSettingsManager : ISettingsManager
        {
            public AppSettings Current => new AppSettings();

            public Task<AppSettings> LoadAsync(System.Threading.CancellationToken cancellationToken = default) => Task.FromResult(new AppSettings());

            public Task SaveAsync(AppSettings settings, System.Threading.CancellationToken cancellationToken = default) => Task.CompletedTask;

            public Task SetAiToolsModeAsync(string mode, System.Threading.CancellationToken cancellationToken = default) => Task.CompletedTask;

            public Task SetSubAgentsEnabledAsync(bool enabled, System.Threading.CancellationToken cancellationToken = default) => Task.CompletedTask;

#pragma warning disable 0067
            public event Action<AppSettings> SettingsChanged;
#pragma warning restore 0067

            public string ApplicationName => "LMLocalChat";
            public string SettingsFileName => "settings.json";
            public string LocalAppDataFolder { get; set; } = "LMLocalChat";
            public string LocalAppSettingFileName => "settings.json";
            public string LocalAppInstructionsFileName => "instructions.json";
            public string LocalAppMcpFileName => "mcp.json";
            public string WebViewUserDataFolder => "WebViewData";
            public string ChatHistoryFolder => "ChatHistory";
            public string ChatHistoryFileLabel => "log";
            public string HtmlResourcePath => "Resources/app.html";
            public string VirtualHostName => "app.local";
            public string SystemPrompt => string.Empty;
            public int BatchIntervalMs => 100;
            public int WindowSeconds => 5;
            public int RequestTimeoutSeconds => 105;
            public string SnapshotFolder => "Snapshots";
            public string LocalSnapshotsFileName => "manifest.json";
            public string UserAgent => "LMLocalChat/1.0";
            public string AssistantPlaceholder => string.Empty;
        }
    }
}
