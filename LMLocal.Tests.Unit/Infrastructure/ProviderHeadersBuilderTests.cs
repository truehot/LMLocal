using System;
using System.Collections.Generic;
using System.Linq;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.LlmApi;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure
{
    [TestFixture]
    public class ProviderHeadersBuilderTests
    {
        private static readonly Guid ChatId = new Guid("11111111-2222-3333-4444-555555555555");

        // =========================================================================
        // Build
        // =========================================================================

        [Test]
        public void Build_MultipleHeaders_ReturnsAllPairsInSourceOrder()
        {
            var headers = new Dictionary<string, string>
            {
                ["X-LMLocal-Chat-Id"] = "{chat_id}",
                ["X-Team"] = "backend"
            };

            var result = ProviderHeadersBuilder.Build(headers, ChatId);

            Assert.That(result, Has.Count.EqualTo(2));
            Assert.That(result[0].Key, Is.EqualTo("X-LMLocal-Chat-Id"));
            Assert.That(result[1].Key, Is.EqualTo("X-Team"));
            Assert.That(result.Select(h => h.Value), Is.EquivalentTo(new[] { ChatId.ToString(), "backend" }));
        }

        [Test]
        public void Build_ReplacesChatIdPlaceholder()
        {
            var headers = new Dictionary<string, string> { ["X-LMLocal-Chat-Id"] = "chat-{chat_id}" };

            var result = ProviderHeadersBuilder.Build(headers, ChatId);

            Assert.That(result.Single().Value, Is.EqualTo("chat-" + ChatId));
        }

        [Test]
        public void Build_ValueWithoutPlaceholder_IsUnchanged()
        {
            var headers = new Dictionary<string, string> { ["X-Team"] = "backend" };

            var result = ProviderHeadersBuilder.Build(headers, ChatId);

            Assert.That(result.Single().Value, Is.EqualTo("backend"));
        }

        [Test]
        public void Build_WithoutKnownChat_RemovesThePlaceholder()
        {
            var headers = new Dictionary<string, string> { ["X-LMLocal-Chat-Id"] = "{chat_id}" };

            var result = ProviderHeadersBuilder.Build(headers, null);

            Assert.That(result.Single().Value, Is.Empty);
        }

        [Test]
        public void Build_NullHeaders_ReturnsEmptyList()
        {
            Assert.That(ProviderHeadersBuilder.Build(null, ChatId), Is.Empty);
        }

        [Test]
        public void Build_EmptyHeaders_ReturnsEmptyList()
        {
            Assert.That(ProviderHeadersBuilder.Build(new Dictionary<string, string>(), ChatId), Is.Empty);
        }

        [Test]
        public void Build_SkipsEmptyNames()
        {
            var headers = new Dictionary<string, string>
            {
                [""] = "value",
                ["   "] = "value",
                ["X-Team"] = "backend"
            };

            var result = ProviderHeadersBuilder.Build(headers, ChatId);

            Assert.That(result, Has.Count.EqualTo(1));
            Assert.That(result[0].Key, Is.EqualTo("X-Team"));
        }

        [Test]
        public void Build_TrimsHeaderName()
        {
            var headers = new Dictionary<string, string> { ["  X-Team  "] = "backend" };

            var result = ProviderHeadersBuilder.Build(headers, ChatId);

            Assert.That(result.Single().Key, Is.EqualTo("X-Team"));
        }

        [TestCase("Authorization")]
        [TestCase("authorization")]
        [TestCase("Content-Type")]
        [TestCase("Content-Length")]
        [TestCase("Host")]
        [TestCase("User-Agent")]
        [TestCase("user-agent")]
        public void Build_SkipsReservedNames(string name)
        {
            var headers = new Dictionary<string, string> { [name] = "value", ["X-Team"] = "backend" };

            var result = ProviderHeadersBuilder.Build(headers, ChatId);

            Assert.That(result, Has.Count.EqualTo(1));
            Assert.That(result[0].Key, Is.EqualTo("X-Team"));
        }

        [Test]
        public void Build_SkipsNamesAndValuesWithLineBreaks()
        {
            var headers = new Dictionary<string, string>
            {
                ["X-One"] = "first\r\nX-Injected: yes",
                ["X-Two\nX-Injected"] = "value",
                ["X-Team"] = "backend"
            };

            var result = ProviderHeadersBuilder.Build(headers, ChatId);

            Assert.That(result, Has.Count.EqualTo(1));
            Assert.That(result[0].Key, Is.EqualTo("X-Team"));
        }

        // =========================================================================
        // FindActiveProvider
        // =========================================================================

        [Test]
        public void FindActiveProvider_PrefersTheSelectedProfileId()
        {
            var config = CreateConfig(
                new CustomProvider
                {
                    Id = 7,
                    ProviderType = "openai",
                    CustomBaseUrl = "https://api.example.com",
                    CustomApiKey = "key",
                    Headers = new Dictionary<string, string> { ["X-Team"] = "backend" }
                });
            var settings = new AppSettings
            {
                Provider = "openai",
                ProviderId = 7,
                LmStudioBaseUrl = "https://api.example.com",
                ApiKey = "key"
            };

            var provider = ProviderHeadersBuilder.FindActiveProvider(config, settings);

            Assert.That(provider, Is.Not.Null);
            Assert.That(provider.Id, Is.EqualTo(7));
        }

        [Test]
        public void FindActiveProvider_WithoutProviderId_FallsBackToTheConnection()
        {
            var config = CreateConfig(
                new CustomProvider
                {
                    Id = 7,
                    ProviderType = "openai",
                    CustomBaseUrl = "https://api.example.com/",
                    CustomApiKey = "key",
                    Headers = new Dictionary<string, string> { ["X-Team"] = "backend" }
                });
            var settings = new AppSettings
            {
                Provider = "openai",
                ProviderId = null,
                LmStudioBaseUrl = "https://api.example.com",
                ApiKey = "key"
            };

            var provider = ProviderHeadersBuilder.FindActiveProvider(config, settings);

            Assert.That(provider, Is.Not.Null);
            Assert.That(provider.Id, Is.EqualTo(7));
        }

        [Test]
        public void FindActiveProvider_UnknownProfileId_FallsBackToTheConnection()
        {
            var config = CreateConfig(
                new CustomProvider
                {
                    Id = 7,
                    ProviderType = "openai",
                    CustomBaseUrl = "https://api.example.com"
                });
            var settings = new AppSettings
            {
                Provider = "openai",
                ProviderId = 42,
                LmStudioBaseUrl = "https://api.example.com"
            };

            var provider = ProviderHeadersBuilder.FindActiveProvider(config, settings);

            Assert.That(provider, Is.Not.Null);
            Assert.That(provider.Id, Is.EqualTo(7));
        }

        [Test]
        public void FindActiveProvider_AnotherProfileWithTheSameConnection_TheIdWins()
        {
            var config = CreateConfig(
                new CustomProvider { Id = 6, ProviderType = "openai", CustomBaseUrl = "https://api.example.com", CustomApiKey = "key" },
                new CustomProvider { Id = 7, ProviderType = "openai", CustomBaseUrl = "https://api.example.com", CustomApiKey = "key" });
            var settings = new AppSettings
            {
                Provider = "openai",
                ProviderId = 7,
                LmStudioBaseUrl = "https://api.example.com",
                ApiKey = "key"
            };

            var provider = ProviderHeadersBuilder.FindActiveProvider(config, settings);

            Assert.That(provider, Is.Not.Null);
            Assert.That(provider.Id, Is.EqualTo(7));
        }

        [Test]
        public void FindActiveProvider_ProfileEditedAfterItWasChosen_IsStillFoundById()
        {
            var config = CreateConfig(
                new CustomProvider { Id = 6, ProviderType = "openai", CustomBaseUrl = "https://old.example.com", CustomApiKey = "old-key" },
                new CustomProvider { Id = 7, ProviderType = "openai", CustomBaseUrl = "https://new.example.com", CustomApiKey = "new-key" });
            var settings = new AppSettings
            {
                Provider = "openai",
                ProviderId = 7,
                LmStudioBaseUrl = "https://old.example.com",
                ApiKey = "old-key"
            };

            var provider = ProviderHeadersBuilder.FindActiveProvider(config, settings);

            Assert.That(provider, Is.Not.Null);
            Assert.That(provider.Id, Is.EqualTo(7), "the ID wins over another profile with the saved URL and key");
        }

        [Test]
        public void FindActiveProvider_BuiltInOfAnotherTypeWithTheSameId_IsNotConfused()
        {
            var config = CreateConfig(
                new CustomProvider { Id = 1, ProviderType = "openai", ProviderName = "Own", CustomBaseUrl = "https://api.example.com" });
            config.DefaultProviders.Add(new CustomProvider { Id = 1, ProviderType = "ollama", ProviderName = "Ollama", CustomBaseUrl = "http://localhost:11434" });

            var own = ProviderHeadersBuilder.FindActiveProvider(config, new AppSettings { Provider = "OpenAI", ProviderId = 1, LmStudioBaseUrl = "https://api.example.com" });
            var builtIn = ProviderHeadersBuilder.FindActiveProvider(config, new AppSettings { Provider = "ollama", ProviderId = 1, LmStudioBaseUrl = "http://localhost:11434" });

            Assert.That(own?.ProviderName, Is.EqualTo("Own"));
            Assert.That(builtIn?.ProviderName, Is.EqualTo("Ollama"));
        }

        [Test]
        public void FindActiveProvider_BuiltInWithoutUrl_IsFoundWhenNoOwnProfileSharesItsId()
        {
            var config = CreateConfig(
                new CustomProvider { Id = 7, ProviderType = "openai", ProviderName = "Own", CustomBaseUrl = "https://api.example.com" });
            config.DefaultProviders.Add(new CustomProvider { Id = 3, ProviderType = "openai", ProviderName = "OpenAI compatible", CustomBaseUrl = "" });
            var settings = new AppSettings { Provider = "openai", ProviderId = 3, LmStudioBaseUrl = "https://typed.example.com" };

            var provider = ProviderHeadersBuilder.FindActiveProvider(config, settings);

            Assert.That(provider?.ProviderName, Is.EqualTo("OpenAI compatible"));
        }

        [Test]
        public void FindActiveProvider_NoMatchingProfile_ReturnsNull()
        {
            var config = CreateConfig(new CustomProvider { Id = 7, ProviderType = "openai", CustomBaseUrl = "https://other.example.com" });
            var settings = new AppSettings { Provider = "lmstudio", ProviderId = 1, LmStudioBaseUrl = "http://localhost:1234" };

            Assert.That(ProviderHeadersBuilder.FindActiveProvider(config, settings), Is.Null);
        }

        [Test]
        public void FindActiveProvider_NullArguments_ReturnNull()
        {
            Assert.That(ProviderHeadersBuilder.FindActiveProvider(null, new AppSettings()), Is.Null);
            Assert.That(ProviderHeadersBuilder.FindActiveProvider(CreateConfig(), null), Is.Null);
        }

        // =========================================================================
        // FindActiveProvider — built-in and own profile with the same type and id
        // =========================================================================

        [Test]
        public void FindActiveProvider_OwnAndBuiltInWithTheSamePair_UsesTheOwnAddress()
        {
            var config = CreateCollidingOpenAiConfig();

            var provider = ProviderHeadersBuilder.FindActiveProvider(config,
                new AppSettings { Provider = "openai", ProviderId = 3, LmStudioBaseUrl = "https://own.example.com", ApiKey = "own-key" });

            Assert.That(provider?.ProviderName, Is.EqualTo("Own"));
        }

        [Test]
        public void FindActiveProvider_OwnAndBuiltInWithTheSamePair_AnotherAddressUsesTheBuiltIn()
        {
            var config = CreateCollidingOpenAiConfig();

            var provider = ProviderHeadersBuilder.FindActiveProvider(config,
                new AppSettings { Provider = "openai", ProviderId = 3, LmStudioBaseUrl = "https://typed.example.com", ApiKey = "typed-key" });

            Assert.That(provider?.ProviderName, Is.EqualTo("OpenAI compatible"));
            Assert.That(provider.Headers, Is.Null, "the headers of the own profile must not be sent to another address");
        }

        [Test]
        public void FindActiveProvider_OwnAndBuiltInWithTheSamePair_NoAddressUsesTheOwnProfile()
        {
            var config = CreateCollidingOpenAiConfig();

            var provider = ProviderHeadersBuilder.FindActiveProvider(config,
                new AppSettings { Provider = "openai", ProviderId = 3, LmStudioBaseUrl = "", ApiKey = "" });

            Assert.That(provider?.ProviderName, Is.EqualTo("Own"));
        }

        [Test]
        public void FindActiveProvider_TwoProfilesWithAFilledAddress_TheAddressPicksTheOne()
        {
            var config = CreateCollidingOllamaConfig();

            var own = ProviderHeadersBuilder.FindActiveProvider(config,
                new AppSettings { Provider = "ollama", ProviderId = 1, LmStudioBaseUrl = "http://ollama.example.com/" });
            var builtIn = ProviderHeadersBuilder.FindActiveProvider(config,
                new AppSettings { Provider = "ollama", ProviderId = 1, LmStudioBaseUrl = "http://localhost:11434" });

            Assert.That(own?.ProviderName, Is.EqualTo("Own Ollama"));
            Assert.That(builtIn?.ProviderName, Is.EqualTo("Ollama"));
        }

        [Test]
        public void FindActiveProvider_TwoProfilesWithAFilledAddress_NoAddressUsesTheBuiltIn()
        {
            var config = CreateCollidingOllamaConfig();

            var provider = ProviderHeadersBuilder.FindActiveProvider(config,
                new AppSettings { Provider = "ollama", ProviderId = 1, LmStudioBaseUrl = null });

            Assert.That(provider?.ProviderName, Is.EqualTo("Ollama"));
        }

        [Test]
        public void FindActiveProvider_SameAddressWithAnotherKeyInTheProfile_StillUsesThatProfile()
        {
            var config = CreateCollidingOpenAiConfig();
            config.Providers[0].CustomApiKey = "new-key";

            var provider = ProviderHeadersBuilder.FindActiveProvider(config,
                new AppSettings { Provider = "openai", ProviderId = 3, LmStudioBaseUrl = "https://own.example.com", ApiKey = "old-key" });

            Assert.That(provider?.ProviderName, Is.EqualTo("Own"));
        }

        private static ProvidersConfigFile CreateCollidingOpenAiConfig()
        {
            var config = CreateConfig(new CustomProvider
            {
                Id = 3,
                ProviderType = "openai",
                ProviderName = "Own",
                CustomBaseUrl = "https://own.example.com",
                CustomApiKey = "own-key",
                Headers = new Dictionary<string, string> { ["X-Team"] = "backend" }
            });
            config.DefaultProviders.Add(new CustomProvider { Id = 3, ProviderType = "openai", ProviderName = "OpenAI compatible", CustomBaseUrl = "" });
            return config;
        }

        private static ProvidersConfigFile CreateCollidingOllamaConfig()
        {
            var config = CreateConfig(new CustomProvider { Id = 1, ProviderType = "ollama", ProviderName = "Own Ollama", CustomBaseUrl = "http://ollama.example.com" });
            config.DefaultProviders.Add(new CustomProvider { Id = 1, ProviderType = "ollama", ProviderName = "Ollama", CustomBaseUrl = "http://localhost:11434" });
            return config;
        }

        // =========================================================================
        // FindProvider
        // =========================================================================

        [Test]
        public void FindProvider_MatchesTypeUrlAndKey()
        {
            var config = CreateConfig(
                new CustomProvider { Id = 3, ProviderType = "openai", CustomBaseUrl = "https://api.example.com/", CustomApiKey = "key" });

            var provider = ProviderHeadersBuilder.FindProvider(config, "OpenAI", "https://api.example.com", "key");

            Assert.That(provider, Is.Not.Null);
            Assert.That(provider.Id, Is.EqualTo(3));
        }

        [Test]
        public void FindProvider_ProfileWithoutApiKey_MatchesAnyKey()
        {
            var config = CreateConfig(
                new CustomProvider { Id = 3, ProviderType = "openai", CustomBaseUrl = "https://api.example.com", CustomApiKey = "" });

            Assert.That(ProviderHeadersBuilder.FindProvider(config, "openai", "https://api.example.com", "typed-key"), Is.Not.Null);
        }

        [Test]
        public void FindProvider_DifferentApiKey_ReturnsNull()
        {
            var config = CreateConfig(
                new CustomProvider { Id = 3, ProviderType = "openai", CustomBaseUrl = "https://api.example.com", CustomApiKey = "other" });

            Assert.That(ProviderHeadersBuilder.FindProvider(config, "openai", "https://api.example.com", "key"), Is.Null);
        }

        [Test]
        public void FindProvider_DifferentProviderType_ReturnsNull()
        {
            var config = CreateConfig(
                new CustomProvider { Id = 3, ProviderType = "deepseek", CustomBaseUrl = "https://api.example.com" });

            Assert.That(ProviderHeadersBuilder.FindProvider(config, "openai", "https://api.example.com", ""), Is.Null);
        }

        [Test]
        public void FindProvider_SearchesDefaultProvidersToo()
        {
            var config = new ProvidersConfigFile
            {
                DefaultProviders = new List<CustomProvider>
                {
                    new CustomProvider { Id = 0, ProviderType = "lmstudio", CustomBaseUrl = "http://localhost:1234" }
                },
                Providers = new List<CustomProvider>()
            };

            var provider = ProviderHeadersBuilder.FindProvider(config, "lmstudio", "http://localhost:1234", null);

            Assert.That(provider, Is.Not.Null);
            Assert.That(provider.Id, Is.EqualTo(0));
        }

        private static ProvidersConfigFile CreateConfig(params CustomProvider[] providers)
        {
            return new ProvidersConfigFile
            {
                DefaultProviders = new List<CustomProvider>(),
                Providers = providers.ToList()
            };
        }
    }
}
