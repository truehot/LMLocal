using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Application.Chat;
using LMLocal.Core.Common;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.LlmApi.Provider;
using LMLocal.Infrastructure.Persistence;
using Moq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure
{
    /// <summary>
    /// Layout of the chat history: one file per session, in a folder per solution and month, held open by the window that writes it.
    /// </summary>
    [TestFixture]
    public class ChatPersistenceServiceSessionFileTests
    {
        private const string SolutionDir = @"D:\Work\lmlocal";
        private const string SolutionPath = @"D:\Work\lmlocal\LMLocal.sln";
        private const string OtherSolutionDir = @"D:\Work\build";
        private const string OtherSolutionPath = @"D:\Work\build\BuildFixture.sln";
        private const string VsKey = "17.0_9fc9171c";

        private string _root;
        private Mock<ISettingsManager> _settings;

        [SetUp]
        public void SetUp()
        {
            _root = Path.Combine(Path.GetTempPath(), "lmlocal-session-tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_root);

            _settings = new Mock<ISettingsManager>();
            _settings.Setup(s => s.LocalAppDataFolder).Returns("LMLocalChat");
            _settings.Setup(s => s.ChatHistoryFolder).Returns("ChatHistory");
            _settings.Setup(s => s.ChatHistoryFileLabel).Returns("log");
            _settings.Setup(s => s.Current).Returns(new AppSettings { EnableChatLogging = true });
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

        private ChatPersistenceService CreateService(
            string solutionDirectory = SolutionDir,
            string solutionPath = SolutionPath,
            string vsKey = VsKey,
            bool loggingEnabled = true,
            IFileSystem fileSystem = null)
        {
            _settings.Setup(s => s.Current).Returns(new AppSettings { EnableChatLogging = loggingEnabled });

            return new ChatPersistenceService(
                _settings.Object,
                fileSystem ?? new DefaultFileSystem(),
                _root,
                FileLockManager.Shared,
                () => WorkspaceOf(solutionDirectory, solutionPath),
                () => vsKey);
        }

        /// <summary>The workspace of a test: a solution when both parts are given, a folder when only the directory is, and nothing when the directory is blank.</summary>
        private static WorkspaceInfo WorkspaceOf(string directory, string path)
        {
            if (string.IsNullOrWhiteSpace(directory))
                return WorkspaceInfo.None;

            return string.IsNullOrWhiteSpace(path) ? WorkspaceInfo.Folder(directory) : WorkspaceInfo.Solution(directory, path);
        }

        private string[] SessionFiles()
        {
            return Directory.GetFiles(_root, "*.jsonl", SearchOption.AllDirectories);
        }

        /// <summary>
        /// Reads a session file although the service keeps it open for writing, the way the history dialog does.
        /// </summary>
        private static string[] ReadSessionLines(string path)
        {
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var reader = new StreamReader(stream))
            {
                var lines = new List<string>();
                string line;

                while ((line = reader.ReadLine()) != null)
                    lines.Add(line);

                return lines.ToArray();
            }
        }

        [Test]
        public async Task SaveLastMessage_CreatesTheFileOfTheSessionUnderItsSolutionAndMonth()
        {
            using (var service = CreateService())
            {
                await service.SaveLastMessageAsync(new ChatMessage("user", "hello"));

                string path = SessionFiles().Single();

                Assert.That(Path.GetFileNameWithoutExtension(path), Is.EqualTo(service.CurrentSessionId.ToString()));
                Assert.That(Path.GetFileName(Path.GetDirectoryName(path)), Does.Match(@"^\d{6}$"), "the month folder of the first line");
                Assert.That(Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(path))),
                    Is.EqualTo(SolutionHash.ComputeFolderName(SolutionDir)), "the folder of the open solution");
            }
        }

        [Test]
        public async Task SaveLastMessage_WritesTheSessionHeaderAsTheFirstLine()
        {
            using (var service = CreateService())
            {
                await service.SaveLastMessageAsync(new ChatMessage("user", "hello"));

                string[] lines = ReadSessionLines(SessionFiles().Single());
                JObject header = JObject.Parse(lines[0]);

                Assert.That(header.Value<string>("type"), Is.EqualTo("session_start"));
                Assert.That(header.Value<string>("session_id"), Is.EqualTo(service.CurrentSessionId.ToString()));
                Assert.That(header.Value<string>("solution"), Is.EqualTo(SolutionPath));
                Assert.That(header.Value<string>("vs"), Is.EqualTo(VsKey));
                Assert.That(header.Value<string>("tab_id"), Is.EqualTo("main"));
                Assert.That(lines[1], Does.Contain("\"role\":\"user\""));
                Assert.That(lines[1], Does.Not.Contain("solution_dir"), "the solution is recorded once, in the header");
            }
        }

        [Test]
        public async Task SaveLastMessage_WithoutSolution_UsesTheNoSolutionFolder()
        {
            using (var service = CreateService(solutionDirectory: null, solutionPath: null))
            {
                await service.SaveLastMessageAsync(new ChatMessage("user", "hello"));

                string path = SessionFiles().Single();

                Assert.That(service.CurrentSolutionKey, Is.EqualTo("no-solution"));
                Assert.That(Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(path))), Is.EqualTo("no-solution"));
            }
        }

        [Test]
        public async Task SaveLastMessage_WithLoggingOff_WritesNoFile()
        {
            using (var service = CreateService(loggingEnabled: false))
            {
                await service.SaveLastMessageAsync(new ChatMessage("user", "hello"));

                Assert.That(SessionFiles(), Is.Empty);
            }
        }

        [Test]
        public async Task MarkNewSession_WritesNoFile_AndTheNextMessageStartsANewOne()
        {
            using (var service = CreateService())
            {
                await service.SaveLastMessageAsync(new ChatMessage("user", "first"));
                string firstId = service.CurrentSessionId.ToString();

                await service.MarkNewSessionAsync();

                Assert.That(service.CurrentSessionId.ToString(), Is.Not.EqualTo(firstId));
                Assert.That(SessionFiles(), Has.Length.EqualTo(1), "the new session has written nothing yet");

                await service.SaveLastMessageAsync(new ChatMessage("user", "second"));

                Assert.That(SessionFiles(), Has.Length.EqualTo(2));
            }
        }

        [Test]
        public async Task StartSessionWithMessages_WritesTheHeaderAndTheMessages()
        {
            using (var service = CreateService())
            {
                bool started = await service.StartSessionWithMessagesAsync(new List<ChatMessage>
                {
                    new ChatMessage("user", "hello"),
                    new ChatMessage("assistant", "hi")
                });

                Assert.That(started, Is.True);

                string[] lines = ReadSessionLines(SessionFiles().Single());

                Assert.That(lines, Has.Length.EqualTo(3));
                Assert.That(lines[0], Does.Contain("session_start"));
                Assert.That(lines[1], Does.Contain("\"role\":\"user\""));
                Assert.That(lines[2], Does.Contain("\"role\":\"assistant\""));
            }
        }

        [Test]
        public async Task StartSessionWithoutMessages_LeavesNoFile()
        {
            using (var service = CreateService())
            {
                await service.StartSessionWithMessagesAsync(new List<ChatMessage>());

                Assert.That(SessionFiles(), Is.Empty, "an empty session leaves nothing behind");
            }
        }

        [Test]
        public async Task ContinuingASession_AppendsToItsOwnFileUnderItsOwnId()
        {
            string sessionId;

            using (var first = CreateService())
            {
                await first.SaveLastMessageAsync(new ChatMessage("user", "hello"));
                sessionId = first.CurrentSessionId.ToString();
            }

            using (var second = CreateService())
            {
                var loaded = await second.LoadSessionByIdAsync(sessionId, continueSession: true);

                Assert.That(loaded.Select(message => message.Content), Is.EqualTo(new object[] { "hello" }));
                Assert.That(second.CurrentSessionId.ToString(), Is.EqualTo(sessionId), "a continued conversation keeps its id");

                await second.SaveLastMessageAsync(new ChatMessage("assistant", "hi"));
            }

            string[] files = SessionFiles();

            Assert.That(files, Has.Length.EqualTo(1), "the continued messages go into the file of the session");
            Assert.That(ReadSessionLines(files[0]), Has.Length.EqualTo(3));
        }

        [Test]
        public async Task SessionFileHeldByAnotherWindow_IsNotWritten()
        {
            string sessionId;
            string path;

            using (var first = CreateService())
            {
                await first.SaveLastMessageAsync(new ChatMessage("user", "hello"));
                sessionId = first.CurrentSessionId.ToString();
                path = SessionFiles().Single();
            }

            using (new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read))
            using (var second = CreateService())
            {
                var loaded = await second.LoadSessionByIdAsync(sessionId, continueSession: true);

                Assert.That(loaded, Is.Empty, "a session another window holds is not continued");
                Assert.That(second.CurrentSessionId.ToString(), Is.Not.EqualTo(sessionId));

                await second.SaveLastMessageAsync(new ChatMessage("assistant", "hi"));

                string[] lines = ReadSessionLines(path);

                Assert.That(lines, Has.Length.EqualTo(2), "nothing is appended to a file another window holds");
                Assert.That(string.Join("\n", lines), Does.Not.Contain("hi"));
                Assert.That(SessionFiles(), Has.Length.EqualTo(2), "the window writes into a session of its own");
            }
        }

        [Test]
        public async Task ContinuedSession_IsTakenAtOnce_BeforeItsFirstNewMessage()
        {
            string sessionId;

            using (var first = CreateService())
            {
                await first.SaveLastMessageAsync(new ChatMessage("user", "hello"));
                sessionId = first.CurrentSessionId.ToString();
            }

            using (var second = CreateService())
            {
                var loaded = await second.LoadSessionByIdAsync(sessionId, continueSession: true);
                Assert.That(loaded, Has.Count.EqualTo(1));

                using (var third = CreateService())
                {
                    Assert.That(third.IsSessionTaken(sessionId), Is.True, "two windows of one Visual Studio cannot restore the same session");

                    var refused = await third.LoadSessionByIdAsync(sessionId, continueSession: true);
                    Assert.That(refused, Is.Empty);
                }
            }
        }

        [Test]
        public async Task ContinuedSession_KeepsWritingIntoTheMonthItWasCreatedIn()
        {
            string sessionId = Guid.NewGuid().ToString();
            string folder = Path.Combine(_root, SolutionHash.ComputeFolderName(SolutionDir), "201901");
            string path = Path.Combine(folder, sessionId + ".jsonl");

            Directory.CreateDirectory(folder);
            File.WriteAllText(path,
                ChatLogSerializer.BuildSessionStartMarker(sessionId, new DateTime(2019, 1, 31, 23, 0, 0, DateTimeKind.Utc), SolutionPath, VsKey, "main")
                + ChatLogSerializer.BuildMessageLine(new ChatMessage("user", "old"), sessionId, new DateTime(2019, 1, 31, 23, 0, 1, DateTimeKind.Utc)));

            using (var service = CreateService())
            {
                await service.LoadSessionByIdAsync(sessionId, continueSession: true);
                await service.SaveLastMessageAsync(new ChatMessage("assistant", "new"));
            }

            Assert.That(SessionFiles(), Is.EqualTo(new[] { path }), "a continued session stays in the folder of its first line");
            Assert.That(ReadSessionLines(path), Has.Length.EqualTo(3));
        }

        [Test]
        public async Task SessionVersion_GrowsWithEveryOpenedChat_AlsoOnReturnToAnEarlierOne()
        {
            using (var service = CreateService())
            {
                await service.SaveLastMessageAsync(new ChatMessage("user", "hello"));
                string sessionId = service.CurrentSessionId.ToString();
                int first = service.SessionVersion;

                await service.SaveLastMessageAsync(new ChatMessage("assistant", "hi"));
                await service.LoadSessionByIdAsync(sessionId, continueSession: true);
                Assert.That(service.SessionVersion, Is.EqualTo(first), "the same chat stays open");

                await service.MarkNewSessionAsync();
                int another = service.SessionVersion;
                Assert.That(another, Is.GreaterThan(first), "a new chat was opened");

                await service.LoadSessionByIdAsync(sessionId, continueSession: true);
                Assert.That(service.CurrentSessionId.ToString(), Is.EqualTo(sessionId));
                Assert.That(service.SessionVersion, Is.GreaterThan(another), "a return to the first chat counts as opening a chat");
            }
        }

        [Test]
        public async Task SessionFileOnlyBeingRead_IsNotTaken()
        {
            using (var writer = CreateService())
            {
                await writer.SaveLastMessageAsync(new ChatMessage("user", "hello"));
                string sessionId = writer.CurrentSessionId.ToString();
                string path = SessionFiles().Single();
                await writer.MarkNewSessionAsync();

                using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (var other = CreateService())
                {
                    Assert.That(other.IsSessionTaken(sessionId), Is.False, "the history dialog or the search of another window only reads it");
                }
            }
        }

        [Test]
        public async Task MarkNewSession_NotAwaited_ThenSave_WritesUnderTheNewSession()
        {
            using (var service = CreateService())
            {
                await service.SaveLastMessageAsync(new ChatMessage("user", "first"));
                string firstId = service.CurrentSessionId.ToString();

                Task marker = service.MarkNewSessionAsync();
                Task save = service.SaveLastMessageAsync(new ChatMessage("user", "second"));
                await Task.WhenAll(marker, save);

                string newId = service.CurrentSessionId.ToString();
                string newFile = SessionFiles().Single(path => Path.GetFileNameWithoutExtension(path) == newId);

                Assert.That(newId, Is.Not.EqualTo(firstId));
                Assert.That(ReadSessionLines(newFile).Last(), Does.Contain("second"));
            }
        }

        [Test]
        public async Task ConcurrentSaves_KeepEveryLine()
        {
            using (var service = CreateService())
            {
                await Task.WhenAll(Enumerable.Range(0, 50)
                    .Select(i => service.SaveLastMessageAsync(new ChatMessage("user", "message " + i))));

                string[] lines = ReadSessionLines(SessionFiles().Single());

                Assert.That(lines, Has.Length.EqualTo(51), "the header and every message, none lost or torn");
                Assert.That(lines.Skip(1).All(line => JObject.Parse(line).Value<string>("type") == "message"), Is.True);
            }
        }

        [Test]
        public async Task SaveMessages_WritesTheBatchInOrder()
        {
            using (var service = CreateService())
            {
                await service.SaveMessagesAsync(new[]
                {
                    new ChatMessage("user", "q"),
                    new ChatMessage("assistant", "a")
                });

                string[] lines = ReadSessionLines(SessionFiles().Single());

                Assert.That(lines.Skip(1).Select(line => JObject.Parse(line).Value<string>("role")), Is.EqualTo(new[] { "user", "assistant" }));
            }
        }

        [Test]
        public async Task StartSessionWithMessages_WithLoggingOff_ReturnsFalseAndWritesNothing()
        {
            using (var service = CreateService(loggingEnabled: false))
            {
                bool started = await service.StartSessionWithMessagesAsync(new List<ChatMessage> { new ChatMessage("user", "hello") });

                Assert.That(started, Is.False);
                Assert.That(SessionFiles(), Is.Empty);
            }
        }

        [Test]
        public async Task ToolCalls_RoundTripAsTheCoreType()
        {
            using (var service = CreateService())
            {
                await service.SaveLastMessageAsync(new ChatMessage("assistant", "using tools")
                {
                    ToolCalls = new List<ChatToolCall> { new ChatToolCall { Id = "call_1", Name = "search", Arguments = "{\"query\":\"test\"}" } }
                });

                var loaded = await service.LoadSessionByIdAsync(service.CurrentSessionId.ToString());

                Assert.That(loaded, Has.Count.EqualTo(1));
                Assert.That(loaded[0].ToolCalls, Is.InstanceOf<List<ChatToolCall>>());
                Assert.That(loaded[0].ToolCalls[0].Id, Is.EqualTo("call_1"));
                Assert.That(loaded[0].ToolCalls[0].Name, Is.EqualTo("search"));
            }
        }

        [Test]
        public async Task ReadChats_ReportsEachChatNewestFirst_AndKeepsSessionsApart()
        {
            string olderId;

            using (var first = CreateService())
            {
                await first.SaveMessagesAsync(new[] { new ChatMessage("user", "qA"), new ChatMessage("assistant", "aA") });
                olderId = first.CurrentSessionId.ToString();
            }

            await Task.Delay(50);

            using (var second = CreateService())
            {
                await second.SaveMessagesAsync(new[]
                {
                    new ChatMessage("user", "q1"), new ChatMessage("assistant", "a1"),
                    new ChatMessage("user", "q2"), new ChatMessage("assistant", "a2")
                });

                var chats = new List<ChatLog>();
                await second.ReadChatsAsync(null, null, chat =>
                {
                    chats.Add(chat);
                    return true;
                });

                Assert.That(chats.Select(chat => string.Join(",", chat.Entries.Select(entry => entry.Message.Content))),
                    Is.EqualTo(new[] { "q2,a2", "q1,a1", "qA,aA" }));
                Assert.That(chats.Last().SessionId, Is.EqualTo(olderId));
            }
        }

        [Test]
        public async Task ReadChats_KeepsOnlyTheRequestedSolution()
        {
            string ownChatId;

            using (var own = CreateService())
            {
                await own.SaveLastMessageAsync(new ChatMessage("user", "own solution"));
                ownChatId = own.CurrentSessionId.ToString();
            }

            using (var other = CreateService(OtherSolutionDir, OtherSolutionPath))
                await other.SaveLastMessageAsync(new ChatMessage("user", "another solution"));

            using (var reader = CreateService())
            {
                var ownChats = new List<ChatLog>();
                await reader.ReadChatsAsync(reader.CurrentSolutionKey, null, chat =>
                {
                    ownChats.Add(chat);
                    return true;
                });

                var allChats = new List<ChatLog>();
                await reader.ReadChatsAsync(null, null, chat =>
                {
                    allChats.Add(chat);
                    return true;
                });

                Assert.That(ownChats.Select(chat => chat.SessionId), Is.EqualTo(new[] { ownChatId }));
                Assert.That(allChats, Has.Count.EqualTo(2), "a null key reads every solution folder");
            }
        }

        [Test]
        public async Task ReadChats_StopsWhenTheCallbackAsksForNoMore()
        {
            using (var writer = CreateService())
            {
                await writer.SaveLastMessageAsync(new ChatMessage("user", "first"));
                await writer.MarkNewSessionAsync();
                await writer.SaveLastMessageAsync(new ChatMessage("user", "second"));
            }

            using (var reader = CreateService())
            {
                int chatsRead = 0;

                await reader.ReadChatsAsync(null, null, chat =>
                {
                    chatsRead++;
                    return false;
                });

                Assert.That(chatsRead, Is.EqualTo(1), "the first chat is also the last one read");
            }
        }

        [Test]
        public async Task ReadChats_ReadsAtMostTheNewestSessions()
        {
            DateTime start = new DateTime(2019, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            string folder = Path.Combine(_root, SolutionHash.ComputeFolderName(SolutionDir), "201901");
            Directory.CreateDirectory(folder);

            for (int i = 0; i <= ChatLogConstants.MaxSessionsToRead; i++)
            {
                string sessionId = $"session-{i:D3}";
                string path = Path.Combine(folder, sessionId + ".jsonl");

                File.WriteAllText(path,
                    ChatLogSerializer.BuildSessionStartMarker(sessionId, start, SolutionPath, VsKey, "main")
                    + ChatLogSerializer.BuildMessageLine(new ChatMessage("user", "chat " + i), sessionId, start.AddMinutes(i)));

                File.SetLastWriteTimeUtc(path, start.AddMinutes(i));
            }

            var fileSystem = new CountingFileSystem();

            using (var reader = CreateService(fileSystem: fileSystem))
            {
                var chats = new List<ChatLog>();
                await reader.ReadChatsAsync(null, null, chat =>
                {
                    chats.Add(chat);
                    return true;
                });

                Assert.That(chats, Has.Count.EqualTo(ChatLogConstants.MaxSessionsToRead));
                Assert.That(chats.Select(chat => chat.SessionId), Does.Contain("session-100"), "the newest session is read");
                Assert.That(chats.Select(chat => chat.SessionId), Does.Not.Contain("session-000"), "the session past the limit is never opened");
                Assert.That(fileSystem.FirstLinesRead, Has.Count.EqualTo(ChatLogConstants.MaxSessionsToRead),
                    "the header of the session past the limit is never read");
            }
        }

        [Test]
        public async Task ReadChats_WithASkippedSession_LeavesItsFileUnopened()
        {
            DateTime start = new DateTime(2019, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            string folder = Path.Combine(_root, SolutionHash.ComputeFolderName(SolutionDir), "201901");
            Directory.CreateDirectory(folder);

            for (int i = 0; i <= 2; i++)
                WriteSessionFile(folder, $"session-{i:D3}", start.AddMinutes(i));

            var fileSystem = new CountingFileSystem();

            using (var reader = CreateService(fileSystem: fileSystem))
            {
                var chats = new List<ChatLog>();
                await reader.ReadChatsAsync(null, "session-002", chat =>
                {
                    chats.Add(chat);
                    return true;
                });

                Assert.That(chats.Select(chat => chat.SessionId), Is.EqualTo(new[] { "session-001", "session-000" }));
                Assert.That(fileSystem.FirstLinesRead.Select(Path.GetFileName),
                    Is.EqualTo(new[] { "session-001.jsonl", "session-000.jsonl" }),
                    "the file of the skipped session is never opened");
            }
        }

        [Test]
        public async Task ReadChats_WithTheNewestSessionSkipped_ReadsOneSessionFurther()
        {
            DateTime start = new DateTime(2019, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            string folder = Path.Combine(_root, SolutionHash.ComputeFolderName(SolutionDir), "201901");
            Directory.CreateDirectory(folder);

            for (int i = 0; i <= ChatLogConstants.MaxSessionsToRead; i++)
                WriteSessionFile(folder, $"session-{i:D3}", start.AddMinutes(i));

            using (var reader = CreateService())
            {
                var chats = new List<ChatLog>();
                await reader.ReadChatsAsync(null, "session-100", chat =>
                {
                    chats.Add(chat);
                    return true;
                });

                Assert.That(chats, Has.Count.EqualTo(ChatLogConstants.MaxSessionsToRead), "a skipped session costs no place in the limit");
                Assert.That(chats.Select(chat => chat.SessionId), Does.Not.Contain("session-100"));
                Assert.That(chats.Select(chat => chat.SessionId), Does.Contain("session-000"), "the next session takes the freed place");
            }
        }

        [Test]
        public void LoadSessionById_WithACanceledToken_IsCanceled()
        {
            using (var service = CreateService())
            using (var cancellation = new System.Threading.CancellationTokenSource())
            {
                cancellation.Cancel();

                Assert.CatchAsync<OperationCanceledException>(() => service.LoadSessionByIdAsync("any", false, cancellation.Token));
            }
        }

        [Test]
        public async Task SessionOfAnotherWindow_IsTaken_UntilThatWindowStartsANewOne()
        {
            using (var writer = CreateService())
            {
                await writer.SaveLastMessageAsync(new ChatMessage("user", "hello"));
                string sessionId = writer.CurrentSessionId.ToString();

                using (var other = CreateService())
                    Assert.That(other.IsSessionTaken(sessionId), Is.True, "a session open in one window cannot be written by another");

                await writer.MarkNewSessionAsync();

                using (var other = CreateService())
                    Assert.That(other.IsSessionTaken(sessionId), Is.False, "a closed session is free");
            }
        }

        [Test]
        public async Task ListSessions_KeepsOnlyTheRequestedSolution_NewestWriteFirst()
        {
            string olderId;
            string newerId;

            using (var first = CreateService())
            {
                await first.SaveLastMessageAsync(new ChatMessage("user", "older"));
                olderId = first.CurrentSessionId.ToString();
            }

            await Task.Delay(50);

            using (var second = CreateService())
            {
                await second.SaveLastMessageAsync(new ChatMessage("user", "newer"));
                newerId = second.CurrentSessionId.ToString();
            }

            using (var other = CreateService(OtherSolutionDir, OtherSolutionPath))
            {
                await other.SaveLastMessageAsync(new ChatMessage("user", "another solution"));
            }

            using (var service = CreateService())
            {
                var own = await service.ListSessionsAsync(service.CurrentSolutionKey);
                var all = await service.ListSessionsAsync(null);

                Assert.That(own.Select(session => session.SessionId), Is.EqualTo(new[] { newerId, olderId }));
                Assert.That(all, Has.Count.EqualTo(3), "a null key reads every solution folder");
            }
        }

        [Test]
        public async Task ReadSessions_CarriesTheHeaderOfEachFile()
        {
            using (var service = CreateService())
            {
                await service.SaveLastMessageAsync(new ChatMessage("user", "hello"));
                await service.SaveLastMessageAsync(new ChatMessage("assistant", "hi"));

                var logs = new List<ChatSessionLog>();
                await service.ReadSessionsAsync(null, log => logs.Add(log));

                Assert.That(logs, Has.Count.EqualTo(1));
                Assert.That(logs[0].Info.Solution, Is.EqualTo(SolutionPath));
                Assert.That(logs[0].Info.Vs, Is.EqualTo(VsKey));
                Assert.That(logs[0].Entries.Select(entry => entry.Message.Role), Is.EqualTo(new[] { "user", "assistant" }));
            }
        }

        [Test]
        public async Task ReadSessions_KeepsOnlyTheRequestedSolution()
        {
            using (var ownService = CreateService())
                await ownService.SaveLastMessageAsync(new ChatMessage("user", "own solution"));

            using (var other = CreateService(OtherSolutionDir, OtherSolutionPath))
                await other.SaveLastMessageAsync(new ChatMessage("user", "other solution"));

            using (var service = CreateService())
            {
                var own = new List<ChatSessionLog>();
                await service.ReadSessionsAsync(service.CurrentSolutionKey, log => own.Add(log));

                var all = new List<ChatSessionLog>();
                await service.ReadSessionsAsync(null, log => all.Add(log));

                Assert.That(own, Has.Count.EqualTo(1));
                Assert.That(own[0].Entries.Single().Message.Content, Is.EqualTo("own solution"));
                Assert.That(all, Has.Count.EqualTo(2), "a null key reads every solution folder");
            }
        }

        [Test]
        public async Task ReadSessions_HandsEverySessionToTheCallback_NewestWriteFirst()
        {
            DateTime start = new DateTime(2019, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            string folder = Path.Combine(_root, SolutionHash.ComputeFolderName(SolutionDir), "201901");
            Directory.CreateDirectory(folder);

            WriteSessionFile(folder, "older", start);
            WriteSessionFile(folder, "newer", start.AddMinutes(1));

            using (var service = CreateService())
            {
                var ids = new List<string>();
                var counts = new List<int>();

                await service.ReadSessionsAsync(null, log =>
                {
                    ids.Add(log.SessionId);
                    counts.Add(log.Entries.Count);
                });

                Assert.That(ids, Is.EqualTo(new[] { "newer", "older" }));
                Assert.That(counts, Is.EqualTo(new[] { 1, 1 }), "every session arrives with the messages of its file");
            }
        }

        [Test]
        public async Task ReadSessions_SkipsAFileWithoutAHeader()
        {
            DateTime start = new DateTime(2019, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            string folder = Path.Combine(_root, SolutionHash.ComputeFolderName(SolutionDir), "201901");
            Directory.CreateDirectory(folder);

            WriteSessionFile(folder, "broken", start, withHeader: false);
            WriteSessionFile(folder, "good", start.AddMinutes(1));

            using (var service = CreateService())
            {
                var ids = new List<string>();
                await service.ReadSessionsAsync(null, log => ids.Add(log.SessionId));

                Assert.That(ids, Is.EqualTo(new[] { "good" }), "a file without a session_start line is no session");
            }
        }

        [Test]
        public async Task ListSolutions_NamesEachFolderAfterItsNewestSession()
        {
            using (var own = CreateService())
                await own.SaveLastMessageAsync(new ChatMessage("user", "own solution"));

            await Task.Delay(50);

            using (var other = CreateService(OtherSolutionDir, OtherSolutionPath))
                await other.SaveLastMessageAsync(new ChatMessage("user", "other solution"));

            using (var withoutSolution = CreateService(solutionDirectory: null, solutionPath: null))
                await withoutSolution.SaveLastMessageAsync(new ChatMessage("user", "no solution"));

            using (var service = CreateService())
            {
                var solutions = await service.ListSolutionsAsync();

                Assert.That(solutions.Select(solution => solution.Name), Is.EqualTo(new[] { "BuildFixture", "LMLocal" }),
                    "by name, without the folder of the sessions started without a solution");
                Assert.That(solutions.First().Key, Is.EqualTo(SolutionHash.ComputeFolderName(OtherSolutionDir)));
                Assert.That(solutions.First().Path, Is.EqualTo(OtherSolutionPath));
                Assert.That(solutions.Last().Path, Is.EqualTo(SolutionPath));
            }
        }

        [Test]
        public void CurrentSolution_CarriesTheFolderKeyAndTheRecordedPath()
        {
            using (var service = CreateService())
            {
                Assert.That(service.CurrentSolution.Key, Is.EqualTo(service.CurrentSolutionKey));
                Assert.That(service.CurrentSolution.Name, Is.EqualTo("LMLocal"));
                Assert.That(service.CurrentSolution.Path, Is.EqualTo(SolutionPath));
            }

            using (var withoutSolution = CreateService(solutionDirectory: null, solutionPath: null))
            {
                Assert.That(withoutSolution.CurrentSolution, Is.Null, "no solution is open");
                Assert.That(withoutSolution.CurrentSolutionKey, Is.EqualTo("no-solution"));
            }
        }

        /// <summary>
        /// The solution the service sees: switched while the service runs, the way Visual Studio closes a solution or opens another one.
        /// </summary>
        private sealed class SolutionSwitch
        {
            public SolutionSwitch(string directory = SolutionDir, string path = SolutionPath)
            {
                Directory = directory;
                Path = path;
            }

            public string Directory { get; set; }

            public string Path { get; set; }
        }

        [Test]
        public void CurrentSolution_TakesFolderAndFileFromOneSnapshot()
        {
            _settings.Setup(s => s.Current).Returns(new AppSettings { EnableChatLogging = true });

            int calls = 0;
            var service = new ChatPersistenceService(
                _settings.Object,
                new DefaultFileSystem(),
                _root,
                FileLockManager.Shared,
                () =>
                {
                    calls++;
                    return calls == 1
                        ? WorkspaceInfo.Solution(@"C:\Work\One", @"C:\Work\One\One.sln")
                        : WorkspaceInfo.Folder(@"C:\Work\Two");
                });

            SolutionListing listing = service.CurrentSolution;

            Assert.That(listing, Is.Not.Null);
            Assert.That(listing.Path, Is.EqualTo(@"C:\Work\One\One.sln"), "the folder and the file belong to the same workspace");
            Assert.That(calls, Is.EqualTo(1), "the workspace is read once for the whole listing");
        }

        [TestCase(false)]
        [TestCase(true)]
        public async Task NewSession_WhenTheWorkspaceChangesOnEveryRead_TakesFolderAndSolutionFromOneSnapshot(bool startWithMessages)
        {
            int calls = 0;

            using (var service = new ChatPersistenceService(
                _settings.Object,
                new DefaultFileSystem(),
                _root,
                FileLockManager.Shared,
                () => calls++ % 2 == 0
                    ? WorkspaceInfo.Solution(SolutionDir, SolutionPath)
                    : WorkspaceInfo.Solution(OtherSolutionDir, OtherSolutionPath)))
            {
                var message = new ChatMessage("user", "hello");

                if (startWithMessages)
                    await service.StartSessionWithMessagesAsync(new[] { message });
                else
                    await service.SaveLastMessageAsync(message);

                string file = SessionFiles().Single();
                string folder = Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(file)));
                string expectedPath = folder == SolutionHash.ComputeFolderName(SolutionDir) ? SolutionPath : OtherSolutionPath;

                Assert.That((string)JObject.Parse(ReadSessionLines(file)[0])["solution"], Is.EqualTo(expectedPath));
            }
        }

        private ChatPersistenceService CreateServiceFor(SolutionSwitch solution, bool loggingEnabled = true, Func<string> vsKey = null, bool keepChat = false)
        {
            _settings.Setup(s => s.Current).Returns(new AppSettings
            {
                EnableChatLogging = loggingEnabled,
                KeepChatOnSolutionChange = keepChat
            });

            return new ChatPersistenceService(
                _settings.Object,
                new DefaultFileSystem(),
                _root,
                FileLockManager.Shared,
                () => WorkspaceOf(solution.Directory, solution.Path),
                vsKey);
        }

        /// <summary>
        /// Path of the session file the service is writing now.
        /// </summary>
        private string CurrentSessionFile(ChatPersistenceService service)
        {
            return SessionFiles().Single(file => Path.GetFileNameWithoutExtension(file) == service.CurrentSessionId.ToString());
        }

        private async Task WaitForSessionLinesAsync(int expectedLines)
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(10);

            while (true)
            {
                string[] files = SessionFiles();

                if (files.Length == 1 && ReadSessionLines(files[0]).Length == expectedLines)
                    return;

                if (DateTime.UtcNow > deadline)
                    Assert.Fail($"Expected one session file with {expectedLines} lines, found {files.Length} files");

                await Task.Delay(20);
            }
        }

        [Test]
        public async Task CurrentSessionSolutionKey_IsNullBeforeTheFirstMessage_AndKeepsTheSolutionOfTheStart()
        {
            var solution = new SolutionSwitch();

            using (var service = CreateServiceFor(solution))
            {
                Assert.That(service.CurrentSessionSolutionKey, Is.Null, "a session without messages has no solution yet");

                await service.SaveLastMessageAsync(new ChatMessage("user", "hello"));

                string key = SolutionHash.ComputeFolderName(SolutionDir);
                Assert.That(service.CurrentSessionSolutionKey, Is.EqualTo(key));

                solution.Directory = OtherSolutionDir;
                solution.Path = OtherSolutionPath;

                await service.SaveLastMessageAsync(new ChatMessage("assistant", "hi"));

                Assert.That(service.CurrentSessionSolutionKey, Is.EqualTo(key), "the session keeps the solution it started in");
                Assert.That(Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(SessionFiles().Single()))), Is.EqualTo(key));
            }
        }

        [Test]
        public async Task CurrentSessionSolutionKey_OfAContinuedSession_ComesFromItsFile()
        {
            string sessionId;

            using (var first = CreateService())
            {
                await first.SaveLastMessageAsync(new ChatMessage("user", "hello"));
                sessionId = first.CurrentSessionId.ToString();
            }

            using (var second = CreateService(OtherSolutionDir, OtherSolutionPath))
            {
                Assert.That(second.CurrentSessionSolutionKey, Is.Null);

                await second.LoadSessionByIdAsync(sessionId, continueSession: true);

                Assert.That(second.CurrentSessionSolutionKey, Is.EqualTo(SolutionHash.ComputeFolderName(SolutionDir)),
                    "a continued session belongs to the solution of its file");
            }
        }

        [Test]
        public async Task CurrentSessionSolutionKey_IsSetWithLoggingOff()
        {
            using (var service = CreateService(loggingEnabled: false))
            {
                await service.SaveLastMessageAsync(new ChatMessage("user", "hello"));

                Assert.That(service.CurrentSessionSolutionKey, Is.EqualTo(SolutionHash.ComputeFolderName(SolutionDir)));
                Assert.That(SessionFiles(), Is.Empty, "nothing is written while the chat log is off");
            }
        }

        [Test]
        public async Task SameChat_WithTheSolutionClosed_WritesTheNextSessionIntoTheFolderOfTheChat()
        {
            var solution = new SolutionSwitch();

            using (var service = CreateServiceFor(solution))
            {
                await service.SaveLastMessageAsync(new ChatMessage("user", "first"));

                solution.Directory = null;
                solution.Path = null;

                bool started = await service.StartSessionWithMessagesAsync(new List<ChatMessage> { new ChatMessage("user", "first") }, sameChat: true);

                Assert.That(started, Is.True);

                string newFile = CurrentSessionFile(service);

                Assert.That(Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(newFile))),
                    Is.EqualTo(SolutionHash.ComputeFolderName(SolutionDir)), "the chat stays in the folder of its solution");
                Assert.That(JObject.Parse(ReadSessionLines(newFile)[0]).Value<string>("solution"), Is.EqualTo(SolutionPath),
                    "the new session records the solution it continues");
            }
        }

        [Test]
        public async Task SameChat_WithAnotherSolutionOpen_WritesTheNextSessionIntoTheFolderOfTheChat()
        {
            var solution = new SolutionSwitch();

            using (var service = CreateServiceFor(solution))
            {
                await service.SaveLastMessageAsync(new ChatMessage("user", "first"));

                solution.Directory = OtherSolutionDir;
                solution.Path = OtherSolutionPath;

                await service.StartSessionWithMessagesAsync(new List<ChatMessage> { new ChatMessage("user", "first") }, sameChat: true);

                string newFile = CurrentSessionFile(service);

                Assert.That(Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(newFile))),
                    Is.EqualTo(SolutionHash.ComputeFolderName(SolutionDir)), "the chat does not move into the solution that is open now");
                Assert.That(JObject.Parse(ReadSessionLines(newFile)[0]).Value<string>("solution"), Is.EqualTo(SolutionPath));
            }
        }

        [Test]
        public async Task SameChat_OfAChatStartedWithoutASolution_StaysWithoutASolution()
        {
            var solution = new SolutionSwitch(null, null);

            using (var service = CreateServiceFor(solution))
            {
                await service.SaveLastMessageAsync(new ChatMessage("user", "first"));

                Assert.That(service.CurrentSessionSolutionKey, Is.EqualTo(ChatLogConstants.NoSolutionKey));

                solution.Directory = SolutionDir;
                solution.Path = SolutionPath;

                await service.StartSessionWithMessagesAsync(new List<ChatMessage> { new ChatMessage("user", "first") }, sameChat: true);

                string newFile = CurrentSessionFile(service);

                Assert.That(Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(newFile))),
                    Is.EqualTo(ChatLogConstants.NoSolutionKey), "a chat without a solution stays in its folder");
                Assert.That(service.CurrentSessionSolutionKey, Is.EqualTo(ChatLogConstants.NoSolutionKey));
            }
        }

        [Test]
        public async Task SameChat_WithNoMessagesLeft_KeepsTheSolutionForTheNextMessage()
        {
            var solution = new SolutionSwitch();

            using (var service = CreateServiceFor(solution))
            {
                await service.SaveLastMessageAsync(new ChatMessage("user", "first"));

                solution.Directory = null;
                solution.Path = null;

                await service.StartSessionWithMessagesAsync(new List<ChatMessage>(), sameChat: true);
                await service.SaveLastMessageAsync(new ChatMessage("user", "edited"));

                string newFile = CurrentSessionFile(service);

                Assert.That(Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(newFile))),
                    Is.EqualTo(SolutionHash.ComputeFolderName(SolutionDir)), "the edited prompt stays in the folder of its solution");
                Assert.That(JObject.Parse(ReadSessionLines(newFile)[0]).Value<string>("solution"), Is.EqualTo(SolutionPath));
            }
        }

        [Test]
        public async Task AnotherChat_WithNoMessages_ForgetsTheSolution()
        {
            using (var service = CreateService())
            {
                await service.SaveLastMessageAsync(new ChatMessage("user", "first"));
                await service.StartSessionWithMessagesAsync(new List<ChatMessage>(), sameChat: false);

                Assert.That(service.CurrentSessionSolutionKey, Is.Null, "a new empty chat belongs to no solution yet");
            }
        }

        [Test]
        public async Task AnotherChat_GoesIntoTheFolderOfTheOpenSolution()
        {
            var solution = new SolutionSwitch();

            using (var service = CreateServiceFor(solution))
            {
                await service.SaveLastMessageAsync(new ChatMessage("user", "first"));

                solution.Directory = OtherSolutionDir;
                solution.Path = OtherSolutionPath;

                await service.StartSessionWithMessagesAsync(new List<ChatMessage> { new ChatMessage("user", "loaded") }, sameChat: false);

                string newFile = CurrentSessionFile(service);

                Assert.That(Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(newFile))),
                    Is.EqualTo(SolutionHash.ComputeFolderName(OtherSolutionDir)), "a loaded chat belongs to the open solution");
                Assert.That(JObject.Parse(ReadSessionLines(newFile)[0]).Value<string>("solution"), Is.EqualTo(OtherSolutionPath));
            }
        }

        [Test]
        public async Task ChatOfA_CompactedAfterAClosed_IsReplacedWhenBOpens()
        {
            var solution = new SolutionSwitch();

            using (var service = CreateServiceFor(solution))
            {
                var history = new ChatHistoryManager(_settings.Object, service, new ProviderPolicy());
                history.AddUserMessage("first");

                solution.Directory = null;
                solution.Path = null;

                Assert.That(await history.ReplaceHistoryAndPersistAsync("summary", null, expectedSize: 1, summaryModelId: "m"), Is.True);

                solution.Directory = OtherSolutionDir;
                solution.Path = OtherSolutionPath;

                Assert.That(history.KeepsChatInOpenSolution(), Is.False, "the summary of A does not move into B");
                Assert.That(history.BelongsToAnotherSolution(), Is.True);
            }
        }

        [Test]
        public async Task ChatOfA_WithItsOnlyPromptEditedAfterAClosed_IsReplacedWhenBOpens()
        {
            var solution = new SolutionSwitch();

            using (var service = CreateServiceFor(solution))
            {
                var history = new ChatHistoryManager(_settings.Object, service, new ProviderPolicy());
                history.AddUserMessage("first");

                solution.Directory = null;
                solution.Path = null;

                Assert.That((await history.TruncateLastExchangeAsync(false)).Outcome, Is.EqualTo(TruncateLastExchangeOutcome.Replaced));
                history.AddUserMessage("edited");

                solution.Directory = OtherSolutionDir;
                solution.Path = OtherSolutionPath;

                Assert.That(history.KeepsChatInOpenSolution(), Is.False, "the edited chat of A does not move into B");
                Assert.That(history.BelongsToAnotherSolution(), Is.True);
            }
        }

        [Test]
        public async Task MessagesWhileChatLoggingIsOff_AreWrittenAsAWholeChat_WhenItIsTurnedOn()
        {
            using (var service = CreateService(loggingEnabled: false))
            {
                await service.SaveLastMessageAsync(new ChatMessage("user", "first"));

                Assert.That(service.IsSessionUnsaved, Is.False, "nothing is unsaved while chat logging is off");
                Assert.That(SessionFiles(), Is.Empty);

                _settings.Setup(s => s.Current).Returns(new AppSettings { EnableChatLogging = true });

                Assert.That(service.IsSessionUnsaved, Is.True, "the message on screen is not on disk");

                await service.SaveLastMessageAsync(new ChatMessage("assistant", "answer"));

                Assert.That(SessionFiles(), Is.Empty, "a single message is not written without the beginning of the chat");

                var messages = new List<ChatMessage>
                {
                    new ChatMessage("user", "first"),
                    new ChatMessage("assistant", "answer")
                };

                Assert.That(await service.StartSessionWithMessagesAsync(messages, sameChat: true), Is.True);
                Assert.That(service.IsSessionUnsaved, Is.False);
                Assert.That(ReadSessionLines(CurrentSessionFile(service)), Has.Length.EqualTo(3), "the whole chat is written");
            }
        }

        [Test]
        public async Task ChatLoggingTurnedOffAndOnAgain_MidChat_LeavesTheSessionUnsavedUntilTheWholeChatIsWritten()
        {
            using (var service = CreateService())
            {
                await service.SaveLastMessageAsync(new ChatMessage("user", "first"));

                _settings.Setup(s => s.Current).Returns(new AppSettings { EnableChatLogging = false });
                await service.SaveLastMessageAsync(new ChatMessage("assistant", "answer"));

                _settings.Setup(s => s.Current).Returns(new AppSettings { EnableChatLogging = true });

                Assert.That(service.IsSessionUnsaved, Is.True);

                await service.SaveLastMessageAsync(new ChatMessage("user", "second"));

                Assert.That(ReadSessionLines(SessionFiles().Single()), Has.Length.EqualTo(2),
                    "the message written while logging was off is not skipped");

                var messages = new List<ChatMessage>
                {
                    new ChatMessage("user", "first"),
                    new ChatMessage("assistant", "answer"),
                    new ChatMessage("user", "second")
                };

                Assert.That(await service.StartSessionWithMessagesAsync(messages, sameChat: true), Is.True);
                Assert.That(service.IsSessionUnsaved, Is.False);
                Assert.That(ReadSessionLines(CurrentSessionFile(service)), Has.Length.EqualTo(4), "the whole chat is written");
            }
        }

        [Test]
        public async Task KeptChatOfA_StaysInTheFolderOfA_AcrossAAndB()
        {
            var solution = new SolutionSwitch();

            using (var service = CreateServiceFor(solution, keepChat: true))
            {
                var history = new ChatHistoryManager(_settings.Object, service, new ProviderPolicy());
                string keyA = SolutionHash.ComputeFolderName(SolutionDir);

                history.AddUserMessage("in A");
                await WaitForSessionLinesAsync(2);

                solution.Directory = OtherSolutionDir;
                solution.Path = OtherSolutionPath;

                Assert.That(history.KeepsChatInOpenSolution(), Is.True, "the kept chat continues in B");
                Assert.That(history.BelongsToAnotherSolution(), Is.False);

                history.AddUserMessage("in B");
                await WaitForSessionLinesAsync(3);

                solution.Directory = SolutionDir;
                solution.Path = SolutionPath;

                Assert.That(history.KeepsChatInOpenSolution(), Is.True, "the chat comes back to A as it is");

                history.AddUserMessage("back in A");
                await WaitForSessionLinesAsync(4);

                string file = SessionFiles().Single();

                Assert.That(Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(file))), Is.EqualTo(keyA),
                    "the one session stays in the folder of the solution it was started in");
                Assert.That(JObject.Parse(ReadSessionLines(file)[0]).Value<string>("solution"), Is.EqualTo(SolutionPath));
                Assert.That(Directory.Exists(Path.Combine(_root, SolutionHash.ComputeFolderName(OtherSolutionDir))), Is.False,
                    "nothing is written into the folder of B");
            }
        }

        [Test]
        public async Task ChatWithLoggingOff_StaysWhenBOpens_AndIsWrittenWithItsWholeChat_WhenLoggingIsTurnedOn()
        {
            var solution = new SolutionSwitch();

            using (var service = CreateServiceFor(solution, loggingEnabled: false))
            {
                var history = new ChatHistoryManager(_settings.Object, service, new ProviderPolicy());

                history.AddUserMessage("in A");

                solution.Directory = OtherSolutionDir;
                solution.Path = OtherSolutionPath;

                history.AddUserMessage("in B");

                Assert.That(history.KeepsChatInOpenSolution(), Is.True, "without saved history the chat stays when B opens");
                Assert.That(history.BelongsToAnotherSolution(), Is.False);

                _settings.Setup(s => s.Current).Returns(new AppSettings { EnableChatLogging = true });

                Assert.That(history.KeepsChatInOpenSolution(), Is.True, "a chat that is not on disk is not refused after logging is turned on");
                Assert.That(history.BelongsToAnotherSolution(), Is.False);

                await history.EnsureSessionSavedAsync();

                string file = SessionFiles().Single();
                string keyB = SolutionHash.ComputeFolderName(OtherSolutionDir);

                Assert.That(Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(file))), Is.EqualTo(keyB),
                    "the whole chat is written into the folder of the solution open now");
                Assert.That(JObject.Parse(ReadSessionLines(file)[0]).Value<string>("solution"), Is.EqualTo(OtherSolutionPath));
                Assert.That(ReadSessionLines(file), Has.Length.EqualTo(3), "the whole chat is written");
                Assert.That(history.BelongsToAnotherSolution(), Is.False, "the next request is not refused");
                Assert.That(Directory.Exists(Path.Combine(_root, SolutionHash.ComputeFolderName(SolutionDir))), Is.False,
                    "nothing is written into the folder of A");
            }
        }

        [Test]
        public async Task ChatWithLoggingOff_AskedAgainInB_AfterLoggingIsTurnedOn_BelongsToB()
        {
            var solution = new SolutionSwitch();

            using (var service = CreateServiceFor(solution, loggingEnabled: false))
            {
                var history = new ChatHistoryManager(_settings.Object, service, new ProviderPolicy());

                history.AddUserMessage("in A");
                history.AddAssistantMessage("answer");

                solution.Directory = OtherSolutionDir;
                solution.Path = OtherSolutionPath;
                _settings.Setup(s => s.Current).Returns(new AppSettings { EnableChatLogging = true });

                Assert.That((await history.TruncateLastExchangeAsync(keepUserMessage: true, expectedPrompt: "in A")).Outcome,
                    Is.EqualTo(TruncateLastExchangeOutcome.Replaced));
                await history.EnsureSessionSavedAsync();

                string file = SessionFiles().Single();

                Assert.That(Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(file))),
                    Is.EqualTo(SolutionHash.ComputeFolderName(OtherSolutionDir)), "a chat that was never on disk goes into the open solution");
                Assert.That(JObject.Parse(ReadSessionLines(file)[0]).Value<string>("solution"), Is.EqualTo(OtherSolutionPath));
                Assert.That(history.BelongsToAnotherSolution(), Is.False, "the next request is not refused");
            }
        }

        [Test]
        public async Task FirstMessageAfterAClear_KeepsItsSolution_WhenTheClearWaitsForAWrite()
        {
            using (var entered = new ManualResetEventSlim())
            using (var gate = new ManualResetEventSlim())
            {
                string HeldVsKey()
                {
                    entered.Set();
                    gate.Wait(TimeSpan.FromSeconds(10));
                    return VsKey;
                }

                using (var service = CreateServiceFor(new SolutionSwitch(), vsKey: HeldVsKey))
                {
                    Task first = Task.Run(() => service.SaveLastMessageAsync(new ChatMessage("user", "first")));
                    Assert.That(entered.Wait(TimeSpan.FromSeconds(10)), Is.True, "the first write is running");

                    Task clear = service.MarkNewSessionAsync();
                    Task second = service.SaveLastMessageAsync(new ChatMessage("user", "second"));

                    gate.Set();
                    await Task.WhenAll(first, clear, second);

                    Assert.That(service.CurrentSessionSolutionKey, Is.EqualTo(SolutionHash.ComputeFolderName(SolutionDir)),
                        "the clear must not forget the solution of the message that follows it");
                    Assert.That(SessionFiles(), Has.Length.EqualTo(2));
                }
            }
        }

        [Test]
        public async Task Copy_IsNotWritten_WhenAnotherSolutionOpensWhileItWaitsForAWrite()
        {
            var solution = new SolutionSwitch();

            using (var entered = new ManualResetEventSlim())
            using (var gate = new ManualResetEventSlim())
            {
                string HeldVsKey()
                {
                    entered.Set();
                    gate.Wait(TimeSpan.FromSeconds(10));
                    return VsKey;
                }

                using (var service = CreateServiceFor(solution, vsKey: HeldVsKey))
                {
                    Task write = Task.Run(() => service.SaveLastMessageAsync(new ChatMessage("user", "first")));
                    Assert.That(entered.Wait(TimeSpan.FromSeconds(10)), Is.True, "the first write is running");

                    Guid? sessionId = service.CurrentSessionId;
                    Task<bool> copy = service.TryStartCopyAsync(
                        new List<ChatMessage> { new ChatMessage("user", "copied") }, SolutionHash.ComputeFolderName(SolutionDir));

                    solution.Directory = OtherSolutionDir;
                    solution.Path = OtherSolutionPath;
                    gate.Set();
                    await write;

                    Assert.That(await copy, Is.False);
                    Assert.That(service.CurrentSessionId, Is.EqualTo(sessionId), "the current session stays as it is");
                    Assert.That(SessionFiles(), Has.Length.EqualTo(1), "nothing is written into the folder of the other solution");
                }
            }
        }

        [Test]
        public async Task Copy_IsWrittenIntoTheFolderOfItsSolution()
        {
            using (var service = CreateService())
            {
                string key = SolutionHash.ComputeFolderName(SolutionDir);

                Assert.That(await service.TryStartCopyAsync(new List<ChatMessage> { new ChatMessage("user", "copied") }, key), Is.True);

                string file = SessionFiles().Single();

                Assert.That(Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(file))), Is.EqualTo(key));
                Assert.That(JObject.Parse(ReadSessionLines(file)[0]).Value<string>("solution"), Is.EqualTo(SolutionPath));
                Assert.That(ReadSessionLines(file), Has.Length.EqualTo(2));
            }
        }

        [Test]
        public async Task Copy_WithLoggingOff_StillBelongsToItsSolution()
        {
            using (var service = CreateService(loggingEnabled: false))
            {
                string key = SolutionHash.ComputeFolderName(SolutionDir);

                Assert.That(await service.TryStartCopyAsync(new List<ChatMessage> { new ChatMessage("user", "copied") }, key), Is.True,
                    "false means only that the solution changed");
                Assert.That(service.CurrentSessionSolutionKey, Is.EqualTo(key));
            }
        }

        [Test]
        public async Task StartSession_WhenTheFirstWriteFails_StaysUnsaved_UntilTheWholeChatIsWritten()
        {
            FileStream locked = null;

            // Called between opening the file and the first write: a locked range fails that write the way a disk error does.
            string LockTheFile()
            {
                if (locked == null)
                {
                    locked = new FileStream(SessionFiles().Single(), FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                    locked.Lock(0, 1024 * 1024);
                }

                return VsKey;
            }

            var messages = new List<ChatMessage>
            {
                new ChatMessage("user", "first"),
                new ChatMessage("assistant", "answer")
            };

            try
            {
                using (var service = CreateServiceFor(new SolutionSwitch(), vsKey: LockTheFile))
                {
                    Assert.That(await service.StartSessionWithMessagesAsync(messages), Is.False);
                    Assert.That(service.IsSessionUnsaved, Is.True);

                    string failedFile = SessionFiles().Single();

                    locked.Unlock(0, 1024 * 1024);
                    await service.SaveLastMessageAsync(new ChatMessage("user", "second"));

                    Assert.That(ReadSessionLines(failedFile), Is.Empty, "no message is written without the beginning of the chat");

                    Assert.That(await service.StartSessionWithMessagesAsync(messages, sameChat: true), Is.True);
                    Assert.That(service.IsSessionUnsaved, Is.False);
                    Assert.That(ReadSessionLines(CurrentSessionFile(service)), Has.Length.EqualTo(3), "the whole chat is written");
                }
            }
            finally
            {
                locked?.Dispose();
            }
        }

        [Test]
        public async Task ChatThatCannotBeWritten_StaysWhenBOpens_AndIsWrittenAsAWhole_BeforeTheNextRequest()
        {
            var solution = new SolutionSwitch();
            string blockedFolder = Path.Combine(_root, SolutionHash.ComputeFolderName(SolutionDir));

            File.WriteAllText(blockedFolder, "a file where the folder of A should be");

            using (var service = CreateServiceFor(solution))
            {
                var history = new ChatHistoryManager(_settings.Object, service, new ProviderPolicy());

                history.AddUserMessage("in A");
                history.AddAssistantMessage("answer");

                Assert.That(service.IsSessionUnsaved, Is.True);
                Assert.That(SessionFiles(), Is.Empty);

                solution.Directory = OtherSolutionDir;
                solution.Path = OtherSolutionPath;

                Assert.That(history.KeepsChatInOpenSolution(), Is.True, "a chat that is not on disk is not replaced");
                Assert.That(history.BelongsToAnotherSolution(), Is.False);

                await history.EnsureSessionSavedAsync();

                string file = SessionFiles().Single();

                Assert.That(Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(file))),
                    Is.EqualTo(SolutionHash.ComputeFolderName(OtherSolutionDir)));
                Assert.That(ReadSessionLines(file), Has.Length.EqualTo(3), "the whole chat is written");
                Assert.That(service.IsSessionUnsaved, Is.False);
            }
        }

        [Test]
        public async Task SaveLastMessage_WhenAWriteFailsMidChat_LeavesTheSessionUnsavedUntilTheWholeChatIsWritten()
        {
            using (var service = CreateService())
            {
                await service.SaveLastMessageAsync(new ChatMessage("user", "first"));

                string firstFile = SessionFiles().Single();

                using (var locked = new FileStream(firstFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    locked.Lock(0, 1024 * 1024);
                    await service.SaveLastMessageAsync(new ChatMessage("assistant", "answer"));
                    locked.Unlock(0, 1024 * 1024);
                }

                Assert.That(service.IsSessionUnsaved, Is.True);

                await service.SaveLastMessageAsync(new ChatMessage("user", "second"));

                Assert.That(ReadSessionLines(firstFile), Has.Length.EqualTo(2), "nothing is written after the missing message");

                var messages = new List<ChatMessage>
                {
                    new ChatMessage("user", "first"),
                    new ChatMessage("assistant", "answer"),
                    new ChatMessage("user", "second")
                };

                Assert.That(await service.StartSessionWithMessagesAsync(messages), Is.True);
                Assert.That(service.IsSessionUnsaved, Is.False);
                Assert.That(ReadSessionLines(CurrentSessionFile(service)), Has.Length.EqualTo(4), "the whole chat is written");
            }
        }

        [TestCase(SolutionDir, SolutionPath)]
        [TestCase(null, null)]
        public async Task ContinuedSession_KeepsTheSolutionOfItsHeader_WhenAnotherSolutionIsOpen(string directory, string path)
        {
            var messages = new List<ChatMessage>
            {
                new ChatMessage("user", "hello"),
                new ChatMessage("assistant", "hi")
            };

            string sessionId;
            string key;

            using (var first = CreateService(directory, path))
            {
                await first.StartSessionWithMessagesAsync(messages);
                sessionId = first.CurrentSessionId.ToString();
                key = first.CurrentSolutionKey;
            }

            using (var second = CreateService(OtherSolutionDir, OtherSolutionPath))
            {
                Assert.That(await second.LoadSessionByIdAsync(sessionId, continueSession: true), Has.Count.EqualTo(2));
                Assert.That(await second.StartSessionWithMessagesAsync(messages, sameChat: true), Is.True);

                string file = CurrentSessionFile(second);

                Assert.That(Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(file))), Is.EqualTo(key));
                Assert.That(JObject.Parse(ReadSessionLines(file)[0]).Value<string>("solution"), Is.EqualTo(path),
                    "the folder of the chat is not named after the solution open now");
            }
        }

        [TestCase(true)]
        [TestCase(false)]
        public async Task SessionThatCannotBeReadToItsEnd_GivesNoMessages(bool continueSession)
        {
            string sessionId;

            using (var first = CreateService())
            {
                await first.StartSessionWithMessagesAsync(new List<ChatMessage>
                {
                    new ChatMessage("user", "hello"),
                    new ChatMessage("assistant", "hi")
                });
                sessionId = first.CurrentSessionId.ToString();
            }

            var fileSystem = new CountingFileSystem { FailReadAfterLine = 2 };

            using (var second = CreateService(fileSystem: fileSystem))
            {
                Assert.That(await second.LoadSessionByIdAsync(sessionId, continueSession), Is.Empty, "a part of a chat is not taken for the whole");
                Assert.That(second.CurrentSessionId.ToString(), Is.Not.EqualTo(sessionId));
                Assert.That(second.CurrentSessionSolutionKey, Is.Null);

                fileSystem.FailReadAfterLine = null;

                Assert.That(await second.LoadSessionByIdAsync(sessionId, continueSession), Has.Count.EqualTo(2), "the file itself is not changed");
            }
        }

        [Test]
        public async Task SessionOfAClosedSolution_IsStillTaken_WhileTheChatIsOnScreen()
        {
            var solution = new SolutionSwitch();

            using (var service = CreateServiceFor(solution))
            {
                await service.SaveLastMessageAsync(new ChatMessage("user", "hello"));
                string sessionId = service.CurrentSessionId.ToString();

                solution.Directory = null;
                solution.Path = null;

                using (var other = CreateService())
                    Assert.That(other.IsSessionTaken(sessionId), Is.True, "the chat on screen still holds the file of its session");
            }
        }

        [Test]
        public async Task StartSession_WhenTheFileCannotBeOpened_KeepsTheOldFileAndWritesNothing()
        {
            var solution = new SolutionSwitch();

            using (var service = CreateServiceFor(solution))
            {
                await service.SaveLastMessageAsync(new ChatMessage("user", "first"));

                string oldSessionId = service.CurrentSessionId.ToString();
                string oldFile = SessionFiles().Single();

                solution.Directory = null;
                solution.Path = null;

                string blockedFolder = Path.Combine(_root, ChatLogConstants.NoSolutionKey);
                File.WriteAllText(blockedFolder, "a file where the folder of the chats without a solution should be");

                var messages = new List<ChatMessage>
                {
                    new ChatMessage("user", "second"),
                    new ChatMessage("assistant", "answer")
                };

                bool started = await service.StartSessionWithMessagesAsync(messages);

                Assert.That(started, Is.False);
                Assert.That(service.IsSessionUnsaved, Is.True);
                Assert.That(service.CurrentSessionId.ToString(), Is.Not.EqualTo(oldSessionId), "the session gets a new id");
                Assert.That(ReadSessionLines(oldFile), Has.Length.EqualTo(2), "the old file is not touched");

                await service.SaveLastMessageAsync(new ChatMessage("user", "third"));

                Assert.That(ReadSessionLines(oldFile), Has.Length.EqualTo(2), "no message goes into the old file");

                File.Delete(blockedFolder);

                bool restarted = await service.StartSessionWithMessagesAsync(messages);

                Assert.That(restarted, Is.True);
                Assert.That(service.IsSessionUnsaved, Is.False);
                Assert.That(ReadSessionLines(oldFile), Has.Length.EqualTo(2), "the old conversation is still its own");
                Assert.That(ReadSessionLines(CurrentSessionFile(service)), Has.Length.EqualTo(3), "the whole chat is written into the new file");
            }
        }

        [Test]
        public async Task HourlyLogsOfAnEarlierVersion_AreNotReadAndNotTouched()
        {
            string hourly = Path.Combine(_root, "20261120_08_log.jsonl");
            File.WriteAllLines(hourly, new[]
            {
                "{\"type\":\"message\",\"session_id\":\"11111111-1111-1111-1111-111111111111\",\"timestamp\":\"2026-11-20T08:10:00Z\",\"role\":\"user\",\"content\":\"old question\"}"
            });

            using (var service = CreateService())
            {
                await service.SaveLastMessageAsync(new ChatMessage("user", "new question"));

                var sessions = await service.ListSessionsAsync(null);

                Assert.That(File.Exists(hourly), Is.True, "an old hourly log stays until the user imports it");
                Assert.That(sessions.Select(session => session.SessionId), Has.No.Member("11111111-1111-1111-1111-111111111111"));
            }
        }

        [Test]
        public void HasEarlierVersionLogs_IsTrueOnlyWhileHourlyLogsWait()
        {
            using (var service = CreateService())
            {
                Assert.That(service.HasEarlierVersionLogs(), Is.False);

                File.WriteAllLines(Path.Combine(_root, "20261120_08_log.jsonl"), new[] { "{}" });

                Assert.That(service.HasEarlierVersionLogs(), Is.True);
            }
        }

        [Test]
        public async Task ImportEarlierVersionLogs_MakesTheOldSessionsVisible()
        {
            File.WriteAllLines(Path.Combine(_root, "20261120_08_log.jsonl"), new[]
            {
                "{\"type\":\"message\",\"session_id\":\"11111111-1111-1111-1111-111111111111\",\"timestamp\":\"2026-11-20T08:10:00Z\",\"role\":\"user\",\"content\":\"old question\",\"solution_dir\":\"D:\\\\Work\\\\lmlocal\",\"solution_file\":\"D:\\\\Work\\\\lmlocal\\\\LMLocal.sln\"}"
            });

            using (var service = CreateService())
            {
                ChatHistoryImportResult result = await service.ImportEarlierVersionLogsAsync();

                Assert.That(result.Imported, Is.EqualTo(1));
                Assert.That(result.Error, Is.Null);

                var sessions = await service.ListSessionsAsync(null);

                Assert.That(sessions.Select(session => session.SessionId), Has.Member("11111111-1111-1111-1111-111111111111"));
                Assert.That(service.HasEarlierVersionLogs(), Is.False, "the hourly log is parked after the import");
            }
        }

        [Test]
        public async Task SubAgentService_KeepsTheHourlyFileLayout()
        {
            using (var service = new ChatPersistenceService(
                _settings.Object,
                new DefaultFileSystem(),
                _root,
                FileLockManager.Shared,
                hourlyLayout: true))
            {
                await service.SaveLastMessageAsync(new ChatMessage("user", "subagent log"));

                string path = SessionFiles().Single();

                Assert.That(Path.GetDirectoryName(path), Is.EqualTo(_root), "the subagent logs stay in the root of their folder");
                Assert.That(Path.GetFileName(path), Does.Match(@"^\d{8}_\d{2}_log\.jsonl$"));
            }
        }

        /// <summary>
        /// Writes a session file of the given age: the header line, then one user message; without the header the file starts with a message.
        /// </summary>
        private string WriteSessionFile(string folder, string sessionId, DateTime written, bool withHeader = true)
        {
            string path = Path.Combine(folder, sessionId + ".jsonl");
            string content = ChatLogSerializer.BuildMessageLine(new ChatMessage("user", "chat " + sessionId), sessionId, written);

            if (withHeader)
                content = ChatLogSerializer.BuildSessionStartMarker(sessionId, written, SolutionPath, VsKey, "main") + content;

            File.WriteAllText(path, content);
            File.SetLastWriteTimeUtc(path, written);

            return path;
        }

        [Test]
        public async Task ListSessions_OrdersByWriteTimeThenFileName_WithoutReadingTheFiles()
        {
            DateTime start = new DateTime(2019, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            string folder = Path.Combine(_root, SolutionHash.ComputeFolderName(SolutionDir), "201901");
            Directory.CreateDirectory(folder);

            string oldest = WriteSessionFile(folder, "aaaa", start);
            WriteSessionFile(folder, "bbbb", start.AddMinutes(1));
            WriteSessionFile(folder, "cccc", start);

            var fileSystem = new CountingFileSystem();

            using (var service = CreateService(fileSystem: fileSystem))
            {
                var sessions = await service.ListSessionsAsync(null);

                Assert.That(sessions.Select(session => session.SessionId), Is.EqualTo(new[] { "bbbb", "cccc", "aaaa" }),
                    "newest write first, then by file name");
                Assert.That(sessions.Last().FilePath, Is.EqualTo(oldest));
                Assert.That(sessions.First().Solution, Is.Null, "the header is filled only by the read of the file");
                Assert.That(fileSystem.FirstLinesRead, Is.Empty, "the listing opens no file");
            }
        }

        [Test]
        public async Task ReadSessionHeader_FillsTheHeaderOfTheFile()
        {
            using (var service = CreateService())
            {
                await service.SaveLastMessageAsync(new ChatMessage("user", "hello"));

                var session = (await service.ListSessionsAsync(service.CurrentSolutionKey)).Single();

                Assert.That(session.Solution, Is.Null);

                bool read = await service.ReadSessionHeaderAsync(session);

                Assert.That(read, Is.True);
                Assert.That(session.Solution, Is.EqualTo(SolutionPath));
                Assert.That(session.Vs, Is.EqualTo(VsKey));
                Assert.That(session.TabId, Is.EqualTo("main"));
                Assert.That(session.Created, Is.Not.EqualTo(DateTime.MinValue), "the time of the session_start line");
            }
        }

        [Test]
        public async Task ReadSessionHeader_IsFalseWhenTheFileDoesNotStartASession()
        {
            string folder = Path.Combine(_root, SolutionHash.ComputeFolderName(SolutionDir), "201901");
            Directory.CreateDirectory(folder);
            WriteSessionFile(folder, "broken", new DateTime(2019, 1, 1, 0, 0, 0, DateTimeKind.Utc), withHeader: false);

            using (var service = CreateService())
            {
                var session = (await service.ListSessionsAsync(null)).Single();

                Assert.That(await service.ReadSessionHeaderAsync(session), Is.False, "a file without a session_start line is no session");
                Assert.That(session.Solution, Is.Null);
            }
        }

        [Test]
        public async Task ReadChats_SkipsAnUnreadableHeader_AndTakesTheNextSessionInstead()
        {
            DateTime start = new DateTime(2019, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            string folder = Path.Combine(_root, SolutionHash.ComputeFolderName(SolutionDir), "201901");
            Directory.CreateDirectory(folder);

            for (int i = 0; i <= ChatLogConstants.MaxSessionsToRead + 1; i++)
                WriteSessionFile(folder, $"session-{i:D3}", start.AddMinutes(i), withHeader: i != ChatLogConstants.MaxSessionsToRead + 1);

            var fileSystem = new CountingFileSystem();

            using (var reader = CreateService(fileSystem: fileSystem))
            {
                var chats = new List<ChatLog>();
                await reader.ReadChatsAsync(null, null, chat =>
                {
                    chats.Add(chat);
                    return true;
                });

                Assert.That(chats, Has.Count.EqualTo(ChatLogConstants.MaxSessionsToRead), "a file without a header costs no chat");
                Assert.That(chats.Select(chat => chat.SessionId), Does.Not.Contain($"session-{ChatLogConstants.MaxSessionsToRead + 1:D3}"));
                Assert.That(chats.Select(chat => chat.SessionId), Does.Contain("session-001"),
                    "the walk goes one session further than the limit");
                Assert.That(fileSystem.FirstLinesRead, Has.Count.EqualTo(ChatLogConstants.MaxSessionsToRead + 1),
                    "the header of the passed over file is read, and the oldest session is still never opened");
            }
        }

        [Test]
        public async Task ReadSessions_ReadsTheHeaderOfOnlyTheNewestSessions()
        {
            DateTime start = new DateTime(2019, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            string folder = Path.Combine(_root, SolutionHash.ComputeFolderName(SolutionDir), "201901");
            Directory.CreateDirectory(folder);

            for (int i = 0; i <= ChatLogConstants.DefaultSessionListLimit; i++)
                WriteSessionFile(folder, $"session-{i:D4}", start.AddMinutes(i));

            var fileSystem = new CountingFileSystem();

            using (var reader = CreateService(fileSystem: fileSystem))
            {
                var logs = new List<ChatSessionLog>();
                await reader.ReadSessionsAsync(null, log => logs.Add(log));

                Assert.That(logs, Has.Count.EqualTo(ChatLogConstants.DefaultSessionListLimit));
                Assert.That(fileSystem.FirstLinesRead, Has.Count.EqualTo(ChatLogConstants.DefaultSessionListLimit),
                    "the file past the limit is never opened");
                Assert.That(logs.Select(log => log.SessionId), Does.Not.Contain("session-0000"));
                Assert.That(logs.First().Info.Solution, Is.EqualTo(SolutionPath), "the header of a reached session is read");
            }
        }

        [Test]
        public async Task TakenAndLoad_UseThePathOfTheListing_WithoutSearchingTheFolders()
        {
            using (var first = CreateService())
                await first.SaveLastMessageAsync(new ChatMessage("user", "hello"));

            var fileSystem = new CountingFileSystem();

            using (var reader = CreateService(fileSystem: fileSystem))
            {
                var session = (await reader.ListSessionsAsync(null)).Single();
                int searches = fileSystem.FileExistsCalls;

                Assert.That(reader.IsSessionTaken(session), Is.False);
                Assert.That(fileSystem.FileExistsCalls, Is.EqualTo(searches), "the file is looked for nowhere");

                var loaded = await reader.LoadSessionAsync(session);

                Assert.That(loaded.Select(message => message.Content), Is.EqualTo(new object[] { "hello" }));
                Assert.That(fileSystem.FileExistsCalls, Is.EqualTo(searches), "the messages come from the path of the listing");

                var continued = await reader.LoadSessionAsync(session, continueSession: true);

                Assert.That(continued, Has.Count.EqualTo(1));
                Assert.That(reader.CurrentSessionId.ToString(), Is.EqualTo(session.SessionId), "a session is continued under its id");
                Assert.That(fileSystem.FileExistsCalls, Is.EqualTo(searches));
            }
        }

        [Test]
        public async Task MessageSentWhileTheOldSessionIsRestored_LeavesTheOldFileAsItIs()
        {
            using (var first = CreateService())
                await first.SaveLastMessageAsync(new ChatMessage("user", "old"));

            string oldFile = SessionFiles().Single();
            string[] oldLines = ReadSessionLines(oldFile);
            var fileSystem = new CountingFileSystem();

            using (var service = CreateService(fileSystem: fileSystem))
            {
                var history = new ChatHistoryManager(_settings.Object, service, new ProviderPolicy());
                fileSystem.BeforeReadingLines = () => history.AddUserMessage("typed");

                var messages = await history.LoadLastSessionAsync();
                history.AddAssistantMessage("answer");

                string currentFile = CurrentSessionFile(service);
                await service.MarkNewSessionAsync();

                Assert.That(messages.Select(message => message.Content), Is.EqualTo(new object[] { "typed" }));
                Assert.That(currentFile, Is.Not.EqualTo(oldFile));
                Assert.That(ReadSessionLines(oldFile), Is.EqualTo(oldLines), "nothing is appended to the old chat");
                Assert.That(ReadSessionLines(currentFile).Skip(1).Select(line => JObject.Parse(line).Value<string>("content")),
                    Is.EqualTo(new[] { "typed", "answer" }), "the request and its answer are in one file");
            }
        }

        /// <summary>
        /// File system that delegates to the real one and remembers which files had their first line read, so a test can count the session headers a listing cost.
        /// </summary>
        private sealed class CountingFileSystem : IFileSystem
        {
            private readonly IFileSystem _inner = new DefaultFileSystem();

            public readonly List<string> FirstLinesRead = new List<string>();

            public int FileExistsCalls { get; private set; }

            /// <summary>
            /// ReadLinesAsync hands over this many lines and then fails the way a disk error does; null reads the whole file.
            /// </summary>
            public int? FailReadAfterLine { get; set; }

            /// <summary>Runs before ReadLinesAsync reads a file.</summary>
            public Action BeforeReadingLines { get; set; }

            public void CreateDirectory(string path) => _inner.CreateDirectory(path);

            public bool FileExists(string path)
            {
                FileExistsCalls++;
                return _inner.FileExists(path);
            }

            public (long Length, DateTime LastWriteTimeUtc) GetFileInfo(string path) => _inner.GetFileInfo(path);
            public string ReadAllText(string path) => _inner.ReadAllText(path);
            public Task<string> ReadAllTextAsync(string path, CancellationToken cancellationToken = default) => _inner.ReadAllTextAsync(path, cancellationToken);
            public Task WriteAllBytesAsync(string path, byte[] data, CancellationToken cancellationToken = default) => _inner.WriteAllBytesAsync(path, data, cancellationToken);
            public Task AppendAllBytesAsync(string path, byte[] data, CancellationToken cancellationToken = default) => _inner.AppendAllBytesAsync(path, data, cancellationToken);
            public void EnsureDirectoryExistsForFile(string filePath) => _inner.EnsureDirectoryExistsForFile(filePath);
            public void ValidateFilePath(string filePath) => _inner.ValidateFilePath(filePath);
            public void Replace(string sourceFileName, string destinationFileName) => _inner.Replace(sourceFileName, destinationFileName);
            public void Move(string sourceFileName, string destinationFileName) => _inner.Move(sourceFileName, destinationFileName);
            public void Delete(string path) => _inner.Delete(path);
            public Task<bool> HasSameContentAsync(string firstPath, string secondPath, CancellationToken cancellationToken = default) => _inner.HasSameContentAsync(firstPath, secondPath, cancellationToken);
            public Task CopyFileAsync(string sourcePath, string destPath, CancellationToken cancellationToken = default) => _inner.CopyFileAsync(sourcePath, destPath, cancellationToken);
            public Task<string> ReadAllTextWithSharedReadAsync(string path, CancellationToken cancellationToken = default) => _inner.ReadAllTextWithSharedReadAsync(path, cancellationToken);
            public Task<(string content, Encoding encoding, bool hasBom)> ReadAllTextWithDetectedEncodingAsync(string path, CancellationToken cancellationToken = default) => _inner.ReadAllTextWithDetectedEncodingAsync(path, cancellationToken);
            public Task WriteAllBytesWithEncodingAsync(string path, string content, Encoding encoding, bool hasBom, CancellationToken cancellationToken = default) => _inner.WriteAllBytesWithEncodingAsync(path, content, encoding, hasBom, cancellationToken);
            public Task<List<string>> ReadLinesRangeAsync(string path, int startLine, int endLine, CancellationToken cancellationToken = default) => _inner.ReadLinesRangeAsync(path, startLine, endLine, cancellationToken);
            public Task<(List<string> Lines, int? TotalLines)> ReadLinesRangeWithTotalAsync(string path, int startLine, int endLine, CancellationToken cancellationToken = default, int countTotalUpTo = 0) => _inner.ReadLinesRangeWithTotalAsync(path, startLine, endLine, cancellationToken, countTotalUpTo);

            public Task ReadLinesAsync(string path, Action<int, string> lineHandler, CancellationToken cancellationToken = default)
            {
                int read = 0;
                BeforeReadingLines?.Invoke();

                return _inner.ReadLinesAsync(path, (lineNumber, line) =>
                {
                    if (read++ == FailReadAfterLine)
                        throw new IOException("The file cannot be read any further.");

                    lineHandler(lineNumber, line);
                }, cancellationToken);
            }

            public Task<string> ReadFirstLineAsync(string path, CancellationToken cancellationToken = default)
            {
                lock (FirstLinesRead)
                    FirstLinesRead.Add(path);

                return _inner.ReadFirstLineAsync(path, cancellationToken);
            }

            public void ReplaceOrCreate(string sourceFileName, string destinationFileName) => _inner.ReplaceOrCreate(sourceFileName, destinationFileName);
            public string[] GetFiles(string path, string searchPattern) => _inner.GetFiles(path, searchPattern);
            public string[] GetDirectories(string path) => _inner.GetDirectories(path);
            public string GetFileExtension(string filePath) => _inner.GetFileExtension(filePath);
            public bool DirectoryExists(string path) => _inner.DirectoryExists(path);
            public Task<List<FileSystemEntry>> EnumerateDirectoryAsync(string path, HashSet<string> excludedDirectoryNames, CancellationToken cancellationToken = default) => _inner.EnumerateDirectoryAsync(path, excludedDirectoryNames, cancellationToken);
        }
    }
}
