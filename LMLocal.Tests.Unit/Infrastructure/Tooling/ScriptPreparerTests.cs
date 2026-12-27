using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Scripting;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Implementations;
using LMLocal.Infrastructure.Tooling.Scripts;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Tooling
{
    /// <summary>Tests of <see cref="ScriptPreparer"/>: the actions of <c>csharp_script</c>, the header of a saved script, the values of a call and the answer for a script that cannot run.</summary>
    [TestFixture]
    public class ScriptPreparerTests
    {
        /// <summary>A script that may be saved: a header is required for every write.</summary>
        private const string HeaderCode = "/// <summary>Prints the arguments.</summary>\n/// <param name=\"text\" default=\"x\">Text.</param>\nSystem.Console.WriteLine(args.Length);";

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
            PreparedScript script = _preparer.Prepare(
                Call(ScriptPreparer.RunAction, code: "System.Console.WriteLine(1 + 1);", args: new[] { "a", "b" }),
                _config,
                _solution);

            Assert.That(script.IsRunnable, Is.True, Describe(script));
            Assert.That(script.Args, Is.EqualTo(new[] { "a", "b" }));
            Assert.That(script.Code, Does.Contain("WriteLine"));
            Assert.That(script.SaveOnly, Is.False);
        }

        [Test]
        public void PrepareFromJson_DateShapedArgument_StaysTheSentText()
        {
            const string date = "2026-12-15T12:00:00Z";

            PreparedScript script = _preparer.PrepareFromJson(
                "{\"action\":\"run\",\"code\":\"System.Console.WriteLine(1 + 1);\",\"args\":[\"" + date + "\"]}", _config, _solution);

            Assert.That(script.IsRunnable, Is.True, Describe(script));
            Assert.That(script.Args, Is.EqualTo(new[] { date }));
        }

        [TestCase("{}")]
        [TestCase("{\"action\":\"run\"}")]
        [TestCase("{\"action\":\"run\",\"code\":\"int x = 1;\",\"path\":\"count.cs\"}")]
        [TestCase("{\"action\":\"explode\",\"code\":\"int x = 1;\"}")]
        [TestCase("{\"action\":\"save\",\"code\":\"int x = 1;\"}")]
        [TestCase("{\"action\":\"save\",\"path\":\"x.cs\"}")]
        [TestCase("{\"code\":\"int x = 1;\"}")]
        [TestCase("not json")]
        public void Prepare_WithoutAUsableAction_ReturnsArgumentError(string json)
        {
            PreparedScript script = _preparer.PrepareFromJson(json, _config, _solution);

            Assert.That(script.IsRunnable, Is.False);
            Assert.That(script.Compilation, Is.Null, "nothing is compiled before the action and the fields are checked");
            Assert.That(script.ArgumentError, Is.Not.Null);
        }

        [Test]
        public void Prepare_RunWithBothSources_SuggestsRunAndSave()
        {
            PreparedScript script = _preparer.Prepare(Call(ScriptPreparer.RunAction, code: "int x = 1;", path: "count.cs"), _config, _solution);

            Assert.That(script.ArgumentError, Does.Contain("run_and_save"));
        }

        [Test]
        public void Prepare_MissingAction_NamesTheActions()
        {
            PreparedScript script = _preparer.Prepare(new Dictionary<string, object> { ["code"] = "int x = 1;" }, _config, _solution);

            Assert.That(script.ArgumentError, Does.Contain("'action' is required"));
            Assert.That(script.ArgumentError, Does.Contain(ScriptPreparer.RunAndSaveAction));
        }

        [Test]
        public void Prepare_LegacySaveAs_IsRefusedWithWhereItWent()
        {
            var parameters = Call(ScriptPreparer.RunAction, code: "int x = 1;");
            parameters["save_as"] = "x.cs";

            PreparedScript script = _preparer.Prepare(parameters, _config, _solution);

            Assert.That(script.ArgumentError, Does.Contain("run_and_save"));
        }

        [Test]
        public void Prepare_TooManyArgs_ReturnsArgumentError()
        {
            var args = new List<string>();
            for (int i = 0; i <= ScriptPreparer.MaxArgs; i++)
                args.Add("a" + i);

            PreparedScript script = _preparer.Prepare(Call(ScriptPreparer.RunAction, code: "int x = 1;", args: args), _config, _solution);

            Assert.That(script.ArgumentError, Does.Contain(ScriptPreparer.MaxArgs.ToString()));
        }

        [Test]
        public void Prepare_SavedScriptInScriptFolder_LoadsItsCode()
        {
            PreparedScript script = _preparer.Prepare(Call(ScriptPreparer.RunAction, path: "count.cs"), _config, _solution);

            Assert.That(script.ArgumentError, Is.Null);
            Assert.That(script.Code, Does.Contain("args.Length"));
            Assert.That(script.Path, Is.EqualTo("count.cs"));
            Assert.That(script.SaveAs, Is.Null);
        }

        [Test]
        public void Prepare_OlderScriptWithoutAHeader_KeepsTheOldArgumentHandling()
        {
            File.WriteAllText(Path.Combine(_solution, "Script", "old.cs"), "// Counts lines\nSystem.Console.WriteLine(args.Length);");

            PreparedScript script = _preparer.Prepare(
                Call(ScriptPreparer.RunAction, path: "old.cs", args: new[] { " a ", string.Empty, "b" }),
                _config,
                _solution);

            Assert.That(script.IsRunnable, Is.True, Describe(script));
            Assert.That(script.Args, Is.EqualTo(new[] { "a", "b" }), "a file without a header keeps the trimmed values and drops the empty positions");
        }

        [Test]
        public void Prepare_OlderScriptWithoutAHeader_TakesNumbersAndFlagsAsText()
        {
            File.WriteAllText(Path.Combine(_solution, "Script", "old.cs"), "// Counts lines\nSystem.Console.WriteLine(args.Length);");
            var parameters = Call(ScriptPreparer.RunAction, path: "old.cs");
            parameters["args"] = new JArray(5, true, 1.5);

            PreparedScript script = _preparer.Prepare(parameters, _config, _solution);

            Assert.That(script.IsRunnable, Is.True, Describe(script));
            Assert.That(script.Args, Is.EqualTo(new[] { "5", "True", "1.5" }));
        }

        [TestCase("[{\"a\":1}]")]
        [TestCase("[[\"a\"]]")]
        [TestCase("{}")]
        public void Prepare_OlderScriptWithoutAHeader_ObjectOrNestedArray_IsRejected(string args)
        {
            File.WriteAllText(Path.Combine(_solution, "Script", "old.cs"), "// Counts lines\nSystem.Console.WriteLine(args.Length);");
            var parameters = Call(ScriptPreparer.RunAction, path: "old.cs");
            parameters["args"] = JToken.Parse(args);

            PreparedScript script = _preparer.Prepare(parameters, _config, _solution);

            Assert.That(script.IsRunnable, Is.False);
            Assert.That(script.ArgumentError, Does.Contain("'args'"));
        }

        [Test]
        public void Prepare_SavedScriptWithHeader_MissingArgs_UsesTheDefaults()
        {
            File.WriteAllText(
                Path.Combine(_solution, "Script", "defaults.cs"), HeaderCode);

            foreach (object value in new object[] { null, JValue.CreateNull(), JValue.CreateUndefined() })
            {
                var parameters = Call(ScriptPreparer.RunAction, path: "defaults.cs");
                parameters["args"] = value;

                PreparedScript script = _preparer.Prepare(parameters, _config, _solution);

                Assert.That(script.ArgumentError, Is.Null, value == null ? "null" : ((JValue)value).Type.ToString());
            }
        }

        [TestCase("{}")]
        [TestCase("{\"a\":\"x\"}")]
        public void Prepare_SavedScriptWithHeader_ObjectArgs_IsRejected(string args)
        {
            File.WriteAllText(
                Path.Combine(_solution, "Script", "typed.cs"),
                "/// <summary>Prints a count.</summary>\n/// <param name=\"count\" type=\"integer\">A count.</param>\nSystem.Console.WriteLine(args.Length);");
            var parameters = Call(ScriptPreparer.RunAction, path: "typed.cs");
            parameters["args"] = JToken.Parse(args);

            PreparedScript script = _preparer.Prepare(parameters, _config, _solution);

            Assert.That(script.IsRunnable, Is.False);
            Assert.That(script.ArgumentError, Is.EqualTo("'args' must be an array of strings."));
        }

        [Test]
        public void Prepare_SavedScriptWithHeader_FillsTheDefaultsAndKeepsSpaces()
        {
            File.WriteAllText(
                Path.Combine(_solution, "Script", "greet.cs"),
                "/// <summary>Prints a greeting.</summary>\n" +
                "/// <param name=\"name\" type=\"solution-path\">A file.</param>\n" +
                "/// <param name=\"text\" default=\"hello\">Text.</param>\n" +
                "System.Console.WriteLine(args.Length);");

            PreparedScript script = _preparer.Prepare(
                Call(ScriptPreparer.RunAction, path: "greet.cs", args: new[] { " README.md " }),
                _config,
                _solution);

            Assert.That(script.IsRunnable, Is.True, Describe(script));
            Assert.That(script.Args, Is.EqualTo(new[] { " README.md ", "hello" }), "spaces are kept and the default fills the last position");
        }

        [Test]
        public void Prepare_SavedScriptWithHeader_BadValue_IsRejectedBeforeTheCard()
        {
            File.WriteAllText(
                Path.Combine(_solution, "Script", "typed.cs"),
                "/// <summary>Prints a count.</summary>\n" +
                "/// <param name=\"count\" type=\"integer\">A count.</param>\n" +
                "System.Console.WriteLine(args.Length);");

            PreparedScript script = _preparer.Prepare(Call(ScriptPreparer.RunAction, path: "typed.cs", args: new[] { "many" }), _config, _solution);

            Assert.That(script.IsRunnable, Is.False);
            Assert.That(script.ArgumentError, Does.Contain("must be an integer"));
            Assert.That(script.ArgumentError, Does.Contain("count: integer"));
        }

        [Test]
        public void Prepare_SavedScriptWithHeader_NumberArgument_IsRejectedAsNotAString()
        {
            File.WriteAllText(
                Path.Combine(_solution, "Script", "typed.cs"),
                "/// <summary>Prints a count.</summary>\n/// <param name=\"count\" type=\"integer\">A count.</param>\nSystem.Console.WriteLine(args.Length);");

            var parameters = Call(ScriptPreparer.RunAction, path: "typed.cs");
            parameters["args"] = new List<object> { 42 };

            PreparedScript script = _preparer.Prepare(parameters, _config, _solution);

            Assert.That(script.IsRunnable, Is.False);
            Assert.That(script.ArgumentError, Does.Contain("must be a string"));
        }

        [Test]
        public void PrepareForRun_SavedScriptChangedAfterTheCheck_IsRefused()
        {
            string json = "{\"action\":\"run\",\"path\":\"count.cs\"}";
            PreparedScript checkedScript = _preparer.PrepareForApproval(json, _config, _solution);
            File.WriteAllText(Path.Combine(_solution, "Script", "count.cs"), "System.Console.WriteLine(42);");

            PreparedScript run = _preparer.PrepareForRun(Call(ScriptPreparer.RunAction, path: "count.cs"), _config, _solution);

            Assert.That(checkedScript.IsRunnable, Is.True);
            Assert.That(run.IsRunnable, Is.False);
            Assert.That(run.ArgumentError, Does.Contain("changed after it was checked"));
        }

        [Test]
        public void PrepareForRun_SavedScriptUnchanged_Runs()
        {
            _preparer.PrepareForApproval("{\"action\":\"run\",\"path\":\"count.cs\"}", _config, _solution);

            PreparedScript run = _preparer.PrepareForRun(Call(ScriptPreparer.RunAction, path: "count.cs"), _config, _solution);

            Assert.That(run.IsRunnable, Is.True, Describe(run));
        }

        [Test]
        public void PrepareForRun_TheCheckIsUsedOnce()
        {
            _preparer.PrepareForApproval("{\"action\":\"run\",\"path\":\"count.cs\"}", _config, _solution);
            _preparer.PrepareForRun(Call(ScriptPreparer.RunAction, path: "count.cs"), _config, _solution);
            File.WriteAllText(Path.Combine(_solution, "Script", "count.cs"), "System.Console.WriteLine(42);");

            PreparedScript later = _preparer.PrepareForRun(Call(ScriptPreparer.RunAction, path: "count.cs"), _config, _solution);

            Assert.That(later.IsRunnable, Is.True, "a run without its own check reads the file as it is now");
        }

        [TestCase("BaseUrl")]
        [TestCase("ModelId")]
        [TestCase("ProviderType")]
        [TestCase("SwitchedOn")]
        public void PrepareForRun_ScriptModelChangedAfterTheCheck_IsRefused(string change)
        {
            const string code = "System.Console.WriteLine(1);";
            ScriptsConfigFile atRun = WithModel();
            if (change == "BaseUrl") atRun.Model.BaseUrl = "http://other:1234";
            if (change == "ModelId") atRun.Model.ModelId = "other";
            if (change == "ProviderType") atRun.Model.ProviderType = "openai";
            ScriptsConfigFile atCheck = WithModel();
            atCheck.EnableModelCalls = change != "SwitchedOn";

            _preparer.PrepareForApproval("{\"action\":\"run\",\"code\":\"" + code + "\"}", atCheck, _solution);
            PreparedScript run = _preparer.PrepareForRun(Call(ScriptPreparer.RunAction, code: code), atRun, _solution);

            Assert.That(run.IsRunnable, Is.False);
            Assert.That(run.ArgumentError, Does.Contain("script model"));
        }

        [Test]
        public void PrepareForRun_OnlyTheKeyChanged_Runs()
        {
            const string code = "System.Console.WriteLine(1);";
            ScriptsConfigFile atRun = WithModel();
            atRun.Model.ApiKey = "sk-renewed";

            _preparer.PrepareForApproval("{\"action\":\"run\",\"code\":\"" + code + "\"}", WithModel(), _solution);
            PreparedScript run = _preparer.PrepareForRun(Call(ScriptPreparer.RunAction, code: code), atRun, _solution);

            Assert.That(run.IsRunnable, Is.True, Describe(run));
        }

        private static ScriptsConfigFile WithModel()
        {
            ScriptsConfigFile config = ScriptsConfigFile.CreateDefault();
            config.ScriptFolder = "Script";
            config.EnableModelCalls = true;
            config.Model = new ScriptsModelConfig { ProviderType = "lmstudio", BaseUrl = "http://localhost:1234", ApiKey = "sk-script", ModelId = "gemma4" };
            return config;
        }

        [Test]
        public void Prepare_SavedScriptFileFarOverTheLimit_IsRefusedBeforeReading()
        {
            File.WriteAllText(Path.Combine(_solution, "Script", "huge.cs"), new string('/', ScriptCompiler.MaxCodeLength * 3 + 10));

            PreparedScript script = _preparer.Prepare(Call(ScriptPreparer.RunAction, path: "huge.cs"), _config, _solution);

            Assert.That(script.IsRunnable, Is.False);
            Assert.That(script.ArgumentError, Does.Contain("bytes"));
            Assert.That(script.Code, Is.Null);
        }

        [TestCase("../outside.cs")]
        [TestCase("missing.cs")]
        [TestCase("outside.cs")]
        public void Prepare_SavedScriptOutsideScriptFolderOrMissing_IsRejected(string path)
        {
            PreparedScript script = _preparer.Prepare(Call(ScriptPreparer.RunAction, path: path), _config, _solution);

            Assert.That(script.IsRunnable, Is.False);
            Assert.That(script.ArgumentError, Is.Not.Null);
        }

        [Test]
        public void Prepare_NoScriptFolder_ReturnsArgumentError()
        {
            _config.ScriptFolder = string.Empty;

            PreparedScript script = _preparer.Prepare(Call(ScriptPreparer.RunAction, path: "count.cs"), _config, _solution);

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

            PreparedScript script = _preparer.Prepare(Call(ScriptPreparer.RunAction, path: "external.cs"), _config, null);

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

            PreparedScript script = _preparer.Prepare(Call(ScriptPreparer.RunAction, path: "lm.cs"), _config, _solution);

            Assert.That(script.IsRunnable, Is.True, Describe(script));
            Assert.That(script.Path, Is.EqualTo("lm.cs"));
        }

        [Test]
        public void Prepare_AutoFolder_WithoutAnyPresetFolder_ReturnsArgumentError()
        {
            _config.ScriptFolder = ScriptsFolderPresets.Auto;

            PreparedScript script = _preparer.Prepare(Call(ScriptPreparer.RunAction, path: "count.cs"), _config, _solution);

            Assert.That(script.IsRunnable, Is.False);
            Assert.That(script.ArgumentError, Does.Contain("auto"));
        }

        [TestCase("Script")]
        [TestCase(".lmlocal/scripts")]
        public void Prepare_SolutionFolderWithoutSolution_ReturnsArgumentError(string folder)
        {
            _config.ScriptFolder = folder;

            PreparedScript script = _preparer.Prepare(Call(ScriptPreparer.RunAction, path: "count.cs"), _config, null);

            Assert.That(script.IsRunnable, Is.False);
            Assert.That(script.ArgumentError, Does.Contain("open the solution or folder"));
        }

        [Test]
        public void Prepare_ScriptFolderEscapingTheSolution_IsRejected()
        {
            _config.ScriptFolder = "../escape";

            PreparedScript script = _preparer.Prepare(Call(ScriptPreparer.RunAction, path: "count.cs"), _config, _solution);

            Assert.That(script.IsRunnable, Is.False);
            Assert.That(script.ArgumentError, Is.Not.Null);
        }

        [Test]
        public void Prepare_NotAllowedCode_ReportsLineAndSymbol()
        {
            PreparedScript script = _preparer.Prepare(
                Call(ScriptPreparer.RunAction, code: "int a = 1;\nSystem.IO.File.Delete(\"x\");"),
                _config,
                _solution);

            Assert.That(script.IsRunnable, Is.False);
            Assert.That(script.NotAllowed, Is.Not.Empty);
            Assert.That(script.NotAllowed[0].Line, Is.EqualTo(2));

            RunCSharpScriptResponse response = script.ToFailureResponse();
            Assert.That(response.Success, Is.False);
            Assert.That(response.Action, Is.EqualTo(ScriptPreparer.RunAction));
            Assert.That(response.NotAllowed, Is.Not.Empty);
        }

        [Test]
        public void Prepare_CompileError_IsReturnedToTheModel()
        {
            PreparedScript script = _preparer.Prepare(Call(ScriptPreparer.RunAction, code: "int x = ;"), _config, _solution);

            RunCSharpScriptResponse response = script.ToFailureResponse();
            Assert.That(script.IsRunnable, Is.False);
            Assert.That(response.CompileErrors, Is.Not.Empty);
        }

        [Test]
        public void Prepare_RunAndSave_ResolvesTheDestinationInTheScriptFolder()
        {
            PreparedScript script = _preparer.Prepare(
                Call(ScriptPreparer.RunAndSaveAction, code: HeaderCode, path: "sub/new.cs"),
                _config,
                _solution);

            Assert.That(script.IsRunnable, Is.True, Describe(script));
            Assert.That(script.SaveAs, Is.EqualTo("sub/new.cs"));
            Assert.That(script.SaveAsFullPath, Is.EqualTo(Path.Combine(_solution, "Script", "sub", "new.cs")));
            Assert.That(script.SaveAsExists, Is.False);
            Assert.That(script.SaveOnly, Is.False);
        }

        [Test]
        public void Prepare_RunAndSaveExistingScript_IsMarkedAsReplaced()
        {
            PreparedScript script = _preparer.Prepare(Call(ScriptPreparer.RunAndSaveAction, code: HeaderCode, path: "count.cs"), _config, _solution);

            Assert.That(script.IsRunnable, Is.True, Describe(script));
            Assert.That(script.SaveAsExists, Is.True);
            Assert.That(ScriptToolPreflight.DescribeSave(script), Is.EqualTo("Replaces the existing file 'count.cs'."), "the card warns before a file is replaced");
        }

        [Test]
        public void CardNote_NamesANewFileAndNothingForARun()
        {
            PreparedScript created = _preparer.Prepare(Call(ScriptPreparer.SaveAction, code: HeaderCode, path: "new.cs"), _config, _solution);
            PreparedScript run = _preparer.Prepare(Call(ScriptPreparer.RunAction, code: HeaderCode), _config, _solution);

            Assert.That(ScriptToolPreflight.DescribeSave(created), Is.EqualTo("Creates the new file 'new.cs'."));
            Assert.That(ScriptToolPreflight.DescribeSave(run), Is.Null);
        }

        [Test]
        public void Prepare_Save_ChecksAndWritesWithoutRequiringArguments()
        {
            PreparedScript script = _preparer.Prepare(Call(ScriptPreparer.SaveAction, code: HeaderCode, path: "new.cs"), _config, _solution);

            Assert.That(script.IsRunnable, Is.True, Describe(script));
            Assert.That(script.SaveOnly, Is.True);
            Assert.That(script.SaveAs, Is.EqualTo("new.cs"));
            Assert.That(script.Args, Is.Empty);
            Assert.That(script.Path, Is.Null, "the destination of a save is SaveAs, not the source path");
        }

        [Test]
        public void Prepare_SaveWithoutAHeader_IsRejected()
        {
            PreparedScript script = _preparer.Prepare(Call(ScriptPreparer.SaveAction, code: "int x = 1;", path: "new.cs"), _config, _solution);

            Assert.That(script.IsRunnable, Is.False);
            Assert.That(script.ArgumentError, Does.Contain("no header"));
            Assert.That(script.ArgumentError, Does.Contain("authoring"));
        }

        [Test]
        public void Prepare_SavedScriptWithADamagedHeader_IsRejectedWithItsLine()
        {
            PreparedScript script = _preparer.Prepare(
                Call(ScriptPreparer.SaveAction, code: "/// <summary>\n/// <param name=\"a\" type=\"number\">A.</param>\nint x = 1;", path: "new.cs"),
                _config,
                _solution);

            Assert.That(script.IsRunnable, Is.False);
            Assert.That(script.ArgumentError, Does.Contain("new.cs"));
            Assert.That(script.ArgumentError, Does.Contain("line 2"));
        }

        [Test]
        public void Prepare_SaveWithArgs_IsRejected()
        {
            PreparedScript script = _preparer.Prepare(
                Call(ScriptPreparer.SaveAction, code: HeaderCode, path: "new.cs", args: new[] { "a" }),
                _config,
                _solution);

            Assert.That(script.IsRunnable, Is.False);
            Assert.That(script.ArgumentError, Does.Contain("'args'"));
        }

        [Test]
        public void Prepare_SaveWithAnEmptyArgsArray_IsAccepted()
        {
            var parameters = Call(ScriptPreparer.SaveAction, code: HeaderCode, path: "new.cs");
            parameters[ScriptPreparer.ArgsParameter] = new List<string>();

            PreparedScript script = _preparer.Prepare(parameters, _config, _solution);

            Assert.That(script.IsRunnable, Is.True, Describe(script));
            Assert.That(script.SaveOnly, Is.True);
        }

        [TestCase("{\"action\":\"run_and_save\",\"code\":\"int x = 1;\",\"path\":\"../escape.cs\"}")]
        [TestCase("{\"action\":\"run_and_save\",\"code\":\"int x = 1;\",\"path\":\"notes.txt\"}")]
        [TestCase("{\"action\":\"run_and_save\",\"code\":\"int x = 1;\",\"path\":\"C:/elsewhere/x.cs\"}")]
        [TestCase("{\"action\":\"run_and_save\",\"code\":\"int x = 1;\",\"path\":\"sub/\"}")]
        [TestCase("{\"action\":\"run_and_save\",\"code\":\"int x = 1;\"}")]
        [TestCase("{\"action\":\"run_and_save\",\"path\":\"copy.cs\"}")]
        public void Prepare_BadDestination_IsRejectedBeforeTheRun(string json)
        {
            PreparedScript script = _preparer.PrepareFromJson(json, _config, _solution);

            Assert.That(script.IsRunnable, Is.False);
            Assert.That(script.ArgumentError, Is.Not.Null);
        }

        [Test]
        public void Prepare_SaveWithoutScriptFolder_IsRejected()
        {
            _config.ScriptFolder = string.Empty;

            PreparedScript script = _preparer.Prepare(Call(ScriptPreparer.SaveAction, code: HeaderCode, path: "x.cs"), _config, _solution);

            Assert.That(script.ArgumentError, Does.Contain("No saved scripts folder"));
        }

        [Test]
        public void Prepare_SaveWithAutoAndNoFolderYet_TargetsTheFirstPreset()
        {
            _config.ScriptFolder = ScriptsFolderPresets.Auto;

            PreparedScript script = _preparer.Prepare(Call(ScriptPreparer.SaveAction, code: HeaderCode, path: "x.cs"), _config, _solution);

            Assert.That(script.IsRunnable, Is.True, Describe(script));
            Assert.That(script.SaveAsFullPath, Is.EqualTo(Path.Combine(_solution, ".lmlocal", "scripts", "x.cs")));
        }

        private static Dictionary<string, object> Call(string action, string code = null, string path = null, IEnumerable<string> args = null)
        {
            var parameters = new Dictionary<string, object> { [ScriptPreparer.ActionParameter] = action };

            if (code != null)
                parameters[ScriptPreparer.CodeParameter] = code;

            if (path != null)
                parameters[ScriptPreparer.PathParameter] = path;

            if (args != null)
                parameters[ScriptPreparer.ArgsParameter] = args.ToList();

            return parameters;
        }

        private static string Describe(PreparedScript script)
        {
            RunCSharpScriptResponse failure = script.ToFailureResponse();
            return failure.ErrorMessage + " " +
                   string.Join("; ", (failure.CompileErrors ?? new List<RunCSharpScriptResponse.LineMessage>()).Select(e => e.Line + ": " + e.Message)) + " " +
                   string.Join("; ", (failure.NotAllowed ?? new List<RunCSharpScriptResponse.LineSymbol>()).Select(n => n.Line + ": " + n.Symbol));
        }
    }
}
