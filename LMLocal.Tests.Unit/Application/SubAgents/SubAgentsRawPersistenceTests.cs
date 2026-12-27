using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Core.Common;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.SubAgents;
using LMLocal.Infrastructure.Tooling;
using LMLocal.Infrastructure.Tooling.BuiltInVs;
using LMLocal.Tests.Unit.Infrastructure;
using Moq;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Application.SubAgents
{
    // =========================================================================
    // Manager — v4.2/v4.5: raw persistence of enabled flags.
    // SaveAsync/UpdateEnabledFlagsAsync must write the RAW config (no top-level
    // defaults baked into agents, no null literals) and keep the in-memory
    // snapshot EFFECTIVE (inherited defaults applied).
    // =========================================================================

    [TestFixture]
    public class SubAgentsRawPersistenceTests
    {
        private static (SubAgentsConfigManager Manager, InMemoryFileSystem Fs, string FilePath) CreateManager(List<ToolDefinition> tools = null)
        {
            var fs = new InMemoryFileSystem();
            var settings = new Mock<ISettingsManager>();
            settings.Setup(s => s.LocalAppDataFolder).Returns("LMLocalChatUnit");

            var builtInTools = new Mock<IBuiltInVsToolProvider>();
            builtInTools.Setup(b => b.GetAllToolDefinitionsUnfiltered())
                .Returns(tools ?? new List<ToolDefinition>());

            var manager = new SubAgentsConfigManager(fs, settings.Object, builtInTools.Object);

            var filePath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "LMLocalChatUnit",
                "subagents.json");

            return (manager, fs, filePath);
        }

        private static void WriteConfig(InMemoryFileSystem fs, string filePath, string json)
        {
            fs.WriteAllBytesAsync(filePath, System.Text.Encoding.UTF8.GetBytes(json)).GetAwaiter().GetResult();
        }

        private static string ReadFileText(InMemoryFileSystem fs, string filePath)
        {
            return fs.ReadAllTextAsync(filePath).GetAwaiter().GetResult();
        }

        // ---------------------------------------------------------------------
        // UpdateEnabledFlagsAsync writes the file
        // ---------------------------------------------------------------------

        [Test]
        public async Task UpdateEnabledFlags_WritesFile()
        {
            var (manager, fs, path) = CreateManager();
            WriteConfig(fs, path, @"{ ""agents"": [ { ""id"": ""coder"", ""description"": ""A"", ""customBaseUrl"": ""http://localhost:1234"", ""model"": ""m"", ""enabled"": true } ] }");

            var errors = await manager.UpdateEnabledFlagsAsync(
                new List<SubAgentEnabledFlag> { new SubAgentEnabledFlag { Id = "coder", Enabled = false } });

            Assert.That(errors, Is.Empty);

            var saved = ReadFileText(fs, path).FromJson<SubAgentsConfig>();
            Assert.That(saved.Agents[0].Enabled, Is.False);
        }

        [Test]
        public async Task UpdateEnabledFlags_KeepsThePromptsAsWritten()
        {
            const string prompt = "# 2. TOOL ROUTING (IF -> THEN)\n- IF resolving C# SYMBOL -> CALL `get_symbol_info`.";
            var (manager, fs, path) = CreateManager();
            WriteConfig(fs, path, new SubAgentsConfig
            {
                Agents = new List<SubAgentDefinition>
                {
                    new SubAgentDefinition { Id = "coder", Description = "A", CustomBaseUrl = "http://localhost:1234", Model = "m", Enabled = true, System = prompt }
                }
            }.ToJson());

            var errors = await manager.UpdateEnabledFlagsAsync(
                new List<SubAgentEnabledFlag> { new SubAgentEnabledFlag { Id = "coder", Enabled = false } });

            Assert.That(errors, Is.Empty);
            Assert.That(ReadFileText(fs, path).FromJson<SubAgentsConfig>().Agents[0].System, Is.EqualTo(prompt));
        }

        [Test]
        public async Task UpdateEnabledFlags_PreservesRawAgentFields()
        {
            var (manager, fs, path) = CreateManager();
            WriteConfig(fs, path, @"{ ""model"": ""root-model"", ""customBaseUrl"": ""http://localhost:1234"", ""agents"": [ { ""id"": ""coder"", ""description"": ""A"", ""enabled"": true } ] }");

            var errors = await manager.UpdateEnabledFlagsAsync(new List<SubAgentEnabledFlag>());
            Assert.That(errors, Is.Empty);

            var fileText = ReadFileText(fs, path);
            var saved = fileText.FromJson<SubAgentsConfig>();

            // Root default stays in the file...
            Assert.That(saved.Model, Is.EqualTo("root-model"));
            // ...but is NOT baked into the agent.
            Assert.That(string.IsNullOrWhiteSpace(saved.Agents[0].Model), Is.True);
        }

        [Test]
        public async Task UpdateEnabledFlags_KeepsRootDefaults()
        {
            var (manager, fs, path) = CreateManager();
            WriteConfig(fs, path, @"{ ""model"": ""root-model"", ""temperature"": 0.1, ""timeoutSeconds"": 480, ""customBaseUrl"": ""http://localhost:1234"", ""agents"": [ { ""id"": ""coder"", ""description"": ""A"", ""enabled"": true } ] }");

            var errors = await manager.UpdateEnabledFlagsAsync(new List<SubAgentEnabledFlag>());
            Assert.That(errors, Is.Empty);

            var saved = ReadFileText(fs, path).FromJson<SubAgentsConfig>();
            Assert.That(saved.Model, Is.EqualTo("root-model"));
            Assert.That(saved.Temperature, Is.EqualTo(0.1));
            Assert.That(saved.TimeoutSeconds, Is.EqualTo(480));
        }

        [Test]
        public async Task UpdateEnabledFlags_SnapshotStaysEffective()
        {
            var (manager, fs, path) = CreateManager();
            WriteConfig(fs, path, @"{ ""model"": ""root-model"", ""customBaseUrl"": ""http://localhost:1234"", ""agents"": [ { ""id"": ""coder"", ""description"": ""A"", ""enabled"": true } ] }");

            var errors = await manager.UpdateEnabledFlagsAsync(new List<SubAgentEnabledFlag>());
            Assert.That(errors, Is.Empty);

            var snapshot = manager.TryGetSnapshot();
            Assert.That(snapshot.Agents[0].Model, Is.EqualTo("root-model"));
        }

        [Test]
        public async Task UpdateEnabledFlags_ExplicitNull_BecomesAbsent()
        {
            var (manager, fs, path) = CreateManager();
            WriteConfig(fs, path, @"{ ""customApiKey"": null, ""customBaseUrl"": ""http://localhost:1234"", ""agents"": [ { ""id"": ""coder"", ""description"": ""A"", ""model"": ""m"", ""enabled"": true } ] }");

            var errors = await manager.UpdateEnabledFlagsAsync(new List<SubAgentEnabledFlag>());
            Assert.That(errors, Is.Empty);

            var fileText = ReadFileText(fs, path);
            Assert.That(fileText, Does.Not.Contain("customApiKey"));
        }

        [Test]
        public async Task UpdateEnabledFlags_InvalidConfig_FileUntouched()
        {
            var (manager, fs, path) = CreateManager();
            var original = @"{ ""agents"": [ { ""id"": ""coder"", ""description"": ""A"", ""customBaseUrl"": ""http://a"", ""model"": ""m"" }, { ""id"": ""coder"", ""description"": ""B"", ""customBaseUrl"": ""http://b"", ""model"": ""m"" } ] }";
            WriteConfig(fs, path, original);

            var errors = await manager.UpdateEnabledFlagsAsync(new List<SubAgentEnabledFlag>());

            Assert.That(errors, Is.Not.Empty);
            Assert.That(errors.Any(e => e.Contains("not unique") || e.Contains("duplicate")), Is.True);
            Assert.That(ReadFileText(fs, path), Is.EqualTo(original));
        }

        // ---------------------------------------------------------------------
        // SaveAsync validates effective and writes raw
        // ---------------------------------------------------------------------

        [Test]
        public async Task SaveAsync_ValidatesEffective_WritesRaw()
        {
            var (manager, fs, path) = CreateManager();
            var rawJson = @"{ ""model"": ""root-model"", ""customBaseUrl"": ""http://localhost:1234"", ""agents"": [ { ""id"": ""coder"", ""description"": ""A"", ""enabled"": true } ] }";
            WriteConfig(fs, path, rawJson);

            var config = rawJson.FromJson<SubAgentsConfig>();

            await manager.SaveAsync(config);

            var saved = ReadFileText(fs, path).FromJson<SubAgentsConfig>();
            // raw on disk: bare agent, root default NOT baked in
            Assert.That(string.IsNullOrWhiteSpace(saved.Agents[0].Model), Is.True);
            Assert.That(saved.Model, Is.EqualTo("root-model"));

            // snapshot: effective
            Assert.That(manager.TryGetSnapshot().Agents[0].Model, Is.EqualTo("root-model"));
        }

        [Test]
        public void SaveAsync_RejectsInvalidRaw_EvenIfRootWouldFixIt()
        {
            var (manager, fs, path) = CreateManager();
            WriteConfig(fs, path, @"{}");

            // Bare agent with no model and no root model -> must still fail.
            var config = new SubAgentsConfig();
            config.Agents.Add(new SubAgentDefinition
            {
                Id = "coder",
                Description = "A",
                CustomBaseUrl = "http://localhost:1234",
                Enabled = true
            });

            Assert.ThrowsAsync<ArgumentException>(() => manager.SaveAsync(config));
        }

        [Test]
        public async Task SaveAsync_NoNullsWritten()
        {
            var (manager, fs, path) = CreateManager();
            var config = new SubAgentsConfig
            {
                ProviderType = "lmstudio",
                CustomBaseUrl = "http://localhost:1234",
                Model = "root-model"
            };
            config.Agents.Add(new SubAgentDefinition
            {
                Id = "coder",
                Description = "A",
                CustomBaseUrl = "http://localhost:1234",
                Model = "m",
                Enabled = true
            });

            await manager.SaveAsync(config);

            var fileText = ReadFileText(fs, path);
            Assert.That(fileText, Does.Not.Contain("customApiKey"));
            Assert.That(fileText, Does.Not.Contain("temperature"));
        }

        // ---------------------------------------------------------------------
        // Use Active Model must not bake a model into agents without one
        // ---------------------------------------------------------------------

        [Test]
        public async Task UseActiveModel_AgentWithoutModel_NotAdded()
        {
            var (manager, fs, path) = CreateManager();
            WriteConfig(fs, path, @"{ ""customBaseUrl"": ""http://localhost:1234"", ""agents"": [ { ""id"": ""coder"", ""description"": ""A"", ""enabled"": true } ] }");

            var errors = await manager.UpdateEnabledFlagsAsync(
                new List<SubAgentEnabledFlag>(),
                cancellationToken: CancellationToken.None,
                defaults: new SubAgentDefaults { Model = "active-model" });

            Assert.That(errors, Is.Empty);

            var saved = ReadFileText(fs, path).FromJson<SubAgentsConfig>();
            // root updated, agent left raw (no baked model)...
            Assert.That(saved.Model, Is.EqualTo("active-model"));
            Assert.That(string.IsNullOrWhiteSpace(saved.Agents[0].Model), Is.True);
            // ...but effective snapshot shows the inherited model.
            Assert.That(manager.TryGetSnapshot().Agents[0].Model, Is.EqualTo("active-model"));
        }

        // ---------------------------------------------------------------------
        // Use Active Model: empty key/url = clear, null = keep
        // ---------------------------------------------------------------------

        [Test]
        public async Task UseActiveModel_EmptyApiKey_ClearsRootAndAgentKey()
        {
            var (manager, fs, path) = CreateManager();
            WriteConfig(fs, path, @"{ ""providerType"": ""openai"", ""customBaseUrl"": ""https://api.openai.com"", ""customApiKey"": ""old-root-key"", ""model"": ""gpt-4o"", ""agents"": [
                { ""id"": ""coder"", ""description"": ""A"", ""customApiKey"": ""old-agent-key"", ""enabled"": true },
                { ""id"": ""tester"", ""description"": ""B"", ""enabled"": true }
            ] }");

            var errors = await manager.UpdateEnabledFlagsAsync(
                new List<SubAgentEnabledFlag>(),
                cancellationToken: CancellationToken.None,
                defaults: new SubAgentDefaults
                {
                    ProviderType = "lmstudio",
                    CustomBaseUrl = "http://localhost:1234",
                    CustomApiKey = "",
                    Model = "active-model"
                });

            Assert.That(errors, Is.Empty);

            var fileText = ReadFileText(fs, path);
            Assert.That(fileText, Does.Not.Contain("customApiKey"));
            Assert.That(fileText, Does.Not.Contain("old-root-key"));
            Assert.That(fileText, Does.Not.Contain("old-agent-key"));

            var saved = fileText.FromJson<SubAgentsConfig>();
            Assert.That(saved.ProviderType, Is.EqualTo("lmstudio"));
            Assert.That(saved.CustomBaseUrl, Is.EqualTo("http://localhost:1234"));
            Assert.That(saved.Model, Is.EqualTo("active-model"));

            var snapshot = manager.TryGetSnapshot();
            Assert.That(snapshot.Agents[0].CustomApiKey, Is.Null);
            Assert.That(snapshot.Agents[1].CustomApiKey, Is.Null);
        }

        [Test]
        public async Task UseActiveModel_NewApiKey_ReplacesRootAndAgentKey_NotAddedToOthers()
        {
            var (manager, fs, path) = CreateManager();
            WriteConfig(fs, path, @"{ ""customBaseUrl"": ""https://api.a.com"", ""customApiKey"": ""old-root-key"", ""model"": ""m"", ""agents"": [
                { ""id"": ""coder"", ""description"": ""A"", ""customApiKey"": ""old-agent-key"", ""enabled"": true },
                { ""id"": ""tester"", ""description"": ""B"", ""enabled"": true }
            ] }");

            var errors = await manager.UpdateEnabledFlagsAsync(
                new List<SubAgentEnabledFlag>(),
                cancellationToken: CancellationToken.None,
                defaults: new SubAgentDefaults
                {
                    ProviderType = "openai",
                    CustomBaseUrl = "https://api.b.com",
                    CustomApiKey = "new-key",
                    Model = "active-model"
                });

            Assert.That(errors, Is.Empty);

            var saved = ReadFileText(fs, path).FromJson<SubAgentsConfig>();
            Assert.That(saved.CustomApiKey, Is.EqualTo("new-key"));
            Assert.That(saved.Agents[0].CustomApiKey, Is.EqualTo("new-key"));
            Assert.That(saved.Agents[1].CustomApiKey, Is.Null);
        }

        // ---------------------------------------------------------------------
        // Clone
        // ---------------------------------------------------------------------

        [Test]
        public void Clone_DeepCopy_AgentsIndependent()
        {
            var config = new SubAgentsConfig
            {
                Model = "root",
                Agents =
                {
                    new SubAgentDefinition
                    {
                        Id = "coder",
                        Description = "A",
                        CustomBaseUrl = "http://localhost:1234",
                        Model = "m",
                        AllowedTools = new List<string> { "find_files", "grep" }
                    }
                }
            };

            var clone = config.Clone();

            Assert.That(clone, Is.Not.SameAs(config));
            Assert.That(clone.Agents[0], Is.Not.SameAs(config.Agents[0]));
            Assert.That(clone.Agents[0].AllowedTools, Is.Not.SameAs(config.Agents[0].AllowedTools));

            clone.Model = "changed";
            clone.Agents[0].Id = "changed-id";
            clone.Agents[0].AllowedTools.Add("extra");

            Assert.That(config.Model, Is.EqualTo("root"));
            Assert.That(config.Agents[0].Id, Is.EqualTo("coder"));
            Assert.That(config.Agents[0].AllowedTools, Has.Count.EqualTo(2));
        }

        [Test]
        public void Clone_CoversAllPublicProperties()
        {
            var source = new SubAgentsConfig
            {
                ProviderType = "provider-root",
                CustomBaseUrl = "http://root.example.com",
                CustomApiKey = "root-key",
                Model = "root-model",
                Temperature = 0.4,
                TimeoutSeconds = 42,
                MaxRounds = 7,
                MaxTokens = 2048
            };
            source.Agents.Add(new SubAgentDefinition
            {
                Id = "coder",
                DisplayName = "Coder",
                Description = "Codes",
                ProviderType = "provider-agent",
                CustomBaseUrl = "http://agent.example.com",
                CustomApiKey = "agent-key",
                Model = "agent-model",
                System = "be nice",
                Temperature = 0.8,
                TimeoutSeconds = 99,
                MaxRounds = 3,
                MaxTokens = 1024,
                Enabled = false,
                AllowedTools = new List<string> { "find_files", "grep" }
            });

            var clone = source.Clone();

            Assert.That(clone, Is.Not.SameAs(source));

            // Every writable public property of SubAgentsConfig must survive cloning
            // (Errors is runtime-only/[JsonIgnore] and intentionally not copied).
            foreach (var property in typeof(SubAgentsConfig)
                .GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(p => p.CanWrite
                    && p.Name != nameof(SubAgentsConfig.Errors)
                    && p.Name != nameof(SubAgentsConfig.Agents)))
            {
                Assert.That(
                    property.GetValue(clone),
                    Is.EqualTo(property.GetValue(source)),
                    $"SubAgentsConfig.{property.Name} was not cloned");
            }

            Assert.That(clone.Agents, Has.Count.EqualTo(source.Agents.Count));
            Assert.That(clone.Agents[0], Is.Not.SameAs(source.Agents[0]));

            // Same for every public property of SubAgentDefinition.
            foreach (var property in typeof(SubAgentDefinition)
                .GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(p => p.CanWrite))
            {
                var expected = property.GetValue(source.Agents[0]);
                var actual = property.GetValue(clone.Agents[0]);

                if (expected is List<string> expectedList)
                {
                    Assert.That((List<string>)actual, Is.Not.SameAs(expectedList), $"SubAgentDefinition.{property.Name} list must be deep-copied");
                    Assert.That((List<string>)actual, Is.EqualTo(expectedList), $"SubAgentDefinition.{property.Name} was not cloned");
                }
                else
                {
                    Assert.That(actual, Is.EqualTo(expected), $"SubAgentDefinition.{property.Name} was not cloned");
                }
            }
        }

        // ---------------------------------------------------------------------
        // Per-agent provider sets sent by the dialog
        // ---------------------------------------------------------------------

        private const string TwoSharedAgentsJson = @"{ ""providerType"": ""lmstudio"", ""customBaseUrl"": ""http://localhost:1234"", ""customApiKey"": ""root-key"", ""model"": ""root-model"", ""agents"": [
            { ""id"": ""researcher"", ""description"": ""A"", ""enabled"": true },
            { ""id"": ""coder"", ""description"": ""B"", ""enabled"": true }
        ] }";

        [Test]
        public async Task AgentOverride_WritesOnlyThatAgent()
        {
            var (manager, fs, path) = CreateManager();
            WriteConfig(fs, path, TwoSharedAgentsJson);

            var errors = await manager.UpdateEnabledFlagsAsync(new List<SubAgentEnabledFlag>
            {
                new SubAgentEnabledFlag
                {
                    Id = "coder",
                    Enabled = true,
                    ProviderType = "openai",
                    Model = "gpt-4o",
                    CustomBaseUrl = "https://api.openai.com",
                    CustomApiKey = "agent-key"
                }
            });

            Assert.That(errors, Is.Empty);

            var saved = ReadFileText(fs, path).FromJson<SubAgentsConfig>();
            Assert.That(saved.ProviderType, Is.EqualTo("lmstudio"));
            Assert.That(saved.Model, Is.EqualTo("root-model"));
            Assert.That(saved.CustomApiKey, Is.EqualTo("root-key"));

            Assert.That(string.IsNullOrWhiteSpace(saved.Agents[0].ProviderType), Is.True);
            Assert.That(string.IsNullOrWhiteSpace(saved.Agents[0].Model), Is.True);

            var coder = saved.Agents[1];
            Assert.That(coder.ProviderType, Is.EqualTo("openai"));
            Assert.That(coder.Model, Is.EqualTo("gpt-4o"));
            Assert.That(coder.CustomBaseUrl, Is.EqualTo("https://api.openai.com"));
            Assert.That(coder.CustomApiKey, Is.EqualTo("agent-key"));
        }

        [Test]
        public async Task AgentOverride_EmptyKey_RemovesOldAgentKey_NoRootKey()
        {
            var (manager, fs, path) = CreateManager();
            WriteConfig(fs, path, @"{ ""providerType"": ""deepseek"", ""customBaseUrl"": ""https://api.deepseek.com"", ""customApiKey"": ""root-key"", ""model"": ""root-model"", ""agents"": [
                { ""id"": ""researcher"", ""description"": ""A"", ""providerType"": ""deepseek"", ""customBaseUrl"": ""https://api.deepseek.com"", ""customApiKey"": ""old-agent-key"", ""model"": ""deepseek-chat"", ""enabled"": true }
            ] }");

            var errors = await manager.UpdateEnabledFlagsAsync(new List<SubAgentEnabledFlag>
            {
                new SubAgentEnabledFlag
                {
                    Id = "researcher",
                    Enabled = true,
                    ProviderType = "lmstudio",
                    Model = "active-model",
                    CustomBaseUrl = "http://localhost:1234",
                    CustomApiKey = ""
                }
            });

            Assert.That(errors, Is.Empty);

            var fileText = ReadFileText(fs, path);
            Assert.That(fileText, Does.Not.Contain("old-agent-key"));

            var saved = fileText.FromJson<SubAgentsConfig>();
            Assert.That(saved.CustomApiKey, Is.EqualTo("root-key"));
            Assert.That(saved.Agents[0].CustomApiKey, Is.Null);

            var snapshot = manager.TryGetSnapshot();
            Assert.That(snapshot.Agents[0].CustomApiKey, Is.Null, "the own provider must not take the root key");
        }

        [Test]
        public async Task AgentOverride_KeepsOtherAgentFields()
        {
            var (manager, fs, path) = CreateManager(new List<ToolDefinition> { new ToolDefinition { Name = "find_files" } });
            WriteConfig(fs, path, @"{ ""providerType"": ""lmstudio"", ""customBaseUrl"": ""http://localhost:1234"", ""model"": ""root-model"", ""agents"": [
                { ""id"": ""researcher"", ""description"": ""A"", ""system"": ""You research."", ""temperature"": 0.3, ""allowedTools"": [ ""find_files"" ], ""enabled"": true }
            ] }");

            var errors = await manager.UpdateEnabledFlagsAsync(new List<SubAgentEnabledFlag>
            {
                new SubAgentEnabledFlag
                {
                    Id = "researcher",
                    Enabled = true,
                    ProviderType = "openai",
                    Model = "gpt-4o",
                    CustomBaseUrl = "https://api.openai.com",
                    CustomApiKey = "agent-key"
                }
            });

            Assert.That(errors, Is.Empty);

            var researcher = ReadFileText(fs, path).FromJson<SubAgentsConfig>().Agents[0];
            Assert.That(researcher.System, Is.EqualTo("You research."));
            Assert.That(researcher.Temperature, Is.EqualTo(0.3));
            Assert.That(researcher.AllowedTools, Is.EquivalentTo(new[] { "find_files" }));
            Assert.That(researcher.Description, Is.EqualTo("A"));
            Assert.That(researcher.ProviderType, Is.EqualTo("openai"));
        }

        [Test]
        public async Task AgentReset_RemovesProviderFields_InheritsRoot()
        {
            var (manager, fs, path) = CreateManager();
            WriteConfig(fs, path, @"{ ""providerType"": ""lmstudio"", ""customBaseUrl"": ""http://localhost:1234"", ""customApiKey"": ""root-key"", ""model"": ""root-model"", ""agents"": [
                { ""id"": ""researcher"", ""description"": ""A"", ""providerType"": ""deepseek"", ""customBaseUrl"": ""https://api.deepseek.com"", ""customApiKey"": ""agent-key"", ""model"": ""deepseek-chat"", ""enabled"": true },
                { ""id"": ""coder"", ""description"": ""B"", ""enabled"": true }
            ] }");

            var errors = await manager.UpdateEnabledFlagsAsync(new List<SubAgentEnabledFlag>
            {
                new SubAgentEnabledFlag { Id = "researcher", Enabled = true, ResetProvider = true }
            });

            Assert.That(errors, Is.Empty);

            var saved = ReadFileText(fs, path).FromJson<SubAgentsConfig>();
            Assert.That(saved.ProviderType, Is.EqualTo("lmstudio"));
            Assert.That(saved.Agents[0].ProviderType, Is.Null);
            Assert.That(saved.Agents[0].CustomBaseUrl, Is.Null);
            Assert.That(saved.Agents[0].CustomApiKey, Is.Null);
            Assert.That(saved.Agents[0].Model, Is.Null);

            var researcher = manager.TryGetSnapshot().Agents[0];
            Assert.That(researcher.OwnProvider, Is.False);
            Assert.That(researcher.ProviderType, Is.EqualTo("lmstudio"));
            Assert.That(researcher.CustomBaseUrl, Is.EqualTo("http://localhost:1234"));
            Assert.That(researcher.CustomApiKey, Is.EqualTo("root-key"));
            Assert.That(researcher.Model, Is.EqualTo("root-model"));
        }

        [Test]
        public async Task AgentReset_RootHasNoModel_Rejected()
        {
            var (manager, fs, path) = CreateManager();
            var original = @"{ ""customBaseUrl"": ""http://localhost:1234"", ""agents"": [
                { ""id"": ""researcher"", ""description"": ""A"", ""providerType"": ""deepseek"", ""customBaseUrl"": ""https://api.deepseek.com"", ""model"": ""deepseek-chat"", ""enabled"": true }
            ] }";
            WriteConfig(fs, path, original);

            var errors = await manager.UpdateEnabledFlagsAsync(new List<SubAgentEnabledFlag>
            {
                new SubAgentEnabledFlag { Id = "researcher", Enabled = true, ResetProvider = true }
            });

            Assert.That(errors.Any(e => e.Contains("'model' is required")), Is.True, string.Join("; ", errors));
            Assert.That(ReadFileText(fs, path), Is.EqualTo(original));
        }

        [Test]
        public async Task AgentReset_RootHasNoBaseUrl_Rejected()
        {
            var (manager, fs, path) = CreateManager();
            var original = @"{ ""model"": ""root-model"", ""agents"": [
                { ""id"": ""researcher"", ""description"": ""A"", ""providerType"": ""deepseek"", ""customBaseUrl"": ""https://api.deepseek.com"", ""model"": ""deepseek-chat"", ""enabled"": true }
            ] }";
            WriteConfig(fs, path, original);

            var errors = await manager.UpdateEnabledFlagsAsync(new List<SubAgentEnabledFlag>
            {
                new SubAgentEnabledFlag { Id = "researcher", Enabled = true, ResetProvider = true }
            });

            Assert.That(errors.Any(e => e.Contains("'customBaseUrl' is required")), Is.True, string.Join("; ", errors));
            Assert.That(ReadFileText(fs, path), Is.EqualTo(original));
        }

        [Test]
        public async Task AgentOverride_AppliedAfterRootDefaults()
        {
            var (manager, fs, path) = CreateManager();
            WriteConfig(fs, path, TwoSharedAgentsJson);

            var errors = await manager.UpdateEnabledFlagsAsync(
                new List<SubAgentEnabledFlag>
                {
                    new SubAgentEnabledFlag { Id = "researcher", Enabled = true },
                    new SubAgentEnabledFlag
                    {
                        Id = "coder",
                        Enabled = true,
                        ProviderType = "openai",
                        Model = "gpt-4o",
                        CustomBaseUrl = "https://api.openai.com",
                        CustomApiKey = ""
                    }
                },
                cancellationToken: CancellationToken.None,
                defaults: new SubAgentDefaults
                {
                    ProviderType = "lmstudio",
                    CustomBaseUrl = "http://localhost:1234",
                    CustomApiKey = "",
                    Model = "active-root-model"
                });

            Assert.That(errors, Is.Empty);

            var saved = ReadFileText(fs, path).FromJson<SubAgentsConfig>();
            Assert.That(saved.Model, Is.EqualTo("active-root-model"));
            Assert.That(string.IsNullOrWhiteSpace(saved.Agents[0].ProviderType), Is.True);
            Assert.That(string.IsNullOrWhiteSpace(saved.Agents[0].Model), Is.True);
            Assert.That(saved.Agents[1].ProviderType, Is.EqualTo("openai"));
            Assert.That(saved.Agents[1].Model, Is.EqualTo("gpt-4o"));
            Assert.That(saved.Agents[1].CustomBaseUrl, Is.EqualTo("https://api.openai.com"));

            var snapshot = manager.TryGetSnapshot();
            Assert.That(snapshot.Agents[0].Model, Is.EqualTo("active-root-model"));
            Assert.That(snapshot.Agents[1].Model, Is.EqualTo("gpt-4o"));
        }

        [Test]
        public async Task AgentOverride_UnknownId_Ignored()
        {
            var (manager, fs, path) = CreateManager();
            WriteConfig(fs, path, TwoSharedAgentsJson);

            var errors = await manager.UpdateEnabledFlagsAsync(new List<SubAgentEnabledFlag>
            {
                new SubAgentEnabledFlag { Id = "researcher", Enabled = false },
                new SubAgentEnabledFlag
                {
                    Id = "ghost",
                    Index = 1,
                    Enabled = true,
                    ProviderType = "openai",
                    Model = "gpt-4o",
                    CustomBaseUrl = "https://api.openai.com",
                    CustomApiKey = "agent-key"
                }
            });

            Assert.That(errors, Is.Empty);

            var saved = ReadFileText(fs, path).FromJson<SubAgentsConfig>();
            Assert.That(saved.Agents[0].Enabled, Is.False);
            Assert.That(saved.Agents[1].Enabled, Is.True, "the enabled flag still falls back to the index");
            Assert.That(saved.Agents[1].ProviderType, Is.Null, "the provider set must match the id only");
            Assert.That(saved.Agents[1].Model, Is.Null);
            Assert.That(saved.Agents[1].CustomBaseUrl, Is.Null);
        }

        [Test]
        public async Task AgentOverride_MissingProviderTypeOrModel_Rejected()
        {
            var (manager, fs, path) = CreateManager();
            var original = TwoSharedAgentsJson;
            WriteConfig(fs, path, original);

            var withoutModel = await manager.UpdateEnabledFlagsAsync(new List<SubAgentEnabledFlag>
            {
                new SubAgentEnabledFlag
                {
                    Id = "coder",
                    Enabled = true,
                    ProviderType = "openai",
                    CustomBaseUrl = "https://api.openai.com",
                    CustomApiKey = "agent-key"
                }
            });

            Assert.That(withoutModel.Any(e => e.Contains("agent 'coder': providerType and model are required")), Is.True);
            Assert.That(ReadFileText(fs, path), Is.EqualTo(original));

            var withoutProviderType = await manager.UpdateEnabledFlagsAsync(new List<SubAgentEnabledFlag>
            {
                new SubAgentEnabledFlag
                {
                    Id = "coder",
                    Enabled = true,
                    Model = "gpt-4o",
                    CustomBaseUrl = "https://api.openai.com",
                    CustomApiKey = "agent-key"
                }
            });

            Assert.That(withoutProviderType.Any(e => e.Contains("agent 'coder': providerType and model are required")), Is.True);
            Assert.That(ReadFileText(fs, path), Is.EqualTo(original));
        }

        [Test]
        public async Task AgentOverride_WithoutBaseUrl_RemovesAgentUrl_Rejected()
        {
            var (manager, fs, path) = CreateManager();
            var original = @"{ ""providerType"": ""lmstudio"", ""customBaseUrl"": ""http://localhost:1234"", ""model"": ""root-model"", ""agents"": [
                { ""id"": ""researcher"", ""description"": ""A"", ""providerType"": ""deepseek"", ""customBaseUrl"": ""https://api.deepseek.com"", ""model"": ""deepseek-chat"", ""enabled"": true }
            ] }";
            WriteConfig(fs, path, original);

            var errors = await manager.UpdateEnabledFlagsAsync(new List<SubAgentEnabledFlag>
            {
                new SubAgentEnabledFlag
                {
                    Id = "researcher",
                    Enabled = true,
                    ProviderType = "openai",
                    Model = "gpt-4o"
                }
            });

            Assert.That(errors.Any(e => e.Contains("'customBaseUrl' is required")), Is.True, string.Join("; ", errors));
            Assert.That(ReadFileText(fs, path), Is.EqualTo(original));
        }

        [Test]
        public async Task GetForDialogAsync_RawWithoutRootValues_EffectiveWithRoot()
        {
            var (manager, fs, path) = CreateManager();
            WriteConfig(fs, path, @"{ ""providerType"": ""openai"", ""customBaseUrl"": ""https://api.openai.com"", ""model"": ""root-model"", ""agents"": [
                { ""id"": ""researcher"", ""description"": ""A"", ""enabled"": true },
                { ""id"": ""coder"", ""description"": ""B"", ""providerType"": ""deepseek"", ""customBaseUrl"": ""https://api.deepseek.com"", ""model"": ""deepseek-chat"", ""enabled"": true }
            ] }");

            var snapshot = await manager.GetForDialogAsync();

            Assert.That(snapshot.Raw.Agents[0].ProviderType, Is.Null);
            Assert.That(snapshot.Raw.Agents[0].Model, Is.Null);
            Assert.That(snapshot.Raw.Agents[0].CustomBaseUrl, Is.Null);

            Assert.That(snapshot.Effective.Agents[0].OwnProvider, Is.False);
            Assert.That(snapshot.Effective.Agents[0].ProviderType, Is.EqualTo("openai"));
            Assert.That(snapshot.Effective.Agents[0].Model, Is.EqualTo("root-model"));
            Assert.That(snapshot.Effective.Agents[0].CustomBaseUrl, Is.EqualTo("https://api.openai.com"));

            Assert.That(snapshot.Raw.Agents[1].ProviderType, Is.EqualTo("deepseek"));
            Assert.That(snapshot.Effective.Agents[1].OwnProvider, Is.True);
            Assert.That(snapshot.Effective.Agents[1].Model, Is.EqualTo("deepseek-chat"));
        }

        [Test]
        public async Task GetForDialogAsync_InvalidConfig_SetsLastErrors()
        {
            var (manager, fs, path) = CreateManager();
            WriteConfig(fs, path, @"{ ""agents"": [ { ""id"": ""a"", ""description"": ""d"" } ] }");

            var snapshot = await manager.GetForDialogAsync();

            Assert.That(manager.LastErrors, Is.Not.Empty);
            Assert.That(snapshot.Effective.Errors, Is.Not.Empty);
            Assert.That(snapshot.Effective.Errors, Is.EqualTo(manager.LastErrors));
            Assert.That(snapshot.Effective.Errors.Any(e => e.Contains("'model' is required")), Is.True);
        }

        [Test]
        public async Task GetForDialogAsync_NoFile_ReturnsEmpty_NotBuiltInDefault()
        {
            var (manager, _, _) = CreateManager();

            var snapshot = await manager.GetForDialogAsync();

            Assert.That(snapshot.Raw.Agents, Is.Empty);
            Assert.That(snapshot.Effective.Agents, Is.Empty);
            Assert.That(manager.LastErrors, Is.Empty);
        }
    }
}
