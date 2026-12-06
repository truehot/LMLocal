using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using LMLocal.Core.Common;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.Persistence;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure
{
    /// <summary>
    /// Moves the hourly logs of the earlier layout into one file per session, keeping the order of the lines and the solution of the first message.
    /// </summary>
    [TestFixture]
    public class ChatHistoryMigrationTests
    {
        private const string SolutionDir = @"D:\Work\lmlocal";
        private const string SolutionPath = @"D:\Work\lmlocal\LMLocal.sln";

        private string _root;
        private string _history;

        [SetUp]
        public void SetUp()
        {
            _root = Path.Combine(Path.GetTempPath(), "lmlocal-migration-tests", Guid.NewGuid().ToString("N"));
            _history = Path.Combine(_root, "ChatHistory");
            Directory.CreateDirectory(_history);
        }

        [TearDown]
        public void TearDown()
        {
            try
            {
                if (Directory.Exists(_root))
                    Directory.Delete(_root, true);
            }
            catch (IOException)
            {
            }
        }

        private static string MessageLine(string sessionId, string role, string content, string timestamp, string solutionDir = null, string solutionFile = null)
        {
            var line = new Dictionary<string, object>
            {
                { "type", "message" },
                { "session_id", sessionId },
                { "timestamp", timestamp },
                { "role", role },
                { "content", content },
                { "solution_dir", solutionDir },
                { "solution_file", solutionFile }
            };

            return Newtonsoft.Json.JsonConvert.SerializeObject(line);
        }

        private void WriteHourlyFile(string name, params string[] lines)
        {
            File.WriteAllLines(Path.Combine(_history, name), lines);
        }

        private ChatHistoryMigration CreateMigration()
        {
            return new ChatHistoryMigration(_history, new DefaultFileSystem());
        }

        private static string SessionPath(string historyDir, string solutionDir, string month, string sessionId)
        {
            return Path.Combine(historyDir, SolutionHash.ComputeFolderName(solutionDir), month, sessionId + ".jsonl");
        }

        [Test]
        public async Task Run_GroupsTheHourlyLinesIntoOneFilePerSession()
        {
            WriteHourlyFile("20261120_08_log.jsonl",
                MessageLine("s1", "user", "q1", "2026-11-20T08:10:00Z", SolutionDir, SolutionPath),
                MessageLine("s2", "user", "q2", "2026-11-20T08:20:00Z", SolutionDir, SolutionPath));

            WriteHourlyFile("20261120_09_log.jsonl",
                MessageLine("s1", "assistant", "a1", "2026-11-20T09:10:00Z", SolutionDir, SolutionPath));

            await CreateMigration().RunAsync();

            string first = SessionPath(_history, SolutionDir, "202611", "s1");
            string second = SessionPath(_history, SolutionDir, "202611", "s2");

            Assert.That(File.Exists(first), Is.True);
            Assert.That(File.Exists(second), Is.True);

            string[] lines = File.ReadAllLines(first);

            Assert.That(lines, Has.Length.EqualTo(3));
            Assert.That(lines[0], Does.Contain("session_start"));
            Assert.That(lines[1], Does.Contain("q1"), "the original order of the lines is kept");
            Assert.That(lines[2], Does.Contain("a1"));
        }

        [Test]
        public async Task Run_WritesASessionHeaderWithTheSolutionOfTheFirstMessage()
        {
            WriteHourlyFile("20261120_08_log.jsonl",
                MessageLine("s1", "user", "q1", "2026-11-20T08:10:00Z", SolutionDir, SolutionPath));

            await CreateMigration().RunAsync();

            JObject header = JObject.Parse(File.ReadAllLines(SessionPath(_history, SolutionDir, "202611", "s1"))[0]);

            Assert.That(header.Value<string>("session_id"), Is.EqualTo("s1"));
            Assert.That(header.Value<string>("solution"), Is.EqualTo(SolutionPath));
            Assert.That(header.Value<string>("vs"), Is.Null, "the earlier logs recorded no installation");
            Assert.That(header.Value<string>("tab_id"), Is.EqualTo("main"));
        }

        [Test]
        public async Task Run_PutsSessionsWithoutSolutionIntoTheNoSolutionFolder()
        {
            WriteHourlyFile("20261120_08_log.jsonl",
                MessageLine("s2", "user", "q2", "2026-11-20T08:20:00Z"));

            await CreateMigration().RunAsync();

            Assert.That(File.Exists(Path.Combine(_history, "no-solution", "202611", "s2.jsonl")), Is.True);
        }

        [Test]
        public async Task Run_KeepsTheLinesOfAFallbackFile()
        {
            WriteHourlyFile("20261120_08_log_0123456789abcdef0123456789abcdef.jsonl",
                MessageLine("s1", "user", "q1", "2026-11-20T08:10:00Z", SolutionDir, SolutionPath));

            await CreateMigration().RunAsync();

            Assert.That(File.ReadAllLines(SessionPath(_history, SolutionDir, "202611", "s1")), Has.Length.EqualTo(2));
        }

        [Test]
        public async Task Run_ParksTheHourlyFilesInTheOldFolder()
        {
            WriteHourlyFile("20261120_08_log.jsonl",
                MessageLine("s1", "user", "q1", "2026-11-20T08:10:00Z", SolutionDir, SolutionPath));

            await CreateMigration().RunAsync();

            Assert.That(Directory.GetFiles(_history, "*.jsonl"), Is.Empty, "the history folder holds no hourly log any more");
            Assert.That(File.Exists(Path.Combine(_root, "ChatHistory_Old", "20261120_08_log.jsonl")), Is.True,
                "the old logs are parked next to the history folder");
        }

        [Test]
        public async Task Run_ASecondTime_ChangesNothing()
        {
            WriteHourlyFile("20261120_08_log.jsonl",
                MessageLine("s1", "user", "q1", "2026-11-20T08:10:00Z", SolutionDir, SolutionPath));

            await CreateMigration().RunAsync();

            string path = SessionPath(_history, SolutionDir, "202611", "s1");
            DateTime firstWrite = File.GetLastWriteTimeUtc(path);

            await Task.Delay(50);
            await CreateMigration().RunAsync();

            Assert.That(File.GetLastWriteTimeUtc(path), Is.EqualTo(firstWrite), "there is nothing left to migrate");
        }

        [Test]
        public async Task Run_AfterAPartialRun_ProducesTheSameFiles()
        {
            WriteHourlyFile("20261120_08_log.jsonl",
                MessageLine("s1", "user", "q1", "2026-11-20T08:10:00Z", SolutionDir, SolutionPath),
                MessageLine("s2", "user", "q2", "2026-11-20T08:20:00Z", SolutionDir, SolutionPath));

            await CreateMigration().RunAsync();

            string second = SessionPath(_history, SolutionDir, "202611", "s2");
            string expected = string.Join("\n", File.ReadAllLines(second));

            string parked = Path.Combine(_root, "ChatHistory_Old", "20261120_08_log.jsonl");
            File.Delete(second);
            File.Copy(parked, Path.Combine(_history, "20261120_08_log.jsonl"));

            await CreateMigration().RunAsync();

            Assert.That(File.Exists(second), Is.True, "the run that died before this session is repeated");
            Assert.That(string.Join("\n", File.ReadAllLines(second)), Is.EqualTo(expected));
        }

        [Test]
        public async Task Run_WhenASessionCannotBeWritten_LeavesEveryHourlyFileForTheNextStart()
        {
            WriteHourlyFile("20261120_08_log.jsonl",
                MessageLine("s1", "user", "q1", "2026-11-20T08:10:00Z", SolutionDir, SolutionPath));

            // A folder where the temporary file of the session goes makes its write fail.
            Directory.CreateDirectory(SessionPath(_history, SolutionDir, "202611", "s1") + ".tmp");

            await CreateMigration().RunAsync();

            Assert.That(File.Exists(Path.Combine(_history, "20261120_08_log.jsonl")), Is.True, "nothing is parked while a session is missing");
            Assert.That(File.Exists(Path.Combine(_history, "migration.done")), Is.False);
            Assert.That(CreateMigration().IsNeeded(), Is.True, "the next start migrates again");
        }

        [Test]
        public async Task Run_AfterParkingWasCutShort_OnlyParksTheRest_AndKeepsTheSessionFiles()
        {
            WriteHourlyFile("20261120_08_log.jsonl",
                MessageLine("s1", "user", "q1", "2026-11-20T08:10:00Z", SolutionDir, SolutionPath));
            WriteHourlyFile("20261120_09_log.jsonl",
                MessageLine("s1", "assistant", "a1", "2026-11-20T09:10:00Z", SolutionDir, SolutionPath));

            await CreateMigration().RunAsync();

            string session = SessionPath(_history, SolutionDir, "202611", "s1");
            string expected = string.Join("\n", File.ReadAllLines(session));

            // The run wrote every session and its marker, then parked only the first hourly file.
            File.Move(Path.Combine(_root, "ChatHistory_Old", "20261120_09_log.jsonl"), Path.Combine(_history, "20261120_09_log.jsonl"));
            File.WriteAllText(Path.Combine(_history, "migration.done"), string.Empty);

            await CreateMigration().RunAsync();

            Assert.That(string.Join("\n", File.ReadAllLines(session)), Is.EqualTo(expected),
                "the session is not rewritten from the lines of the hourly files that were left");
            Assert.That(Directory.GetFiles(_history, "*.jsonl"), Is.Empty);
            Assert.That(File.Exists(Path.Combine(_history, "migration.done")), Is.False);
        }

        [Test]
        public async Task Run_ReplacesATemporaryFileLeftByAnInterruptedRun()
        {
            WriteHourlyFile("20261120_08_log.jsonl",
                MessageLine("s1", "user", "q1", "2026-11-20T08:10:00Z", SolutionDir, SolutionPath));

            string session = SessionPath(_history, SolutionDir, "202611", "s1");
            Directory.CreateDirectory(Path.GetDirectoryName(session));
            File.WriteAllText(session + ".tmp", "half written\n");

            await CreateMigration().RunAsync();

            string[] lines = File.ReadAllLines(session);

            Assert.That(lines, Has.Length.EqualTo(2));
            Assert.That(lines[0], Does.Contain("session_start"));
            Assert.That(File.Exists(session + ".tmp"), Is.False);
        }

        [Test]
        public async Task Run_GivesEachSessionFileTheTimeOfItsLastLine()
        {
            WriteHourlyFile("20261120_08_log.jsonl",
                MessageLine("s1", "user", "q1", "2026-11-20T08:10:00Z", SolutionDir, SolutionPath),
                MessageLine("s2", "user", "q2", "2026-11-20T08:20:00Z", SolutionDir, SolutionPath));
            WriteHourlyFile("20261120_09_log.jsonl",
                MessageLine("s1", "assistant", "a1", "2026-11-20T09:10:00Z", SolutionDir, SolutionPath));

            await CreateMigration().RunAsync();

            Assert.That(File.GetLastWriteTimeUtc(SessionPath(_history, SolutionDir, "202611", "s1")),
                Is.EqualTo(new DateTime(2026, 11, 20, 9, 10, 0, DateTimeKind.Utc)),
                "the newest-first order of the sessions is the order of their last messages, not of the migration");
            Assert.That(File.GetLastWriteTimeUtc(SessionPath(_history, SolutionDir, "202611", "s2")),
                Is.EqualTo(new DateTime(2026, 11, 20, 8, 20, 0, DateTimeKind.Utc)));
        }

        [Test]
        public async Task Run_ReturnsTheNumberOfWrittenSessions()
        {
            WriteHourlyFile("20261120_08_log.jsonl",
                MessageLine("s1", "user", "q1", "2026-11-20T08:10:00Z", SolutionDir, SolutionPath),
                MessageLine("s2", "user", "q2", "2026-11-20T08:20:00Z", SolutionDir, SolutionPath));

            ChatHistoryImportResult result = await CreateMigration().RunAsync();

            Assert.That(result.Imported, Is.EqualTo(2));
            Assert.That(result.NothingToImport, Is.False);
            Assert.That(result.OldLogsLeft, Is.False);
            Assert.That(result.Error, Is.Null);
        }

        [Test]
        public async Task Run_ASecondTime_ReportsNothingToImport()
        {
            WriteHourlyFile("20261120_08_log.jsonl",
                MessageLine("s1", "user", "q1", "2026-11-20T08:10:00Z", SolutionDir, SolutionPath));

            await CreateMigration().RunAsync();

            ChatHistoryImportResult result = await CreateMigration().RunAsync();

            Assert.That(result.NothingToImport, Is.True);
            Assert.That(result.Imported, Is.Zero);
            Assert.That(result.Error, Is.Null);
        }

        [Test]
        public async Task Run_WhenASessionCannotBeWritten_ReportsTheFailure()
        {
            WriteHourlyFile("20261120_08_log.jsonl",
                MessageLine("s1", "user", "q1", "2026-11-20T08:10:00Z", SolutionDir, SolutionPath));

            Directory.CreateDirectory(SessionPath(_history, SolutionDir, "202611", "s1") + ".tmp");

            ChatHistoryImportResult result = await CreateMigration().RunAsync();

            Assert.That(result.Error, Is.Not.Null.And.Not.Empty);
            Assert.That(result.Imported, Is.Zero);
            Assert.That(File.Exists(Path.Combine(_history, "20261120_08_log.jsonl")), Is.True, "nothing is parked when a session could not be written");
            Assert.That(File.Exists(Path.Combine(_history, "migration.done")), Is.False, "the marker is written only after every session file");
        }

        [Test]
        public async Task Run_AfterTheMarker_WhenTheOldLogsStillCannotBeParked_ReportsThemLeft()
        {
            WriteHourlyFile("20261120_08_log.jsonl",
                MessageLine("s1", "user", "q1", "2026-11-20T08:10:00Z", SolutionDir, SolutionPath));

            File.WriteAllText(Path.Combine(_root, "ChatHistory_Old"), "a file where the folder of the old logs goes");

            await CreateMigration().RunAsync();
            ChatHistoryImportResult second = await CreateMigration().RunAsync();

            Assert.That(second.Imported, Is.Zero, "the sessions were written by the first run");
            Assert.That(second.NothingToImport, Is.False);
            Assert.That(second.OldLogsLeft, Is.True);
            Assert.That(second.Error, Is.Null);
        }

        [Test]
        public async Task Run_WhenTheOldLogsCannotBeParked_KeepsTheMarker_AndTheNextRunOnlyParksThem()
        {
            WriteHourlyFile("20261120_08_log.jsonl",
                MessageLine("s1", "user", "q1", "2026-11-20T08:10:00Z", SolutionDir, SolutionPath));

            string oldFolder = Path.Combine(_root, "ChatHistory_Old");
            File.WriteAllText(oldFolder, "a file where the folder of the old logs goes");

            ChatHistoryImportResult result = await CreateMigration().RunAsync();

            Assert.That(result.Imported, Is.EqualTo(1));
            Assert.That(result.OldLogsLeft, Is.True, "the user is told that the old logs were not moved");
            Assert.That(File.Exists(Path.Combine(_history, "migration.done")), Is.True, "the marker stays, so the next import only parks the logs");
            Assert.That(CreateMigration().IsNeeded(), Is.True);

            File.Delete(oldFolder);

            ChatHistoryImportResult second = await CreateMigration().RunAsync();

            Assert.That(second.NothingToImport, Is.True);
            Assert.That(second.OldLogsLeft, Is.False);
            Assert.That(Directory.GetFiles(_history, "*.jsonl"), Is.Empty);
            Assert.That(File.Exists(Path.Combine(oldFolder, "20261120_08_log.jsonl")), Is.True);
        }

        [Test]
        public void IsHourlyFileName_RecognizesTheNamesOfTheEarlierLayout()
        {
            Assert.That(ChatHistoryMigration.IsHourlyFileName("20261120_08_log.jsonl"), Is.True);
            Assert.That(ChatHistoryMigration.IsHourlyFileName("20261120_08_log_0123456789abcdef0123456789abcdef.jsonl"), Is.True);
            Assert.That(ChatHistoryMigration.IsHourlyFileName("3f2a4b5c.jsonl"), Is.False);
            Assert.That(ChatHistoryMigration.IsHourlyFileName("manifest.json"), Is.False);
        }
    }
}
