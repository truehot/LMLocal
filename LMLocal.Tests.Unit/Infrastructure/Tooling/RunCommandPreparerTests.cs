using System.Collections.Generic;
using System.IO;
using LMLocal.Infrastructure.Tooling.ConsoleCommands;
using LMLocal.Tests.Unit.Infrastructure.Tooling.BuiltInVs.Common.Python;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Tooling
{
    /// <summary>The arguments of <c>run_command</c> before anything runs: the program, the raw argument list, the folder and the executable found for it.</summary>
    [TestFixture]
    public class RunCommandPreparerTests
    {
        private const string DotnetPath = @"C:\tools\dotnet\dotnet.exe";

        private static RunCommandPreparer Preparer(string dotnet = DotnetPath, string node = null)
        {
            return new RunCommandPreparer(name => name == "node.exe" ? node : dotnet);
        }

        private static Dictionary<string, object> Parameters(string program, params object[] args)
        {
            var parameters = new Dictionary<string, object> { ["program"] = program };
            if (args != null)
                parameters["args"] = new List<object>(args);
            return parameters;
        }

        [Test]
        public void MissingProgram_IsRejected()
        {
            PreparedCommand prepared = Preparer().Prepare(new Dictionary<string, object>(), Path.GetTempPath());

            Assert.That(prepared.IsValid, Is.False);
            Assert.That(prepared.Error, Does.Contain("'program'"));
        }

        [Test]
        public void UnknownProgram_IsRejected()
        {
            PreparedCommand prepared = Preparer().Prepare(Parameters("git", "status"), Path.GetTempPath());

            Assert.That(prepared.IsValid, Is.False);
            Assert.That(prepared.Error, Does.Contain("'git'"));
            Assert.That(prepared.Error, Does.Contain("dotnet"));
        }

        [Test]
        public void ArgsAsString_IsRejected()
        {
            var parameters = new Dictionary<string, object> { ["program"] = "dotnet", ["args"] = "build" };

            PreparedCommand prepared = Preparer().Prepare(parameters, Path.GetTempPath());

            Assert.That(prepared.IsValid, Is.False);
            Assert.That(prepared.Error, Does.Contain("array"));
        }

        [Test]
        public void EmptyArgument_IsKept()
        {
            using (var folder = new TempFolder())
            {
                PreparedCommand prepared = Preparer().Prepare(Parameters("dotnet", "", "build", "a b"), folder.Path);

                Assert.That(prepared.IsValid, Is.True);
                Assert.That(prepared.Arguments, Is.EqualTo(new[] { "", "build", "a b" }));
                Assert.That(prepared.ProcessArguments, Is.EqualTo(new[] { "", "build", "a b" }));
                Assert.That(prepared.DisplayCommand, Is.EqualTo("dotnet \"\" build \"a b\""));
            }
        }

        [Test]
        public void MoreThan64Arguments_IsRejected()
        {
            using (var folder = new TempFolder())
            {
                var arguments = new List<object>();
                for (int i = 0; i < 65; i++)
                    arguments.Add(i.ToString());

                var parameters = new Dictionary<string, object> { ["program"] = "dotnet", ["args"] = arguments };

                PreparedCommand prepared = Preparer().Prepare(parameters, folder.Path);

                Assert.That(prepared.IsValid, Is.False);
                Assert.That(prepared.Error, Does.Contain("64"));
            }
        }

        [Test]
        public void WorkingDirectory_DefaultsToTheRoot()
        {
            using (var folder = new TempFolder())
            {
                PreparedCommand prepared = Preparer().Prepare(Parameters("dotnet", "build"), folder.Path);

                Assert.That(prepared.IsValid, Is.True);
                Assert.That(prepared.WorkingDirectory, Is.EqualTo(folder.Path));
            }
        }

        [Test]
        public void RelativeWorkingDirectory_IsCountedFromTheRoot()
        {
            using (var folder = new TempFolder())
            {
                string web = Path.Combine(folder.Path, "web");
                Directory.CreateDirectory(web);

                var parameters = Parameters("dotnet", "build");
                parameters["working_directory"] = "web";

                PreparedCommand prepared = Preparer().Prepare(parameters, folder.Path);

                Assert.That(prepared.IsValid, Is.True);
                Assert.That(prepared.WorkingDirectory, Is.EqualTo(Path.GetFullPath(web)));
            }
        }

        [Test]
        public void WorkingDirectory_TrailingSeparator_IsDropped()
        {
            using (var folder = new TempFolder())
            {
                var parameters = Parameters("dotnet", "build");
                parameters["working_directory"] = folder.Path + "\\";

                PreparedCommand prepared = Preparer().Prepare(parameters, folder.Path);

                Assert.That(prepared.IsValid, Is.True);
                Assert.That(prepared.WorkingDirectory, Is.EqualTo(folder.Path));
            }
        }

        [Test]
        public void WorkingDirectory_DriveRoot_KeepsItsSeparator()
        {
            using (var folder = new TempFolder())
            {
                string root = Path.GetPathRoot(folder.Path);
                var parameters = Parameters("dotnet", "build");
                parameters["working_directory"] = root;

                PreparedCommand prepared = Preparer().Prepare(parameters, folder.Path);

                Assert.That(prepared.IsValid, Is.True);
                Assert.That(prepared.WorkingDirectory, Is.EqualTo(root));
            }
        }

        [Test]
        public void AbsoluteWorkingDirectory_IsUsedAsItIs()
        {
            using (var folder = new TempFolder())
            using (var other = new TempFolder())
            {
                var parameters = Parameters("dotnet", "build");
                parameters["working_directory"] = other.Path;

                PreparedCommand prepared = Preparer().Prepare(parameters, folder.Path);

                Assert.That(prepared.IsValid, Is.True);
                Assert.That(prepared.WorkingDirectory, Is.EqualTo(Path.GetFullPath(other.Path)));
            }
        }

        [Test]
        public void MissingWorkingDirectory_IsRejected()
        {
            using (var folder = new TempFolder())
            {
                var parameters = Parameters("dotnet", "build");
                parameters["working_directory"] = "missing";

                PreparedCommand prepared = Preparer().Prepare(parameters, folder.Path);

                Assert.That(prepared.IsValid, Is.False);
                Assert.That(prepared.Error, Does.Contain("does not exist"));
            }
        }

        [Test]
        public void Dotnet_UsesDotnetFromPath()
        {
            using (var folder = new TempFolder())
            {
                PreparedCommand prepared = Preparer().Prepare(Parameters("dotnet", "format"), folder.Path);

                Assert.That(prepared.IsValid, Is.True);
                Assert.That(prepared.ExecutablePath, Is.EqualTo(DotnetPath));
                Assert.That(prepared.ProcessArguments, Is.EqualTo(new[] { "format" }));
                Assert.That(prepared.Note, Is.Null);
            }
        }

        [Test]
        public void Dotnet_MissingFromPath_IsRejected()
        {
            using (var folder = new TempFolder())
            {
                PreparedCommand prepared = new RunCommandPreparer(name => null).Prepare(Parameters("dotnet", "format"), folder.Path);

                Assert.That(prepared.IsValid, Is.False);
                Assert.That(prepared.Error, Does.Contain("dotnet.exe"));
            }
        }

        [Test]
        public void Npm_RunsNodeWithTheNpmScript()
        {
            using (var folder = new TempFolder())
            {
                string node = folder.CreateFile("nodejs\\node.exe");
                string cli = folder.CreateFile("nodejs\\node_modules\\npm\\bin\\npm-cli.js");

                PreparedCommand prepared = Preparer(node: node).Prepare(Parameters("npm", "install"), folder.Path);

                Assert.That(prepared.IsValid, Is.True);
                Assert.That(prepared.ExecutablePath, Is.EqualTo(node));
                Assert.That(prepared.ProcessArguments, Is.EqualTo(new[] { cli, "install" }));
                Assert.That(prepared.DisplayCommand, Is.EqualTo("npm install"));
                Assert.That(prepared.Note, Is.Null);
            }
        }

        [Test]
        public void Npx_UsesTheNpxScriptAndAddsTheNote()
        {
            using (var folder = new TempFolder())
            {
                string node = folder.CreateFile("nodejs\\node.exe");
                string cli = folder.CreateFile("nodejs\\node_modules\\npm\\bin\\npx-cli.js");

                PreparedCommand prepared = Preparer(node: node).Prepare(Parameters("npx", "eslint", "src", "--fix"), folder.Path);

                Assert.That(prepared.IsValid, Is.True);
                Assert.That(prepared.ExecutablePath, Is.EqualTo(node));
                Assert.That(prepared.ProcessArguments, Is.EqualTo(new[] { cli, "eslint", "src", "--fix" }));
                Assert.That(prepared.DisplayCommand, Is.EqualTo("npx eslint src --fix"));
                Assert.That(prepared.Note, Is.EqualTo(RunCommandPreparer.NpxNote));
            }
        }

        [TestCase(true, "exec", "eslint")]
        [TestCase(true, "x", "eslint")]
        [TestCase(true, "--prefix", "web", "exec", "eslint")]
        [TestCase(false, "run", "build")]
        [TestCase(true, "exe", "eslint")]
        [TestCase(false, "run", "x")]
        [TestCase(false, "run", "tool", "--", "exec")]
        public void Npm_ExecAddsTheDownloadNote(bool expectsNote, params string[] args)
        {
            using (var folder = new TempFolder())
            {
                string node = folder.CreateFile("nodejs\\node.exe");
                folder.CreateFile("nodejs\\node_modules\\npm\\bin\\npm-cli.js");

                PreparedCommand prepared = Preparer(node: node).Prepare(Parameters("npm", args), folder.Path);

                Assert.That(prepared.IsValid, Is.True);
                Assert.That(prepared.Note, Is.EqualTo(expectsNote ? RunCommandPreparer.NpmExecNote : null));
            }
        }

        [TestCase(true, "init", "vite")]
        [TestCase(true, "create", "vite@latest", "my-app")]
        [TestCase(true, "innit", "vite")]
        [TestCase(true, "cr", "vite")]
        [TestCase(true, "init", "--", "vite")]
        [TestCase(true, "--loglevel", "warn", "init", "vite")]
        [TestCase(false, "init")]
        [TestCase(false, "init", "-y")]
        [TestCase(false, "run", "create", "page")]
        public void Npm_InitWithANameAddsTheDownloadNote(bool expectsNote, params string[] args)
        {
            using (var folder = new TempFolder())
            {
                string node = folder.CreateFile("nodejs\\node.exe");
                folder.CreateFile("nodejs\\node_modules\\npm\\bin\\npm-cli.js");

                PreparedCommand prepared = Preparer(node: node).Prepare(Parameters("npm", args), folder.Path);

                Assert.That(prepared.Note, Is.EqualTo(expectsNote ? RunCommandPreparer.NpmInitNote : null));
            }
        }

        [Test]
        public void DisplayCommand_ShowsHiddenCharactersAsCodes()
        {
            var expected = new Dictionary<string, string>
            {
                ["a\nb"] = "\"a\\u000Ab\"",
                ["a\u202Eb"] = "a\\u202Eb",
                ["a\u200Bb"] = "a\\u200Bb",
                ["a\u00A0b"] = "a\\u00A0b",
                ["a\uD800"] = "a\\uD800",
                ["\uD83D\uDE00"] = "\uD83D\uDE00",
                ["\u043F\u0440\u0438"] = "\u043F\u0440\u0438"
            };

            using (var folder = new TempFolder())
            {
                foreach (KeyValuePair<string, string> pair in expected)
                {
                    PreparedCommand prepared = Preparer().Prepare(Parameters("dotnet", pair.Key), folder.Path);

                    Assert.That(prepared.DisplayCommand, Is.EqualTo("dotnet " + pair.Value));
                    Assert.That(prepared.ProcessArguments, Is.EqualTo(new[] { pair.Key }), "only the card shows the codes");
                }
            }
        }

        [Test]
        public void Npm_MissingScriptNextToNode_IsRejected()
        {
            using (var folder = new TempFolder())
            {
                string node = folder.CreateFile("nodejs/node.exe");

                PreparedCommand prepared = Preparer(node: node).Prepare(Parameters("npm", "install"), folder.Path);

                Assert.That(prepared.IsValid, Is.False);
                Assert.That(prepared.Error, Does.Contain("npm-cli.js"));
            }
        }

        [Test]
        public void Npm_MissingNode_IsRejected()
        {
            using (var folder = new TempFolder())
            {
                PreparedCommand prepared = Preparer(node: null).Prepare(Parameters("npm", "install"), folder.Path);

                Assert.That(prepared.IsValid, Is.False);
                Assert.That(prepared.Error, Does.Contain("node.exe"));
            }
        }
    }
}
