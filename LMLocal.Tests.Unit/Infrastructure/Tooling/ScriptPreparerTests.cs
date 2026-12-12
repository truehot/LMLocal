using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Scripting;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Implementations;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Tooling
{
    /// <summary>Tests of <see cref="ScriptPreparer"/>: the arguments of <c>run_csharp_script</c>, the saved scripts folder and the answer for a script that cannot run.</summary>
    [TestFixture]
    public class ScriptPreparerTests
    {
        private string _root;
        private string _solution;
        private ScriptsConfigFile _config;
        private ScriptPreparer _preparer;

        [SetUp]
        public void SetUp()
        {
            _root = Path.Combine(Path.GetTempPath(), "lmlocal-preparer-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            _solution = Path.Combine(_root, "solution");
            Directory.CreateDirectory(Path.Combine(_solution, "Script"));
            File.WriteAllText(Path.Combine(_solution, "Script", "count.cs"), "System.Console.WriteLine(args.Length);");
            File.WriteAllText(Path.Combine(_solution, "outside.cs"), "System.Console.WriteLine(1);");

            _config = ScriptsConfigFile.CreateDefault();
            _config.ScriptFolder = "Script";
            _preparer = new ScriptPreparer();
        }

        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(_root))
                Directory.Delete(_root, true);
        }

        [Test]
        public void Prepare_Code_IsRunnable()
        {
            PreparedScript script = _preparer.PrepareFromJson("{\"code\":\"System.Console.WriteLine(1 + 1);\",\"args\":[\"a\",\"b\"]}", _config, _solution);

            Assert.That(script.IsRunnable, Is.True, Describe(script));
            Assert.That(script.Args, Is.EqualTo(new[] { "a", "b" }));
            Assert.That(script.Code, Does.Contain("WriteLine"));
        }

        private static string Describe(PreparedScript script)
        {
            RunCSharpScriptResponse failure = script.ToFailureResponse();
            return failure.ErrorMessage + " " +
                   string.Join("; ", (failure.CompileErrors ?? new System.Collections.Generic.List<RunCSharpScriptResponse.LineMessage>()).Select(e => e.Line + ": " + e.Message)) + " " +
                   string.Join("; ", (failure.NotAllowed ?? new System.Collections.Generic.List<RunCSharpScriptResponse.LineSymbol>()).Select(n => n.Line + ": " + n.Symbol));
        }

        [TestCase("{}")]
        [TestCase("{\"code\":\"int x = 1;\",\"path\":\"count.cs\"}")]
        [TestCase("not json")]
        public void Prepare_WithoutExactlyOneSource_ReturnsArgumentError(string json)
        {
            PreparedScript script = _preparer.PrepareFromJson(json, _config, _solution);

            Assert.That(script.IsRunnable, Is.False);
            Assert.That(script.ArgumentError, Is.Not.Null);
        }

        [Test]
        public void Prepare_TooManyArgs_ReturnsArgumentError()
        {
            string args = string.Join(",", new string('x', ScriptPreparer.MaxArgs + 1).ToCharArray().Select(c => "\"" + c + "\""));

            PreparedScript script = _preparer.PrepareFromJson("{\"code\":\"int x = 1;\",\"args\":[" + args + "]}", _config, _solution);

            Assert.That(script.ArgumentError, Does.Contain(ScriptPreparer.MaxArgs.ToString()));
        }

        [Test]
        public void Prepare_SavedScriptInScriptFolder_LoadsItsCode()
        {
            PreparedScript script = _preparer.PrepareFromJson("{\"path\":\"count.cs\"}", _config, _solution);

            Assert.That(script.ArgumentError, Is.Null);
            Assert.That(script.Code, Does.Contain("args.Length"));
            Assert.That(script.Path, Is.EqualTo("count.cs"));
        }

        [Test]
        public void PrepareForRun_SavedScriptChangedAfterTheCheck_IsRefused()
        {
            PreparedScript checkedScript = _preparer.PrepareForApproval("{\"path\":\"count.cs\"}", _config, _solution);
            File.WriteAllText(Path.Combine(_solution, "Script", "count.cs"), "System.Console.WriteLine(42);");

            PreparedScript run = _preparer.PrepareForRun(new Dictionary<string, object> { ["path"] = "count.cs" }, _config, _solution);

            Assert.That(checkedScript.IsRunnable, Is.True);
            Assert.That(run.IsRunnable, Is.False);
            Assert.That(run.ArgumentError, Does.Contain("changed after it was checked"));
        }

        [Test]
        public void PrepareForRun_SavedScriptUnchanged_Runs()
        {
            _preparer.PrepareForApproval("{\"path\":\"count.cs\"}", _config, _solution);

            PreparedScript run = _preparer.PrepareForRun(new Dictionary<string, object> { ["path"] = "count.cs" }, _config, _solution);

            Assert.That(run.IsRunnable, Is.True, Describe(run));
        }

        [Test]
        public void PrepareForRun_TheCheckIsUsedOnce()
        {
            _preparer.PrepareForApproval("{\"path\":\"count.cs\"}", _config, _solution);
            _preparer.PrepareForRun(new Dictionary<string, object> { ["path"] = "count.cs" }, _config, _solution);
            File.WriteAllText(Path.Combine(_solution, "Script", "count.cs"), "System.Console.WriteLine(42);");

            PreparedScript later = _preparer.PrepareForRun(new Dictionary<string, object> { ["path"] = "count.cs" }, _config, _solution);

            Assert.That(later.IsRunnable, Is.True, "a run without its own check reads the file as it is now");
        }

        [Test]
        public void Prepare_SavedScriptFileFarOverTheLimit_IsRefusedBeforeReading()
        {
            File.WriteAllText(Path.Combine(_solution, "Script", "huge.cs"), new string('/', ScriptCompiler.MaxCodeLength * 3 + 10));

            PreparedScript script = _preparer.PrepareFromJson("{\"path\":\"huge.cs\"}", _config, _solution);

            Assert.That(script.IsRunnable, Is.False);
            Assert.That(script.ArgumentError, Does.Contain("bytes"));
            Assert.That(script.Code, Is.Null);
        }

        [TestCase("../outside.cs")]
        [TestCase("missing.cs")]
        [TestCase("outside.cs")]
        public void Prepare_SavedScriptOutsideScriptFolderOrMissing_IsRejected(string path)
        {
            PreparedScript script = _preparer.PrepareFromJson("{\"path\":\"" + path + "\"}", _config, _solution);

            Assert.That(script.IsRunnable, Is.False);
            Assert.That(script.ArgumentError, Is.Not.Null);
        }

        [Test]
        public void Prepare_NoScriptFolder_ReturnsArgumentError()
        {
            _config.ScriptFolder = string.Empty;

            PreparedScript script = _preparer.PrepareFromJson("{\"path\":\"count.cs\"}", _config, _solution);

            Assert.That(script.IsRunnable, Is.False);
            Assert.That(script.ArgumentError, Does.Contain("No saved scripts folder"));
        }

        [Test]
        public void Prepare_AbsoluteScriptFolder_WorksWithoutSolution()
        {
            string folder = Path.Combine(_root, "external");
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "external.cs"), "System.Console.WriteLine(2);");
            _config.ScriptFolder = folder;

            PreparedScript script = _preparer.PrepareFromJson("{\"path\":\"external.cs\"}", _config, null);

            Assert.That(script.IsRunnable, Is.True, Describe(script));
            Assert.That(script.Path, Is.EqualTo("external.cs"));
        }

        [Test]
        public void Prepare_AutoFolder_UsesTheFirstExistingPreset()
        {
            Directory.CreateDirectory(Path.Combine(_solution, ".claude", "scripts"));
            File.WriteAllText(Path.Combine(_solution, ".claude", "scripts", "claude.cs"), "System.Console.WriteLine(3);");
            Directory.CreateDirectory(Path.Combine(_solution, ".lmlocal", "scripts"));
            File.WriteAllText(Path.Combine(_solution, ".lmlocal", "scripts", "lm.cs"), "System.Console.WriteLine(4);");
            _config.ScriptFolder = ScriptsFolderPresets.Auto;

            PreparedScript script = _preparer.PrepareFromJson("{\"path\":\"lm.cs\"}", _config, _solution);

            Assert.That(script.IsRunnable, Is.True, Describe(script));
            Assert.That(script.Path, Is.EqualTo("lm.cs"));
        }

        [Test]
        public void Prepare_AutoFolder_WithoutAnyPresetFolder_ReturnsArgumentError()
        {
            _config.ScriptFolder = ScriptsFolderPresets.Auto;

            PreparedScript script = _preparer.PrepareFromJson("{\"path\":\"count.cs\"}", _config, _solution);

            Assert.That(script.IsRunnable, Is.False);
            Assert.That(script.ArgumentError, Does.Contain("auto"));
        }

        [TestCase("Script")]
        [TestCase(".lmlocal/scripts")]
        public void Prepare_SolutionFolderWithoutSolution_ReturnsArgumentError(string folder)
        {
            _config.ScriptFolder = folder;

            PreparedScript script = _preparer.PrepareFromJson("{\"path\":\"count.cs\"}", _config, null);

            Assert.That(script.IsRunnable, Is.False);
            Assert.That(script.ArgumentError, Does.Contain("open the solution"));
        }

        [Test]
        public void Prepare_ScriptFolderEscapingTheSolution_IsRejected()
        {
            _config.ScriptFolder = "../escape";

            PreparedScript script = _preparer.PrepareFromJson("{\"path\":\"count.cs\"}", _config, _solution);

            Assert.That(script.IsRunnable, Is.False);
            Assert.That(script.ArgumentError, Is.Not.Null);
        }

        [Test]
        public void Prepare_NotAllowedCode_ReportsLineAndSymbol()
        {
            PreparedScript script = _preparer.PrepareFromJson("{\"code\":\"int a = 1;\\nSystem.IO.File.Delete(\\\"x\\\");\"}", _config, _solution);

            Assert.That(script.IsRunnable, Is.False);
            Assert.That(script.NotAllowed, Is.Not.Empty);
            Assert.That(script.NotAllowed[0].Line, Is.EqualTo(2));

            RunCSharpScriptResponse response = script.ToFailureResponse();
            Assert.That(response.Success, Is.False);
            Assert.That(response.NotAllowed, Is.Not.Empty);
        }

        [Test]
        public void Prepare_CompileError_IsReturnedToTheModel()
        {
            PreparedScript script = _preparer.PrepareFromJson("{\"code\":\"int x = ;\"}", _config, _solution);

            RunCSharpScriptResponse response = script.ToFailureResponse();
            Assert.That(script.IsRunnable, Is.False);
            Assert.That(response.CompileErrors, Is.Not.Empty);
        }

        [Test]
        public void Prepare_SaveAs_ResolvesTheTargetInTheScriptFolder()
        {
            PreparedScript script = _preparer.PrepareFromJson("{\"code\":\"System.Console.WriteLine(1);\",\"save_as\":\"sub/new.cs\"}", _config, _solution);

            Assert.That(script.IsRunnable, Is.True, Describe(script));
            Assert.That(script.SaveAs, Is.EqualTo("sub/new.cs"));
            Assert.That(script.SaveAsFullPath, Is.EqualTo(Path.Combine(_solution, "Script", "sub", "new.cs")));
            Assert.That(script.SaveAsExists, Is.False);
        }

        [Test]
        public void Prepare_SaveAsExistingScript_IsMarkedAsReplaced()
        {
            PreparedScript script = _preparer.PrepareFromJson("{\"code\":\"System.Console.WriteLine(1);\",\"save_as\":\"count.cs\"}", _config, _solution);

            Assert.That(script.IsRunnable, Is.True, Describe(script));
            Assert.That(script.SaveAsExists, Is.True);
        }

        [TestCase("{\"path\":\"count.cs\",\"save_as\":\"copy.cs\"}")]
        [TestCase("{\"code\":\"int x = 1;\",\"save_as\":\"../escape.cs\"}")]
        [TestCase("{\"code\":\"int x = 1;\",\"save_as\":\"notes.txt\"}")]
        [TestCase("{\"code\":\"int x = 1;\",\"save_as\":\"C:/elsewhere/x.cs\"}")]
        [TestCase("{\"code\":\"int x = 1;\",\"save_as\":\"sub/\"}")]
        public void Prepare_BadSaveAs_IsRejectedBeforeTheRun(string json)
        {
            PreparedScript script = _preparer.PrepareFromJson(json, _config, _solution);

            Assert.That(script.IsRunnable, Is.False);
            Assert.That(script.ArgumentError, Is.Not.Null);
        }

        [Test]
        public void Prepare_SaveAsWithoutScriptFolder_IsRejected()
        {
            _config.ScriptFolder = string.Empty;

            PreparedScript script = _preparer.PrepareFromJson("{\"code\":\"int x = 1;\",\"save_as\":\"x.cs\"}", _config, _solution);

            Assert.That(script.ArgumentError, Does.Contain("No saved scripts folder"));
        }

        [Test]
        public void Prepare_SaveAsWithAutoAndNoFolderYet_TargetsTheFirstPreset()
        {
            _config.ScriptFolder = ScriptsFolderPresets.Auto;

            PreparedScript script = _preparer.PrepareFromJson("{\"code\":\"int x = 1;\",\"save_as\":\"x.cs\"}", _config, _solution);

            Assert.That(script.IsRunnable, Is.True, Describe(script));
            Assert.That(script.SaveAsFullPath, Is.EqualTo(Path.Combine(_solution, ".lmlocal", "scripts", "x.cs")));
        }
    }
}
