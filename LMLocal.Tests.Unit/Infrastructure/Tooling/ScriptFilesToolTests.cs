using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Scripting;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Implementations;
using LMLocal.Infrastructure.Tooling.Scripts;
using LMLocal.Tests.Unit.Internal.TestHelpers;
using Moq;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Tooling
{
    /// <summary>Tests of <c>script_files</c>: the saved scripts of the configured folder and the scratch files of the chat session.</summary>
    [TestFixture]
    public class ScriptFilesToolTests
    {
        private string _root;
        private string _solution;
        private string _chat;
        private string _scriptFolder;
        private Guid _sessionId;
        private ScriptsConfigFile _config;
        private Mock<IScriptSandbox> _sandbox;
        private TestWorkspaceContext _workspace;
        private ScriptFiles _tool;

        [SetUp]
        public void SetUp()
        {
            _root = Path.Combine(Path.GetTempPath(), "lmlocal-scriptfiles-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            _solution = Path.Combine(_root, "solution");
            _chat = Path.Combine(_root, "chat");
            _scriptFolder = Path.Combine(_solution, "Script");
            _sessionId = Guid.NewGuid();

            Directory.CreateDirectory(_scriptFolder);
            Directory.CreateDirectory(_chat);

            _config = ScriptsConfigFile.CreateDefault();
            _config.EnableScripts = true;
            _config.ScriptFolder = "Script";

            _sandbox = new Mock<IScriptSandbox>();
            _sandbox.SetupGet(s => s.Status).Returns(new ScriptSandboxStatus(ScriptSandboxState.Ready, "ready"));

            var configManager = new Mock<IScriptsConfigManager>();
            configManager.SetupGet(c => c.Current).Returns(() => _config);
            configManager.SetupGet(c => c.ChatFolder).Returns(() => _chat);

            _workspace = TestWorkspaceContext.ForSolution(_solution);

            var chatPersistence = new Mock<IChatPersistenceService>();
            chatPersistence.SetupGet(c => c.CurrentSessionId).Returns(_sessionId);

            _tool = new ScriptFiles(configManager.Object, _sandbox.Object, _workspace, chatPersistence.Object);
        }

        [TearDown]
        public void TearDown()
        {
            DeleteTree(_root);
        }

        [Test]
        public void ToolInfo_IsReadOnlyAndNeedsNoCard()
        {
            Assert.That(_tool.ToolName, Is.EqualTo("script_files"));
            Assert.That(_tool.AccessLevel, Is.EqualTo(ToolAccessLevel.ReadOnly));
            Assert.That(_tool.RequiresConfirmation, Is.False);
        }

        [Test]
        public void IsAvailable_FollowsTheSettingsAndTheSandbox()
        {
            Assert.That(_tool.IsAvailable, Is.True);

            _config.EnableScripts = false;
            Assert.That(_tool.IsAvailable, Is.False);

            _config.EnableScripts = true;
            _sandbox.SetupGet(s => s.Status).Returns(new ScriptSandboxStatus(ScriptSandboxState.Failed, "failed"));
            Assert.That(_tool.IsAvailable, Is.False);
        }

        [Test]
        public void IsAvailable_WithoutWriteTools_IsFalseLikeRunCSharpScript()
        {
            var appSettings = new AppSettings { EnableAiWriteTools = false };
            var settings = new Mock<ISettingsManager>();
            settings.SetupGet(s => s.Current).Returns(() => appSettings);
            var tool = new ScriptFiles(
                Mock.Of<IScriptsConfigManager>(m => m.Current == _config), _sandbox.Object, TestWorkspaceContext.ForSolution(_solution),
                Mock.Of<IChatPersistenceService>(), settings.Object);

            Assert.That(tool.IsAvailable, Is.False);

            appSettings.EnableAiWriteTools = true;
            Assert.That(tool.IsAvailable, Is.True);
        }

        [Test]
        public async Task Execute_WithoutEnabledScripts_IsAnError()
        {
            _config.EnableScripts = false;

            var response = (ScriptFiles.TextResponse)await _tool.ExecuteAsync(Args("action", "list_scripts"));

            Assert.That(response.Success, Is.False);
            Assert.That(response.ErrorMessage, Does.Contain("switched off"));
        }

        [Test]
        public async Task ListScripts_WithoutConfiguredFolder_ReportsNotConfigured()
        {
            _config.ScriptFolder = string.Empty;

            var response = (ScriptFiles.ListResponse)await _tool.ExecuteAsync(Args("action", "list_scripts"));

            Assert.That(response.Success, Is.True);
            Assert.That(response.Configured, Is.False);
            Assert.That(response.Scripts, Is.Empty);
            Assert.That(response.Note, Does.Contain("No saved scripts folder"));
        }

        [Test]
        public async Task ListScripts_FindsScriptsRecursivelyWithSummary()
        {
            Directory.CreateDirectory(Path.Combine(_scriptFolder, "sub"));
            Directory.CreateDirectory(Path.Combine(_scriptFolder, "bin"));
            File.WriteAllText(Path.Combine(_scriptFolder, "count.cs"), "// Counts the errors of a log\nSystem.Console.WriteLine(1);\n");
            File.WriteAllText(Path.Combine(_scriptFolder, "sub", "group.cs"), "/// Groups by day\nSystem.Console.WriteLine(2);\n");
            File.WriteAllText(Path.Combine(_scriptFolder, "notes.txt"), "not a script");
            File.WriteAllText(Path.Combine(_scriptFolder, "bin", "generated.cs"), "// generated");

            var response = (ScriptFiles.ListResponse)await _tool.ExecuteAsync(Args("action", "list_scripts"));

            Assert.That(response.Success, Is.True);
            Assert.That(response.Configured, Is.True);
            Assert.That(response.Scripts.Select(s => s.Name), Is.EqualTo(new[] { "count.cs", "sub/group.cs" }));
            Assert.That(response.Scripts[0].Summary, Is.EqualTo("Counts the errors of a log"));
            Assert.That(response.Scripts[1].Summary, Is.EqualTo("Groups by day"));
        }

        [Test]
        public async Task ListScripts_NonExistingFolder_ReturnsEmptyList()
        {
            _config.ScriptFolder = "Missing";

            var response = (ScriptFiles.ListResponse)await _tool.ExecuteAsync(Args("action", "list_scripts"));

            Assert.That(response.Success, Is.True);
            Assert.That(response.Scripts, Is.Empty);
        }

        [Test]
        public async Task ListScripts_AutoFolder_UsesTheFirstExistingPreset()
        {
            Directory.CreateDirectory(Path.Combine(_solution, ".claude", "scripts"));
            Directory.CreateDirectory(Path.Combine(_solution, ".lmlocal", "scripts"));
            File.WriteAllText(Path.Combine(_solution, ".claude", "scripts", "claude.cs"), "// claude");
            File.WriteAllText(Path.Combine(_solution, ".lmlocal", "scripts", "lm.cs"), "// lm");
            _config.ScriptFolder = ScriptsFolderPresets.Auto;

            var response = (ScriptFiles.ListResponse)await _tool.ExecuteAsync(Args("action", "list_scripts"));

            Assert.That(response.Scripts.Select(s => s.Name), Is.EqualTo(new[] { "lm.cs" }));
        }

        [Test]
        public async Task ListScripts_AutoFolderWithoutPresets_ReturnsEmptyList()
        {
            _config.ScriptFolder = ScriptsFolderPresets.Auto;

            var response = (ScriptFiles.ListResponse)await _tool.ExecuteAsync(Args("action", "list_scripts"));

            Assert.That(response.Success, Is.True);
            Assert.That(response.Scripts, Is.Empty);
        }

        [Test]
        public async Task ListScripts_PresetWithoutSolution_IsAnError()
        {
            _workspace.Set(WorkspaceInfo.None);
            _config.ScriptFolder = ".lmlocal/scripts";

            var response = (ScriptFiles.ListResponse)await _tool.ExecuteAsync(Args("action", "list_scripts"));

            Assert.That(response.Success, Is.False);
            Assert.That(response.ErrorMessage, Does.Contain("open the solution or folder"));
        }

        [Test]
        public async Task GetScript_ReturnsTheRequestedWindow()
        {
            File.WriteAllLines(Path.Combine(_scriptFolder, "count.cs"), Enumerable.Range(1, 10).Select(i => "line " + i));

            var response = (ScriptFiles.TextResponse)await _tool.ExecuteAsync(
                Args("action", "get_script", "name", "count.cs", "start_line", 2, "end_line", 4));

            Assert.That(response.Success, Is.True);
            Assert.That(response.Name, Is.EqualTo("count.cs"));
            Assert.That(response.Lines.Count, Is.EqualTo(3));
            Assert.That(response.Lines[0][0], Is.EqualTo(2));
            Assert.That(response.Lines[0][1], Is.EqualTo("line 2"));
            Assert.That(response.TotalLines, Is.EqualTo(10));
            Assert.That(response.HasMore, Is.True);
        }

        [Test]
        public async Task GetScript_WindowIsCappedAtTheLimit()
        {
            File.WriteAllLines(Path.Combine(_scriptFolder, "big.cs"), Enumerable.Range(1, 1000).Select(i => "line " + i));

            var response = (ScriptFiles.TextResponse)await _tool.ExecuteAsync(
                Args("action", "get_script", "name", "big.cs", "start_line", 1, "end_line", 900));

            Assert.That(response.Success, Is.True);
            Assert.That(response.Lines.Count, Is.EqualTo(ScriptFiles.MaxWindowLines));
        }

        [TestCase("../outside.cs")]
        [TestCase("/absolute.cs")]
        [TestCase("missing.cs")]
        public async Task GetScript_OutsideTheFolderOrMissing_IsRejected(string name)
        {
            var response = (ScriptFiles.TextResponse)await _tool.ExecuteAsync(Args("action", "get_script", "name", name));

            Assert.That(response.Success, Is.False);
            Assert.That(response.ErrorMessage, Is.Not.Null);
        }

        [Test]
        public async Task GetScript_NotCsFile_IsRejected()
        {
            File.WriteAllText(Path.Combine(_scriptFolder, "notes.txt"), "x");

            var response = (ScriptFiles.TextResponse)await _tool.ExecuteAsync(Args("action", "get_script", "name", "notes.txt"));

            Assert.That(response.Success, Is.False);
            Assert.That(response.ErrorMessage, Does.Contain(".cs"));
        }

        [Test]
        public async Task ListScratch_WithoutSessionFolder_DoesNotCreateIt()
        {
            string folder = Path.Combine(_chat, "Scratch", _sessionId.ToString("D"));

            var response = (ScriptFiles.ScratchResponse)await _tool.ExecuteAsync(Args("action", "list_scratch"));

            Assert.That(response.Success, Is.True);
            Assert.That(response.Files, Is.Empty);
            Assert.That(Directory.Exists(folder), Is.False);
        }

        [Test]
        public async Task ListScratch_ReturnsNewestFirstWithoutTemporaryFiles()
        {
            string folder = Path.Combine(_chat, "Scratch", _sessionId.ToString("D"));
            Directory.CreateDirectory(folder);
            string older = Path.Combine(folder, "older.txt");
            string newer = Path.Combine(folder, "newer.txt");
            File.WriteAllText(older, "1");
            File.WriteAllText(newer, "2");
            File.SetLastWriteTimeUtc(older, DateTime.UtcNow.AddHours(-2));
            File.SetLastWriteTimeUtc(newer, DateTime.UtcNow);
            File.WriteAllText(Path.Combine(folder, ScriptScratch.NewTemporaryName()), "x");

            var response = (ScriptFiles.ScratchResponse)await _tool.ExecuteAsync(Args("action", "list_scratch"));

            Assert.That(response.Files.Select(f => f.Name), Is.EqualTo(new[] { "newer.txt", "older.txt" }));
        }

        [Test]
        public async Task ReadScratch_StripsPrefixAndReturnsTheWindow()
        {
            string folder = Path.Combine(_chat, "Scratch", _sessionId.ToString("D"));
            Directory.CreateDirectory(folder);
            File.WriteAllLines(Path.Combine(folder, "groups.txt"), new[] { "a", "b", "c" });

            var response = (ScriptFiles.TextResponse)await _tool.ExecuteAsync(
                Args("action", "read_scratch", "name", "scratch:groups.txt", "start_line", 2));

            Assert.That(response.Success, Is.True);
            Assert.That(response.Name, Is.EqualTo("groups.txt"));
            Assert.That(response.Lines.Select(line => line[1]), Is.EqualTo(new object[] { "b", "c" }));
            Assert.That(response.HasMore, Is.False);
        }

        [Test]
        public async Task ReadScratch_FilterReturnsMatchingLinesWithNumbers()
        {
            string folder = Path.Combine(_chat, "Scratch", _sessionId.ToString("D"));
            Directory.CreateDirectory(folder);
            File.WriteAllLines(Path.Combine(folder, "log.txt"), new[] { "ok", "TimeoutException: x", "ok", "timeoutexception: y" });

            var response = (ScriptFiles.TextResponse)await _tool.ExecuteAsync(
                Args("action", "read_scratch", "name", "log.txt", "filter", "timeout"));

            Assert.That(response.Success, Is.True);
            Assert.That(response.TotalMatches, Is.EqualTo(2));
            Assert.That(response.Lines.Select(line => line[0]), Is.EqualTo(new object[] { 2, 4 }));
        }

        [Test]
        public async Task ReadScratch_FilterOverTheMatchLimit_GivesNoTotal()
        {
            string folder = Path.Combine(_chat, "Scratch", _sessionId.ToString("D"));
            Directory.CreateDirectory(folder);
            File.WriteAllLines(Path.Combine(folder, "log.txt"), Enumerable.Repeat("error", ScriptFiles.MaxFilterMatches + 5));

            var response = (ScriptFiles.TextResponse)await _tool.ExecuteAsync(
                Args("action", "read_scratch", "name", "log.txt", "filter", "error"));

            Assert.That(response.HasMore, Is.True);
            Assert.That(response.TotalMatches, Is.Null);
            Assert.That(response.Lines.Count, Is.EqualTo(ScriptFiles.MaxFilterMatches));
        }

        [Test]
        public async Task ReadScratch_LongLine_IsCutWithItsRemainingLength()
        {
            string folder = Path.Combine(_chat, "Scratch", _sessionId.ToString("D"));
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "wide.txt"), "a\n" + new string('x', ScriptFiles.MaxShownLineChars + 500) + "\nb");

            var response = (ScriptFiles.TextResponse)await _tool.ExecuteAsync(Args("action", "read_scratch", "name", "wide.txt"));

            string shown = (string)response.Lines[1][1];
            Assert.That(response.Lines.Count, Is.EqualTo(3));
            Assert.That(shown, Does.StartWith(new string('x', ScriptFiles.MaxShownLineChars)).And.EndWith(" ...[+500 chars]"));
            Assert.That(response.TotalLines, Is.EqualTo(3));
        }

        [Test]
        public async Task ReadScratch_WindowOverTheResponseLimit_EndsEarlyWithHasMore()
        {
            string folder = Path.Combine(_chat, "Scratch", _sessionId.ToString("D"));
            Directory.CreateDirectory(folder);
            File.WriteAllLines(Path.Combine(folder, "wide.txt"), Enumerable.Repeat(new string('x', ScriptFiles.MaxShownLineChars), 300));

            var response = (ScriptFiles.TextResponse)await _tool.ExecuteAsync(
                Args("action", "read_scratch", "name", "wide.txt", "end_line", "300"));

            Assert.That(response.Lines.Count, Is.LessThan(300));
            Assert.That(response.Lines.Sum(l => ((string)l[1]).Length), Is.LessThanOrEqualTo(ScriptFiles.MaxResponseChars));
            Assert.That(response.HasMore, Is.True);
            Assert.That(response.TotalLines, Is.EqualTo(300));
        }

        [TestCase("../escape.txt")]
        [TestCase("sub/file.txt")]
        public async Task ReadScratch_NameWithSeparators_IsRejected(string name)
        {
            var response = (ScriptFiles.TextResponse)await _tool.ExecuteAsync(Args("action", "read_scratch", "name", name));

            Assert.That(response.Success, Is.False);
        }

        [Test]
        public async Task ReadScratch_MissingFile_IsAnError()
        {
            string folder = Path.Combine(_chat, "Scratch", _sessionId.ToString("D"));
            Directory.CreateDirectory(folder);

            var response = (ScriptFiles.TextResponse)await _tool.ExecuteAsync(Args("action", "read_scratch", "name", "missing.txt"));

            Assert.That(response.Success, Is.False);
            Assert.That(response.ErrorMessage, Does.Contain("list_scratch"));
        }

        [Test]
        public async Task UnknownActionAndMissingParameters_AreReported()
        {
            var unknown = (ScriptFiles.TextResponse)await _tool.ExecuteAsync(Args("action", "list_everything"));
            Assert.That(unknown.Success, Is.False);
            Assert.That(unknown.ErrorMessage, Does.Contain("list_scripts"));

            var missingAction = (ScriptFiles.TextResponse)await _tool.ExecuteAsync(new Dictionary<string, object>());
            Assert.That(missingAction.Success, Is.False);
            Assert.That(missingAction.ErrorMessage, Does.Contain("action"));

            var missingName = (ScriptFiles.TextResponse)await _tool.ExecuteAsync(Args("action", "get_script"));
            Assert.That(missingName.Success, Is.False);
            Assert.That(missingName.ErrorMessage, Does.Contain("name"));
        }

        [Test]
        public async Task GetScript_EndLineBeforeStartLine_IsRejected()
        {
            File.WriteAllLines(Path.Combine(_scriptFolder, "count.cs"), new[] { "a", "b" });

            var response = (ScriptFiles.TextResponse)await _tool.ExecuteAsync(
                Args("action", "get_script", "name", "count.cs", "start_line", 5, "end_line", 2));

            Assert.That(response.Success, Is.False);
            Assert.That(response.ErrorMessage, Does.Contain("end_line"));
        }

        [Test]
        public async Task GetScript_ThroughAJunctionLeadingOutside_IsRejected()
        {
            string outside = Path.Combine(_root, "outside");
            Directory.CreateDirectory(outside);
            File.WriteAllText(Path.Combine(outside, "secret.cs"), "System.Console.WriteLine(1);");

            string link = Path.Combine(_scriptFolder, "link");
            if (!TryCreateJunction(link, outside))
                Assert.Ignore("This machine cannot create a directory junction.");

            var opened = (ScriptFiles.TextResponse)await _tool.ExecuteAsync(Args("action", "get_script", "name", "link/secret.cs"));
            var listed = (ScriptFiles.ListResponse)await _tool.ExecuteAsync(Args("action", "list_scripts"));

            Assert.That(opened.Success, Is.False);
            Assert.That(listed.Scripts.Select(script => script.Name), Does.Not.Contain("link/secret.cs"));
        }

        [Test]
        public void ListScripts_ExactlyTheScriptLimit_IsNotTruncated()
        {
            for (int i = 0; i < ScriptLibrary.MaxScripts; i++)
                File.WriteAllText(Path.Combine(_scriptFolder, "s" + i + ".cs"), "");

            var scripts = ScriptLibrary.ListScriptPaths(_scriptFolder, System.Threading.CancellationToken.None, out bool truncated, out _);

            Assert.That(scripts.Count, Is.EqualTo(ScriptLibrary.MaxScripts));
            Assert.That(truncated, Is.False);
        }

        [Test]
        public void ListScripts_StoppedByTheEntryLimit_IsTruncated()
        {
            for (int i = 0; i <= ScriptLibrary.MaxScannedEntries; i++)
                File.WriteAllText(Path.Combine(_scriptFolder, "note" + i + ".txt"), "");

            ScriptLibrary.ListScriptPaths(_scriptFolder, System.Threading.CancellationToken.None, out bool truncated, out _);

            Assert.That(truncated, Is.True);
        }

        [TestCase(".lmlocal/scripts")]
        [TestCase("auto")]
        public void ResolveFolderForWrite_NotCreatedFolderUnderAJunctionLeadingOutside_IsRejected(string configured)
        {
            string outside = Path.Combine(_root, "outside");
            Directory.CreateDirectory(outside);

            if (!TryCreateJunction(Path.Combine(_solution, ".lmlocal"), outside))
                Assert.Ignore("This machine cannot create a directory junction.");

            string folder = ScriptLibrary.ResolveFolderForWrite(configured, _solution, out string error);

            Assert.That(folder, Is.Null);
            Assert.That(error, Does.Contain("junction"));
            Assert.That(Directory.Exists(Path.Combine(outside, "scripts")), Is.False);
        }

        [Test]
        public void ResolveFolderForWrite_NotCreatedFolderInsideTheSolution_IsAccepted()
        {
            string folder = ScriptLibrary.ResolveFolderForWrite(".lmlocal/scripts", _solution, out string error);

            Assert.That(error, Is.Null);
            Assert.That(folder, Is.EqualTo(Path.Combine(_solution, ".lmlocal", "scripts")));
        }

        [Test]
        public void ResolveFolderForWrite_DriveRootIsOpen_StaysInTheDriveRoot()
        {
            string drive = Path.GetPathRoot(_root);
            string preset = "lmlocal-" + Guid.NewGuid().ToString("N");

            InCurrentFolder(_solution, () =>
            {
                string folder = ScriptLibrary.ResolveFolderForWrite(preset + "/scripts", drive, out string error);

                Assert.That(error, Is.Null);
                Assert.That(folder, Is.EqualTo(Path.Combine(drive, preset, "scripts")));
            });
        }

        [Test]
        public void ResolveFolderForWrite_AutoWithADriveRootOpen_StaysInTheDriveRoot()
        {
            string drive = Path.GetPathRoot(_root);

            InCurrentFolder(_solution, () =>
            {
                string folder = ScriptLibrary.ResolveFolderForWrite("auto", drive, out string error);

                Assert.That(error, Is.Null);
                Assert.That(ScriptsFolderPresets.AutoFolders.Select(preset => Path.GetFullPath(Path.Combine(drive, preset))), Does.Contain(folder));
            });
        }

        [Test]
        public void ResolveScriptForWrite_FolderIsADriveRoot_StaysInTheDriveRoot()
        {
            string drive = Path.GetPathRoot(_root);
            string name = "lmlocal-" + Guid.NewGuid().ToString("N") + ".cs";

            InCurrentFolder(_solution, () =>
            {
                string path = ScriptLibrary.ResolveScriptForWrite(drive, name, out _, out bool exists, out string error);

                Assert.That(error, Is.Null);
                Assert.That(path, Is.EqualTo(Path.Combine(drive, name)));
                Assert.That(exists, Is.False);
            });
        }

        [Test]
        public void OpenScript_FolderIsADriveRoot_OpensTheScript()
        {
            string drive = Path.GetPathRoot(_root);
            string script = Path.Combine(_scriptFolder, "a.cs");
            File.WriteAllText(script, "1");

            InCurrentFolder(_chat, () =>
            {
                using (FileStream stream = ScriptLibrary.OpenScript(drive, script.Substring(drive.Length), out _, out string error))
                    Assert.That(stream, Is.Not.Null, error);
            });
        }

        [TestCase(@"D:\a.cs", @"D:\", true)]
        [TestCase(@"D:\Work\a.cs", @"D:\", true)]
        [TestCase(@"D:\Work\a.cs", @"D:\Work\", true)]
        [TestCase(@"D:\Workspace\a.cs", @"D:\Work", false)]
        [TestCase(@"C:\a.cs", @"D:\", false)]
        public void IsInside_DriveRootAndFolder(string path, string folder, bool expected)
        {
            Assert.That(ScriptLibrary.IsInside(path, folder), Is.EqualTo(expected));
        }

        /// <summary>"C:" without a separator means the current folder of the drive, so a drive root test needs a current folder below the root.</summary>
        private static void InCurrentFolder(string folder, Action test)
        {
            string current = Environment.CurrentDirectory;
            Environment.CurrentDirectory = folder;
            try
            {
                test();
            }
            finally
            {
                Environment.CurrentDirectory = current;
            }
        }

        [Test]
        public void ToolInfo_MentionsTheFolderAction()
        {
            ToolDefinition definition = _tool.GetToolInfo();

            Assert.That(definition.Description, Does.Contain("'list_folders'"));
            Assert.That(definition.Parameters.Properties["action"].Description, Does.Contain("list_folders"));
        }

        [Test]
        public async Task ListFolders_BuiltInDescriptionOfAChatFolder()
        {
            string folder = Path.Combine(_chat, "ChatHistory");
            Directory.CreateDirectory(Path.Combine(folder, "no-solution", "202612"));
            File.WriteAllText(Path.Combine(folder, "no-solution", "202612", "3f2a.jsonl"), "{}");
            _config.ReadFolders = new List<ScriptsReadFolder> { new ScriptsReadFolder { Alias = "chathistory", Path = folder } };

            var response = (ScriptFiles.FoldersResponse)await _tool.ExecuteAsync(Args("action", "list_folders"));

            Assert.That(response.Success, Is.True);
            ScriptFiles.FolderEntry entry = response.Folders.Single();
            Assert.That(entry.Alias, Is.EqualTo("chathistory"));
            Assert.That(entry.Description, Does.Contain("no-solution>/yyyyMM"));
            Assert.That(entry.Files, Is.EqualTo(1));
            Assert.That(entry.Types[".jsonl"], Is.EqualTo(1));
            Assert.That(entry.Examples, Is.EqualTo(new[] { "no-solution/202612/3f2a.jsonl" }));
        }

        [Test]
        public async Task ListFolders_OwnDescriptionWinsOverTheBuiltInOne()
        {
            string folder = Path.Combine(_chat, "ChatHistory");
            Directory.CreateDirectory(folder);
            _config.ReadFolders = new List<ScriptsReadFolder>
            {
                new ScriptsReadFolder { Alias = "chats", Path = folder, Description = "old chats of the team" }
            };

            var response = (ScriptFiles.FoldersResponse)await _tool.ExecuteAsync(Args("action", "list_folders"));

            Assert.That(response.Folders.Single().Description, Is.EqualTo("old chats of the team"));
        }

        [Test]
        public async Task ListFolders_FolderOutsideTheChatFolder_WithoutADescription_HasNone()
        {
            string folder = Path.Combine(_root, "bench");
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "results.csv"), "x");
            _config.ReadFolders = new List<ScriptsReadFolder> { new ScriptsReadFolder { Alias = "bench", Path = folder } };

            var response = (ScriptFiles.FoldersResponse)await _tool.ExecuteAsync(Args("action", "list_folders"));

            ScriptFiles.FolderEntry entry = response.Folders.Single();
            Assert.That(entry.Description, Is.Null);
            Assert.That(entry.Files, Is.EqualTo(1));
        }

        [Test]
        public async Task ListFolders_CountsFilesTypesAndNewestExamples()
        {
            string folder = Path.Combine(_root, "bench");
            Directory.CreateDirectory(folder);
            WriteFile(folder, "old.csv", new DateTime(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc));
            WriteFile(folder, "new.csv", new DateTime(2026, 12, 10, 8, 0, 0, DateTimeKind.Utc));
            WriteFile(folder, "results.md", new DateTime(2026, 12, 9, 8, 0, 0, DateTimeKind.Utc));
            WriteFile(folder, "older.csv", new DateTime(2026, 11, 30, 8, 0, 0, DateTimeKind.Utc));
            _config.ReadFolders = new List<ScriptsReadFolder> { new ScriptsReadFolder { Alias = "bench", Path = folder } };

            var response = (ScriptFiles.FoldersResponse)await _tool.ExecuteAsync(Args("action", "list_folders"));

            ScriptFiles.FolderEntry entry = response.Folders.Single();
            Assert.That(entry.Files, Is.EqualTo(4));
            Assert.That(entry.Types.Select(type => type.Key), Is.EqualTo(new[] { ".csv", ".md" }));
            Assert.That(entry.Types[".csv"], Is.EqualTo(3));
            Assert.That(entry.Newest, Is.EqualTo("2026-12-10"));
            Assert.That(entry.Examples, Is.EqualTo(new[] { "new.csv", "results.md", "old.csv" }));
        }

        [Test]
        public async Task ListFolders_MissingFolder_IsReportedAndOthersAreShown()
        {
            string folder = Path.Combine(_root, "bench");
            Directory.CreateDirectory(folder);
            _config.ReadFolders = new List<ScriptsReadFolder>
            {
                new ScriptsReadFolder { Alias = "gone", Path = Path.Combine(_root, "gone") },
                new ScriptsReadFolder { Alias = "bench", Path = folder }
            };

            var response = (ScriptFiles.FoldersResponse)await _tool.ExecuteAsync(Args("action", "list_folders"));

            Assert.That(response.Folders.Count, Is.EqualTo(2));
            Assert.That(response.Folders[0].Error, Is.EqualTo("missing"));
            Assert.That(response.Folders[0].Files, Is.Null);
            Assert.That(response.Folders[1].Error, Is.Null);
            Assert.That(response.Folders[1].Files, Is.EqualTo(0));
        }

        [Test]
        public async Task ListFolders_WithoutConfiguredFolders_ExplainsTheEmptyList()
        {
            _config.ReadFolders = new List<ScriptsReadFolder>();

            var response = (ScriptFiles.FoldersResponse)await _tool.ExecuteAsync(Args("action", "list_folders"));

            Assert.That(response.Success, Is.True);
            Assert.That(response.Folders, Is.Empty);
            Assert.That(response.Note, Does.Contain("No read-only folders"));
        }

        [Test]
        public async Task ListFolders_MoreThanTheFileLimit_ReportsTheMaximum()
        {
            string folder = Path.Combine(_root, "bench");
            Directory.CreateDirectory(folder);
            for (int i = 0; i <= ScriptFiles.MaxCountedFolderFiles; i++)
                File.WriteAllText(Path.Combine(folder, "f" + i + ".csv"), string.Empty);

            _config.ReadFolders = new List<ScriptsReadFolder> { new ScriptsReadFolder { Alias = "bench", Path = folder } };

            var response = (ScriptFiles.FoldersResponse)await _tool.ExecuteAsync(Args("action", "list_folders"));

            Assert.That(response.Folders.Single().Files, Is.EqualTo("10000+"));
        }

        [Test]
        public async Task ListFolders_JunctionInsideTheFolder_IsSkipped()
        {
            string outside = Path.Combine(_root, "outside");
            Directory.CreateDirectory(outside);
            File.WriteAllText(Path.Combine(outside, "secret.jsonl"), "x");

            string folder = Path.Combine(_root, "bench");
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "shown.csv"), "x");

            if (!TryCreateJunction(Path.Combine(folder, "link"), outside))
                Assert.Ignore("This machine cannot create a directory junction.");

            _config.ReadFolders = new List<ScriptsReadFolder> { new ScriptsReadFolder { Alias = "bench", Path = folder } };

            var response = (ScriptFiles.FoldersResponse)await _tool.ExecuteAsync(Args("action", "list_folders"));

            Assert.That(response.Folders.Single().Files, Is.EqualTo(1));
            Assert.That(response.Folders.Single().Examples, Is.EqualTo(new[] { "shown.csv" }));
        }

        [Test]
        public async Task ListFolders_SubfolderOfAChatFolder_HasNoBuiltInDescription()
        {
            string folder = Path.Combine(_chat, "ChatHistory", "no-solution");
            Directory.CreateDirectory(folder);
            _config.ReadFolders = new List<ScriptsReadFolder> { new ScriptsReadFolder { Alias = "nosolution", Path = folder } };

            var response = (ScriptFiles.FoldersResponse)await _tool.ExecuteAsync(Args("action", "list_folders"));

            Assert.That(response.Folders.Single().Description, Is.Null);
            Assert.That(response.Folders.Single().Error, Is.Null);
        }

        [Test]
        public async Task ListFolders_JunctionToTheChatFolder_IsNotReadable()
        {
            File.WriteAllText(Path.Combine(_chat, "providers.json"), "{}");
            string link = Path.Combine(_root, "link");
            if (!TryCreateJunction(link, _chat))
                Assert.Ignore("This machine cannot create a directory junction.");

            _config.ReadFolders = new List<ScriptsReadFolder> { new ScriptsReadFolder { Alias = "link", Path = link } };

            var response = (ScriptFiles.FoldersResponse)await _tool.ExecuteAsync(Args("action", "list_folders"));

            ScriptFiles.FolderEntry entry = response.Folders.Single();
            Assert.That(entry.Error, Is.EqualTo("not readable"));
            Assert.That(entry.Files, Is.Null);
            Assert.That(entry.Examples, Is.Null);
        }

        [TestCase("")]
        [TestCase("Approvals")]
        public async Task ListFolders_ChatFolderOrItsKeyFolders_AreNotReadable(string inside)
        {
            string folder = inside.Length == 0 ? _root : Path.Combine(_chat, inside);
            Directory.CreateDirectory(folder);
            _config.ReadFolders = new List<ScriptsReadFolder> { new ScriptsReadFolder { Alias = "x", Path = folder } };

            var response = (ScriptFiles.FoldersResponse)await _tool.ExecuteAsync(Args("action", "list_folders"));

            Assert.That(response.Folders.Single().Error, Is.EqualTo("not readable"));
        }

        [Test]
        public async Task ListFolders_AnswerCarriesNoAbsolutePath()
        {
            string folder = Path.Combine(_root, "bench");
            Directory.CreateDirectory(Path.Combine(folder, "sub"));
            File.WriteAllText(Path.Combine(folder, "sub", "results.csv"), "x");
            _config.ReadFolders = new List<ScriptsReadFolder> { new ScriptsReadFolder { Alias = "bench", Path = folder, Description = "results" } };

            var response = (ScriptFiles.FoldersResponse)await _tool.ExecuteAsync(Args("action", "list_folders"));
            string json = Newtonsoft.Json.JsonConvert.SerializeObject(response);

            Assert.That(json, Does.Not.Contain(_root.Replace("\\", "\\\\")));
            Assert.That(json, Does.Contain("sub/results.csv"));
        }

        [Test]
        public async Task ReadScratch_WindowPastTheCountingLimit_ReadsTheRequestedLines()
        {
            string folder = Path.Combine(_chat, "Scratch", _sessionId.ToString("D"));
            Directory.CreateDirectory(folder);
            File.WriteAllLines(Path.Combine(folder, "big.log"), Enumerable.Range(1, 25000).Select(i => "line " + i));

            var middle = (ScriptFiles.TextResponse)await _tool.ExecuteAsync(Args(
                "action", "read_scratch", "name", "big.log",
                "start_line", ScriptFiles.MaxCountedLines + 1, "end_line", ScriptFiles.MaxCountedLines + 200));
            var last = (ScriptFiles.TextResponse)await _tool.ExecuteAsync(Args(
                "action", "read_scratch", "name", "big.log", "start_line", 24900, "end_line", 25100));

            Assert.That(middle.Lines.Count, Is.EqualTo(200));
            Assert.That(middle.Lines[0][0], Is.EqualTo(ScriptFiles.MaxCountedLines + 1));
            Assert.That(middle.HasMore, Is.True);
            Assert.That(middle.TotalLines, Is.Null, "a window past the counting limit does not report a total");

            Assert.That(last.Lines.Count, Is.EqualTo(101));
            Assert.That(last.TotalLines, Is.EqualTo(25000));
            Assert.That(last.HasMore, Is.False, "the window reached the end of the file");
        }

        [Test]
        public async Task ReadScratch_FilterAfterTheScanLimit_StillFindsTheMatches()
        {
            string folder = Path.Combine(_chat, "Scratch", _sessionId.ToString("D"));
            Directory.CreateDirectory(folder);
            string filler = new string('x', 1200);

            using (var writer = new StreamWriter(Path.Combine(folder, "huge.log"), false, new System.Text.UTF8Encoding(false)))
            {
                for (int i = 0; i < 30000; i++)
                    writer.WriteLine(filler);

                writer.WriteLine("needle one");
                writer.WriteLine("needle two");
            }

            var response = (ScriptFiles.TextResponse)await _tool.ExecuteAsync(Args(
                "action", "read_scratch", "name", "huge.log", "filter", "needle", "start_line", 30001));

            Assert.That(response.Success, Is.True);
            Assert.That(response.Lines.Select(line => (int)line[0]), Is.EqualTo(new object[] { 30001, 30002 }));
            Assert.That(response.TotalMatches, Is.EqualTo(2));
            Assert.That(response.HasMore, Is.False);
        }

        [Test]
        public async Task ReadScratch_FilterScanLimitAtTheLastLine_ReportsNoMore()
        {
            string folder = Path.Combine(_chat, "Scratch", _sessionId.ToString("D"));
            Directory.CreateDirectory(folder);
            string filler = new string('x', 1000);
            int lines = (int)(ScriptFiles.MaxFilterScanBytes / 1002) + 1;

            using (var writer = new StreamWriter(Path.Combine(folder, "full.log"), false, new System.Text.UTF8Encoding(false)))
            {
                for (int i = 0; i < lines; i++)
                    writer.WriteLine(filler);
            }

            var response = (ScriptFiles.TextResponse)await _tool.ExecuteAsync(Args(
                "action", "read_scratch", "name", "full.log", "filter", "needle"));

            Assert.That(response.Success, Is.True);
            Assert.That(response.Lines, Is.Empty);
            Assert.That(response.HasMore, Is.False, "the scan limit fell on the last line of the file");
        }

        /// <summary>A file of a read folder with a fixed UTC write time, so the newest order does not depend on the machine.</summary>
        private static void WriteFile(string folder, string name, DateTime modifiedUtc)
        {
            string path = Path.Combine(folder, name);
            File.WriteAllText(path, string.Empty);
            File.SetLastWriteTimeUtc(path, modifiedUtc);
        }

        /// <summary>Deletes the test folder, removing a junction as a link instead of following it.</summary>
        private static void DeleteTree(string root)
        {
            if (!Directory.Exists(root))
                return;

            foreach (string entry in Directory.GetFileSystemEntries(root))
            {
                if (!Directory.Exists(entry))
                {
                    File.SetAttributes(entry, FileAttributes.Normal);
                    File.Delete(entry);
                    continue;
                }

                if ((new DirectoryInfo(entry).Attributes & FileAttributes.ReparsePoint) != 0)
                {
                    Directory.Delete(entry, false);
                    continue;
                }

                DeleteTree(entry);
            }

            Directory.Delete(root, true);
        }

        /// <summary>A directory junction needs no elevation, but a policy or another file system may still refuse it.</summary>
        private static bool TryCreateJunction(string link, string target)
        {
            try
            {
                var start = new System.Diagnostics.ProcessStartInfo("cmd.exe", "/c mklink /J \"" + link + "\" \"" + target + "\"")
                {
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };

                using (var process = System.Diagnostics.Process.Start(start))
                {
                    process.WaitForExit(10000);
                    return process.ExitCode == 0 && Directory.Exists(link);
                }
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static Dictionary<string, object> Args(params object[] pairs)
        {
            var parameters = new Dictionary<string, object>();
            for (int i = 0; i + 1 < pairs.Length; i += 2)
                parameters[(string)pairs[i]] = pairs[i + 1];
            return parameters;
        }
    }
}
