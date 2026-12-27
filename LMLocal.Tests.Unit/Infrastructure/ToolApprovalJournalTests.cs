using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Application.Tool;
using LMLocal.Core.Models;
using LMLocal.Core.Models.Usage;
using LMLocal.Infrastructure.Persistence;
using LMLocal.Tests.Unit.Infrastructure;
using Moq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure
{
    /// <summary>
    /// The approval journal: one line per call in a monthly file, written regardless of the chat logging setting, and
    /// never able to break the call it records.
    /// </summary>
    [TestFixture]
    public class ToolApprovalJournalTests
    {
        private sealed class FakeLockManager : IFileLockManager
        {
            public Task WaitAsync(string absolutePath, CancellationToken cancellationToken = default)
            {
                return Task.CompletedTask;
            }

            public void Release(string absolutePath)
            {
            }
        }

        private InMemoryFileSystem _fileSystem;
        private ToolApprovalJournal _journal;
        private string _directory;

        [SetUp]
        public void SetUp()
        {
            _fileSystem = new InMemoryFileSystem();
            _directory = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "LMLocalChat",
                ToolApprovalJournal.FolderName);

            _journal = CreateJournal(new AppSettings { EnableChatLogging = false });
        }

        private ToolApprovalJournal CreateJournal(AppSettings settings, IFileSystem fileSystem = null, Func<string> solutionDirectory = null)
        {
            var manager = new Mock<ISettingsManager>();
            manager.Setup(s => s.LocalAppDataFolder).Returns("LMLocalChat");
            manager.Setup(s => s.Current).Returns(settings);

            return new ToolApprovalJournal(
                manager.Object,
                fileSystem ?? _fileSystem,
                new FakeLockManager(),
                solutionDirectory ?? (() => null));
        }

        private static ToolApprovalJournalEntry Entry(
            DateTime timestamp,
            string decision = ToolApprovalDecisions.UserOnce,
            string argumentsJson = "{\"a\":1}")
        {
            return new ToolApprovalJournalEntry
            {
                Timestamp = timestamp,
                ChatSessionId = Guid.Parse("11111111-2222-3333-4444-555555555555"),
                ServerName = "github",
                ToolName = "create_issue",
                Mode = "ask",
                Decision = decision,
                ArgumentsJson = argumentsJson
            };
        }

        private List<string> Lines()
        {
            string filePath = _fileSystem.GetAllFiles().Single();

            return _fileSystem
                .ReadAllText(filePath)
                .Split(new[] { "\r\n", "\r", "\n" }, StringSplitOptions.RemoveEmptyEntries)
                .ToList();
        }

        /// <summary>Reads a line without turning its timestamp into a date, the way the usage reader does.</summary>
        private static JObject ParseLine(string line)
        {
            using (var reader = new JsonTextReader(new StringReader(line)) { DateParseHandling = DateParseHandling.None })
            {
                return JObject.Load(reader);
            }
        }

        [Test]
        public void FileName_UsesTheUtcMonthOfTheEntry()
        {
            Assert.That(ToolApprovalJournal.BuildFileName(new DateTime(2026, 11, 29, 23, 30, 0, DateTimeKind.Utc), ToolApprovalJournals.Mcp),
                Is.EqualTo("202611_mcp-approvals.jsonl"));
        }

        [TestCase(ToolApprovalJournals.Mcp, "202611_mcp-approvals.jsonl")]
        [TestCase(ToolApprovalJournals.Script, "202611_script-approvals.jsonl")]
        [TestCase(ToolApprovalJournals.Command, "202611_command-approvals.jsonl")]
        [TestCase(null, "202611_mcp-approvals.jsonl")]
        public void FileName_FollowsTheJournalOfTheEntry(string journal, string expected)
        {
            Assert.That(ToolApprovalJournal.BuildFileName(new DateTime(2026, 11, 29, 14, 0, 0, DateTimeKind.Utc), journal), Is.EqualTo(expected));
        }

        [Test]
        public void Folder_IsApprovals()
        {
            Assert.That(Path.GetFileName(_journal.ApprovalsDirectory), Is.EqualTo("Approvals"));
        }

        [Test]
        public async Task Append_ScriptAndMcpCalls_GoToSeparateFiles()
        {
            var moment = new DateTime(2026, 11, 29, 14, 3, 12, DateTimeKind.Utc);
            ToolApprovalJournalEntry script = Entry(moment);
            script.Journal = ToolApprovalJournals.Script;

            await _journal.AppendAsync(Entry(moment));
            await _journal.AppendAsync(script);

            var names = _fileSystem.GetAllFiles().Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal).ToList();
            Assert.That(names, Is.EqualTo(new[] { "202611_mcp-approvals.jsonl", "202611_script-approvals.jsonl" }));
        }

        [Test]
        public async Task Append_WritesOneLinePerCall()
        {
            var moment = new DateTime(2026, 11, 29, 14, 3, 12, DateTimeKind.Utc);

            await _journal.AppendAsync(Entry(moment));
            await _journal.AppendAsync(Entry(moment, ToolApprovalDecisions.Denied));

            var filePath = _fileSystem.GetAllFiles().Single();
            Assert.That(
                filePath.Replace('/', '\\'),
                Is.EqualTo(Path.Combine(_directory, "202611" + ToolApprovalJournal.McpFileSuffix)).IgnoreCase);
            Assert.That(Lines().Count, Is.EqualTo(2));
        }

        [Test]
        public async Task Append_KeepsTheFieldsOfTheCall()
        {
            await _journal.AppendAsync(Entry(new DateTime(2026, 11, 29, 14, 3, 12, DateTimeKind.Utc), ToolApprovalDecisions.UserAlways));

            JObject line = ParseLine(Lines().Single());

            Assert.That((string)line["ts"], Is.EqualTo("2026-11-29T14:03:12Z"));
            Assert.That((string)line["solution_dir"], Is.Null);
            Assert.That((string)line["chatSessionId"], Is.EqualTo("11111111-2222-3333-4444-555555555555"));
            Assert.That((string)line["server"], Is.EqualTo("github"));
            Assert.That((string)line["tool"], Is.EqualTo("create_issue"));
            Assert.That((string)line["mode"], Is.EqualTo("ask"));
            Assert.That((string)line["decision"], Is.EqualTo(ToolApprovalDecisions.UserAlways));
            Assert.That((int)line["args"]["a"], Is.EqualTo(1), "the arguments are written whole");
        }

        [Test]
        public async Task Append_StoresTheSolutionFolder()
        {
            var journal = CreateJournal(new AppSettings(), solutionDirectory: () => @"D:\Work\lmlocal");

            await journal.AppendAsync(Entry(new DateTime(2026, 11, 29, 14, 3, 12, DateTimeKind.Utc)));

            Assert.That((string)ParseLine(Lines().Single())["solution_dir"], Is.EqualTo(@"D:\Work\lmlocal"));
        }

        [Test]
        public async Task Append_DateLikeTextOfTheArguments_StaysAsItIs()
        {
            await _journal.AppendAsync(Entry(new DateTime(2026, 11, 29, 14, 3, 12, DateTimeKind.Utc), argumentsJson: "{\"since\":\"2025-11-25T10:00:00+05:00\"}"));

            string line = Lines().Single();
            Assert.That(line, Does.Contain("\"2025-11-25T10:00:00+05:00\""), "a string shaped like a date is not moved to another time zone");
            Assert.That((string)ParseLine(line)["args"]["since"], Is.EqualTo("2025-11-25T10:00:00+05:00"));
        }

        [Test]
        public async Task Append_KeepsBrokenArgumentsAsRawText()
        {
            await _journal.AppendAsync(Entry(new DateTime(2026, 11, 29, 14, 3, 12, DateTimeKind.Utc), argumentsJson: "{not json"));

            Assert.That((string)ParseLine(Lines().Single())["args"], Is.EqualTo("{not json"));
        }

        [Test]
        public async Task Append_WritesEvenWhenChatLoggingIsOff()
        {
            var settings = new Mock<ISettingsManager>();
            settings.Setup(s => s.LocalAppDataFolder).Returns("LMLocalChat");
            settings.Setup(s => s.Current).Returns(new AppSettings { EnableChatLogging = false });

            var journal = new ToolApprovalJournal(settings.Object, _fileSystem, new FakeLockManager(), () => null);

            await journal.AppendAsync(Entry(new DateTime(2026, 11, 29, 14, 3, 12, DateTimeKind.Utc)));

            Assert.That(_fileSystem.GetAllFiles().Count(), Is.EqualTo(1), "the journal is an audit trail, not a debug log");
        }

        [Test]
        public void Append_WriteFailure_DoesNotThrow()
        {
            var fileSystem = new Mock<IFileSystem>();
            fileSystem.Setup(f => f.CreateDirectory(It.IsAny<string>()));
            fileSystem.Setup(f => f.EnsureDirectoryExistsForFile(It.IsAny<string>()));
            fileSystem.Setup(f => f.FileExists(It.IsAny<string>())).Returns(false);
            fileSystem
                .Setup(f => f.WriteAllBytesAsync(It.IsAny<string>(), It.IsAny<byte[]>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new IOException("disk is full"));

            var journal = CreateJournal(new AppSettings(), fileSystem.Object);

            Assert.DoesNotThrowAsync(async () => await journal.AppendAsync(Entry(new DateTime(2026, 11, 29, 14, 3, 12, DateTimeKind.Utc))));
        }
    }
}
