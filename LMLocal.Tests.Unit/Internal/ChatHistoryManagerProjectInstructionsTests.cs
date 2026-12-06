using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Application.Chat;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.LlmApi.Provider;
using LMLocal.Infrastructure.Persistence;
using Moq;
using NUnit.Framework;

namespace LMLocal.Tests.Unit
{
    /// <summary>Position of the project instructions block and when the file is read again.</summary>
    [TestFixture]
    public class ChatHistoryManagerProjectInstructionsTests
    {
        [Test]
        public void BuildUserMessages_PutsTheInstructionsBetweenThePromptAndTheDateLine()
        {
            var provider = new FakeProvider { Value = Instructions("AGENTS.md", "rule one\nrule two") };
            var manager = CreateManager(new FixedTimeProvider());
            manager.EnsureChatDateLine();
            manager.EnsureProjectInstructions(provider);

            string text = SystemText(manager.BuildUserMessagesWithHistory());

            Assert.That(text, Is.EqualTo("sys\n\nProject instructions (AGENTS.md):\nrule one\nrule two\n\n" + DateLine()));
        }

        [Test]
        public void BuildUserMessages_WithoutInstructions_IsExactlyThePromptAndTheDateLine()
        {
            var manager = CreateManager(new FixedTimeProvider());
            manager.EnsureChatDateLine();

            string withoutBlock = SystemText(manager.BuildUserMessagesWithHistory());

            manager.EnsureProjectInstructions(new FakeProvider { Value = null });
            string withEmptyProvider = SystemText(manager.BuildUserMessagesWithHistory());

            Assert.That(withoutBlock, Is.EqualTo("sys\n\n" + DateLine()));
            Assert.That(withEmptyProvider, Is.EqualTo(withoutBlock));
        }

        [Test]
        public void BuildUserMessages_WithACommandPrompt_CarriesTheInstructionsToo()
        {
            var provider = new FakeProvider { Value = Instructions("AGENTS.md", "rule") };
            var manager = CreateManager();
            manager.EnsureProjectInstructions(provider);

            string text = SystemText(manager.BuildUserMessagesWithHistory("command prompt"));

            Assert.That(text, Is.EqualTo("command prompt\n\nProject instructions (AGENTS.md):\nrule"));
        }

        [Test]
        public void BuildUserMessages_TruncatedInstructions_SayHowMuchWentIn()
        {
            var provider = new FakeProvider
            {
                Value = new ProjectInstructions("AGENTS.md", "rule", 90000, true)
            };
            var manager = CreateManager();
            manager.EnsureProjectInstructions(provider);

            string text = SystemText(manager.BuildUserMessagesWithHistory());

            Assert.That(text, Does.Contain("Project instructions (AGENTS.md):\nrule"));
            Assert.That(text, Does.EndWith("[truncated: first 4 of 90000 characters]"));
        }

        [Test]
        public void EnsureProjectInstructions_SameChatAndSolution_ReadsTheFileOnce()
        {
            var provider = new FakeProvider { Value = Instructions("AGENTS.md", "old rule") };
            var manager = CreateManager();

            manager.EnsureProjectInstructions(provider);
            provider.Value = Instructions("AGENTS.md", "edited rule");
            manager.EnsureProjectInstructions(provider);

            Assert.That(provider.Reads, Is.EqualTo(1));
            Assert.That(SystemText(manager.BuildUserMessagesWithHistory()), Does.Contain("old rule"));
        }

        [Test]
        public void EnsureProjectInstructions_AnotherSolutionOrMode_ReadsTheFileAgain()
        {
            var provider = new FakeProvider { Value = Instructions("AGENTS.md", "old rule") };
            var manager = CreateManager();
            manager.EnsureProjectInstructions(provider);

            provider.Key = "other-solution|auto";
            provider.Value = Instructions("CLAUDE.md", "new rule");
            manager.EnsureProjectInstructions(provider);

            Assert.That(provider.Reads, Is.EqualTo(2));
            Assert.That(SystemText(manager.BuildUserMessagesWithHistory()), Does.Contain("Project instructions (CLAUDE.md):\nnew rule"));
        }

        [Test]
        public void Clear_StartsANewChat_AndReadsTheFileAgain()
        {
            var provider = new FakeProvider { Value = Instructions("AGENTS.md", "old rule") };
            var manager = CreateManager();
            manager.EnsureProjectInstructions(provider);

            manager.Clear();

            provider.Value = Instructions("AGENTS.md", "edited rule");
            manager.EnsureProjectInstructions(provider);

            Assert.That(provider.Reads, Is.EqualTo(2));
            Assert.That(SystemText(manager.BuildUserMessagesWithHistory()), Does.Contain("edited rule"));
        }

        [Test]
        public async Task LoadSessionById_ReadsTheFileAgain()
        {
            var provider = new FakeProvider { Value = Instructions("AGENTS.md", "old rule") };
            var persistence = new Mock<IChatPersistenceService>();
            persistence
                .Setup(p => p.LoadSessionByIdAsync("session-1", It.IsAny<bool>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new List<ChatMessage> { new ChatMessage("user", "hello") });

            var manager = CreateManager(persistence: persistence.Object);
            manager.EnsureProjectInstructions(provider);

            await manager.LoadSessionByIdAsync("session-1").ConfigureAwait(false);

            provider.Value = Instructions("AGENTS.md", "edited rule");
            manager.EnsureProjectInstructions(provider);

            Assert.That(provider.Reads, Is.EqualTo(2));
        }

        [Test]
        public void GetProjectInstructionsInfo_ShowsWhatThePromptCarries()
        {
            var provider = new FakeProvider { Value = Instructions("AGENTS.md", "rule") };
            var manager = CreateManager();
            manager.EnsureProjectInstructions(provider);
            manager.BuildUserMessagesWithHistory();

            provider.Value = Instructions("AGENTS.md", "edited rule");
            var info = manager.GetProjectInstructionsInfo(provider);

            Assert.That(info.Text, Is.EqualTo("rule"));
            Assert.That(provider.Reads, Is.EqualTo(1));
        }

        [Test]
        public void GetProjectInstructionsInfo_BeforeTheFirstRequest_ShowsTheFileThatWillBeLoaded()
        {
            var provider = new FakeProvider { Value = Instructions("AGENTS.md", "rule") };
            var manager = CreateManager();

            var info = manager.GetProjectInstructionsInfo(provider);

            Assert.That(info, Is.Not.Null);
            Assert.That(info.FileName, Is.EqualTo("AGENTS.md"));
            Assert.That(provider.Reads, Is.EqualTo(1));
        }

        [Test]
        public void GetProjectInstructionsInfo_AfterTheSolutionChanged_ShowsTheNextFile()
        {
            var provider = new FakeProvider { Value = Instructions("AGENTS.md", "rule") };
            var manager = CreateManager();
            manager.EnsureProjectInstructions(provider);

            provider.Key = "other-solution|auto";
            provider.Value = Instructions("CLAUDE.md", "other rule");

            var info = manager.GetProjectInstructionsInfo(provider);

            Assert.That(info.FileName, Is.EqualTo("CLAUDE.md"));
        }

        [Test]
        public void BuildUserMessages_UnreadableFile_AddsNoBlock_AndTheInfoCarriesTheError()
        {
            var provider = new FakeProvider
            {
                Value = new ProjectInstructions("AGENTS.md", null, 0, false, "the file is locked")
            };
            var manager = CreateManager();
            manager.EnsureProjectInstructions(provider);

            Assert.That(SystemText(manager.BuildUserMessagesWithHistory()), Is.EqualTo("sys"));
            Assert.That(manager.GetProjectInstructionsInfo(provider).Error, Is.EqualTo("the file is locked"));
        }

        [Test]
        public void EnsureProjectInstructions_ProviderThrows_LeavesTheChatWithoutInstructions()
        {
            var manager = CreateManager();

            Assert.DoesNotThrow(() => manager.EnsureProjectInstructions(new ThrowingProvider()));
            Assert.That(SystemText(manager.BuildUserMessagesWithHistory()), Is.EqualTo("sys"));
        }

        private static ChatHistoryManager CreateManager(
            ITimeProvider timeProvider = null,
            IChatPersistenceService persistence = null)
        {
            var settings = new Mock<ISettingsManager>();
            settings.Setup(s => s.SystemPrompt).Returns("sys");

            return new ChatHistoryManager(
                settings.Object,
                persistence ?? new Mock<IChatPersistenceService>().Object,
                new ProviderPolicy(),
                timeProvider: timeProvider);
        }

        private static ProjectInstructions Instructions(string fileName, string text)
        {
            return new ProjectInstructions(fileName, text, text.Length, false);
        }

        private static string SystemText(List<ChatMessage> messages)
        {
            Assert.That(messages, Is.Not.Empty);
            Assert.That(messages[0].Role, Is.EqualTo("system"));
            return (string)messages[0].Content;
        }

        /// <summary>The date line alone, taken from a chat that started at the fixed time and has no instructions.</summary>
        private static string DateLine()
        {
            var manager = CreateManager(new FixedTimeProvider());
            manager.EnsureChatDateLine();

            string text = SystemText(manager.BuildUserMessagesWithHistory());
            return text.Substring("sys\n\n".Length);
        }

        private sealed class FixedTimeProvider : ITimeProvider
        {
            private static readonly DateTime Now = new DateTime(2026, 11, 26, 20, 3, 0, DateTimeKind.Utc);

            public long UtcNowTicks() => Now.Ticks;

            public DateTime UtcNow => Now;

            public TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
        }

        /// <summary>Provider that fails on every call, as a broken settings or file system would.</summary>
        private sealed class ThrowingProvider : IProjectInstructionsProvider
        {
            public string GetCurrentKey() => throw new InvalidOperationException("no settings");

            public ProjectInstructions Read() => throw new InvalidOperationException("no file");
        }

        /// <summary>Provider with a key and file the test can change; counts the reads.</summary>
        private sealed class FakeProvider : IProjectInstructionsProvider
        {
            public string Key { get; set; } = "solution|auto";

            public ProjectInstructions Value { get; set; }

            public int Reads { get; private set; }

            public string GetCurrentKey() => Key;

            public ProjectInstructions Read()
            {
                Reads++;
                return Value;
            }
        }
    }
}
