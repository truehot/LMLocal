using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Python;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Tooling.BuiltInVs.Common.Python
{
    /// <summary>
    /// Search order of the interpreter: a virtual environment of the solution wins over PATH, the Microsoft Store
    /// shim is skipped, and only an interpreter that answers <c>--version</c> with 3.8+ is accepted.
    /// </summary>
    [TestFixture]
    public class PythonExecutableLocatorTests
    {
        private TempFolder _folder;
        private FakePythonProcessRunner _runner;

        [SetUp]
        public void SetUp()
        {
            _folder = new TempFolder();
            _runner = new FakePythonProcessRunner();
            _runner.Handler = invocation => new PythonProcessResult
            {
                ExitCode = 0,
                StdOut = "Python " + VersionFor(invocation.ExecutablePath)
            };
        }

        [TearDown]
        public void TearDown()
        {
            _folder.Dispose();
        }

        [Test]
        public void TryLocate_VenvOfTheProject_WinsOverPath()
        {
            string venvPython = _folder.CreateFile(Path.Combine(".venv", "Scripts", "python.exe"));
            string pathPython = _folder.CreateFile(Path.Combine("Python313", "python.exe"));

            var locator = CreateLocator(pathCandidates: new[] { pathPython }, versions: new Dictionary<string, string>
            {
                [venvPython] = "3.12.1",
                [pathPython] = "3.13.15"
            });

            PythonExecutable executable;
            string error;
            Assert.That(locator.TryLocate(_folder.Path, null, null, out executable, out error), Is.True, error);
            Assert.That(executable.ExecutablePath, Is.EqualTo(venvPython));
            Assert.That(executable.Source, Is.EqualTo(PythonExecutable.VenvSource));
            Assert.That(executable.DisplayVersion, Is.EqualTo("3.12.1"));
        }

        [Test]
        public void TryLocate_VenvFolderOrder_IsDotVenvThenVenvThenEnv()
        {
            string envPython = _folder.CreateFile(Path.Combine("env", "Scripts", "python.exe"));
            string venvPython = _folder.CreateFile(Path.Combine("venv", "Scripts", "python.exe"));

            var locator = CreateLocator();

            PythonExecutable executable;
            string error;
            Assert.That(locator.TryLocate(_folder.Path, null, null, out executable, out error), Is.True, error);
            Assert.That(executable.ExecutablePath, Is.EqualTo(venvPython), "venv comes before env");

            File.Delete(venvPython);
            Assert.That(locator.TryLocate(_folder.Path, null, null, out executable, out error), Is.True, error);
            Assert.That(executable.ExecutablePath, Is.EqualTo(envPython));
        }

        [Test]
        public void TryLocate_InterpreterOfTheProjectFile_IsUsedWithoutVenv()
        {
            string projectPython = _folder.CreateFile(Path.Combine("tools", "python.exe"));
            string pyproj = _folder.CreateFile("app.pyproj",
                "<Project><PropertyGroup><InterpreterPath>tools\\python.exe</InterpreterPath></PropertyGroup></Project>");

            var locator = CreateLocator();

            PythonExecutable executable;
            string error;
            Assert.That(locator.TryLocate(_folder.Path, null, pyproj, out executable, out error), Is.True, error);
            Assert.That(executable.ExecutablePath, Is.EqualTo(projectPython));
            Assert.That(executable.Source, Is.EqualTo(PythonExecutable.PyProjectSource));
        }

        [Test]
        public void TryLocate_GlobalInterpreterIdIsNotTreatedAsAPath()
        {
            string pyproj = _folder.CreateFile("app.pyproj",
                "<Project><PropertyGroup><InterpreterId>Global|PythonCore|3.13-64</InterpreterId></PropertyGroup></Project>");
            string pathPython = _folder.CreateFile(Path.Combine("Python313", "python.exe"));

            var locator = CreateLocator(pathCandidates: new[] { pathPython });

            PythonExecutable executable;
            string error;
            Assert.That(locator.TryLocate(null, null, pyproj, out executable, out error), Is.True, error);
            Assert.That(executable.ExecutablePath, Is.EqualTo(pathPython));
        }

        [Test]
        public void TryLocate_StoreAliasInPath_IsSkippedInFavourOfTheRealInstallation()
        {
            string storePython = _folder.CreateFile(Path.Combine("Microsoft", "WindowsApps", "python.exe"));
            string realPython = _folder.CreateFile(Path.Combine("Python313", "python.exe"));

            var locator = CreateLocator(
                pathCandidates: new[] { storePython, realPython },
                versions: new Dictionary<string, string> { [storePython] = "3.13.15", [realPython] = "3.13.15" });

            PythonExecutable executable;
            string error;
            Assert.That(locator.TryLocate(null, null, null, out executable, out error), Is.True, error);
            Assert.That(executable.ExecutablePath, Is.EqualTo(realPython));
            Assert.That(executable.Source, Is.EqualTo(PythonExecutable.PathSource));
        }

        [Test]
        public void TryLocate_StandardInstallation_IsUsedWhenPathHasNothing()
        {
            string standardPython = _folder.CreateFile(Path.Combine("Programs", "Python", "Python313", "python.exe"));

            var locator = CreateLocator(standardCandidates: new[] { standardPython });

            PythonExecutable executable;
            string error;
            Assert.That(locator.TryLocate(null, null, null, out executable, out error), Is.True, error);
            Assert.That(executable.ExecutablePath, Is.EqualTo(standardPython));
            Assert.That(executable.Source, Is.EqualTo(PythonExecutable.StandardDirectorySource));
        }

        [Test]
        public void TryLocate_Launcher_IsUsedWithTheThreePrefixArgument()
        {
            string launcher = _folder.CreateFile("py.exe");

            var locator = CreateLocator(launcherCandidates: new[] { launcher });

            PythonExecutable executable;
            string error;
            Assert.That(locator.TryLocate(null, null, null, out executable, out error), Is.True, error);
            Assert.That(executable.ExecutablePath, Is.EqualTo(launcher));
            Assert.That(executable.PrefixArgs, Is.EqualTo(new[] { "-3" }));
            Assert.That(executable.Source, Is.EqualTo(PythonExecutable.PyLauncherSource));
        }

        [Test]
        public void TryLocate_TooOldInterpreter_IsRejectedAndTheNextCandidateIsUsed()
        {
            string oldPython = _folder.CreateFile(Path.Combine("Python27", "python.exe"));
            string newPython = _folder.CreateFile(Path.Combine("Python313", "python.exe"));

            var locator = CreateLocator(
                pathCandidates: new[] { oldPython, newPython },
                versions: new Dictionary<string, string> { [oldPython] = "2.7.18", [newPython] = "3.13.15" });

            PythonExecutable executable;
            string error;
            Assert.That(locator.TryLocate(null, null, null, out executable, out error), Is.True, error);
            Assert.That(executable.ExecutablePath, Is.EqualTo(newPython));
        }

        [Test]
        public void TryLocate_NoInterpreter_ReportsTheMissingOne()
        {
            var locator = CreateLocator();

            PythonExecutable executable;
            string error;
            Assert.That(locator.TryLocate(null, null, null, out executable, out error), Is.False);
            Assert.That(executable, Is.Null);
            Assert.That(error, Is.EqualTo(PythonExecutableLocator.MissingPythonError));
        }

        [Test]
        public void TryLocateGlobal_ResultOfTheFirstSearch_IsReused()
        {
            string python = _folder.CreateFile(Path.Combine("Python313", "python.exe"));
            var locator = CreateLocator(pathCandidates: new[] { python });

            PythonExecutable first;
            PythonExecutable second;
            string error;
            Assert.That(locator.TryLocateGlobal(out first, out error), Is.True, error);
            Assert.That(locator.TryLocateGlobal(out second, out error), Is.True, error);

            Assert.That(second, Is.SameAs(first));
            Assert.That(_runner.Invocations.Count, Is.EqualTo(1), "the version is probed once per session");
        }

        [Test]
        public void TryLocateRuff_UsesTheSiblingScriptsFolderOfTheInterpreter()
        {
            string python = _folder.CreateFile(Path.Combine("Python313", "python.exe"));
            string ruff = _folder.CreateFile(Path.Combine("Python313", "Scripts", "ruff.exe"));

            var locator = CreateLocator();

            string ruffPath;
            Assert.That(locator.TryLocateRuff(PythonFor(python), out ruffPath), Is.True);
            Assert.That(ruffPath, Is.EqualTo(ruff));
        }

        [Test]
        public void TryLocateRuff_FallsBackToPath()
        {
            string python = _folder.CreateFile(Path.Combine("Python313", "python.exe"));
            string ruff = _folder.CreateFile(Path.Combine("tools", "ruff.exe"));

            var locator = CreateLocator(ruffCandidates: new[] { ruff });

            string ruffPath;
            Assert.That(locator.TryLocateRuff(PythonFor(python), out ruffPath), Is.True);
            Assert.That(ruffPath, Is.EqualTo(ruff));
        }

        [Test]
        public void TryLocateRuff_NotInstalled_IsFalse()
        {
            string python = _folder.CreateFile(Path.Combine("Python313", "python.exe"));

            var locator = CreateLocator();

            string ruffPath;
            Assert.That(locator.TryLocateRuff(PythonFor(python), out ruffPath), Is.False);
            Assert.That(ruffPath, Is.Null);
        }

        [TestCase("Python 3.13.15", "3.13.15")]
        [TestCase("Python 3.8", "3.8")]
        [TestCase("python 3.10.0\r\n", "3.10.0")]
        public void ParseVersion_ReadsTheVersionOfTheVersionLine(string text, string expected)
        {
            Assert.That(PythonExecutableLocator.ParseVersion(text).ToString(), Is.EqualTo(expected));
        }

        [TestCase("")]
        [TestCase("command not found")]
        [TestCase(null)]
        public void ParseVersion_TextWithoutAVersion_IsNull(string text)
        {
            Assert.That(PythonExecutableLocator.ParseVersion(text), Is.Null);
        }

        [TestCase(@"C:\Users\me\AppData\Local\Microsoft\WindowsApps\python.exe", true)]
        [TestCase(@"C:\Python313\python.exe", false)]
        public void IsStoreAlias_RecognizesTheWindowsAppsFolder(string path, bool expected)
        {
            Assert.That(PythonExecutableLocator.IsStoreAlias(path), Is.EqualTo(expected));
        }

        [TestCase("C:\\Python313", "3.13")]
        [TestCase("C:\\Python39", "3.9")]
        [TestCase("C:\\Python310", "3.10")]
        [TestCase("C:\\Program Files (x86)\\Microsoft Visual Studio\\Shared\\Python311_64", "3.11")]
        [TestCase("C:\\Programs\\Python", null)]
        public void ParseInstallationVersion_ReadsTheVersionOfTheFolderName(string directory, string expected)
        {
            Version version = PythonExecutableLocator.ParseInstallationVersion(directory);
            Assert.That(version == null ? null : version.ToString(), Is.EqualTo(expected));
        }

        [Test]
        public void CompareInstallationsNewestFirst_PrefersTheNewestVersion()
        {
            Assert.That(PythonExecutableLocator.CompareInstallationsNewestFirst("C:\\Python39", "C:\\Python313"), Is.GreaterThan(0));
            Assert.That(PythonExecutableLocator.CompareInstallationsNewestFirst("C:\\Python313", "C:\\Python39"), Is.LessThan(0));
            Assert.That(PythonExecutableLocator.CompareInstallationsNewestFirst("C:\\Python311_64", "C:\\Python39"), Is.LessThan(0));
        }

        [Test]
        public void TryLocate_PyprojInterpreterItemWithInclude_ResolvesRelativeToInclude()
        {
            string customVenvPython = _folder.CreateFile(Path.Combine("app", "myenv", "Scripts", "python.exe"));
            string pyproj = _folder.CreateFile(
                Path.Combine("app", "app.pyproj"),
                "<Project><ItemGroup><Interpreter Include=\"myenv\\\"><Id>myenv</Id><InterpreterPath>Scripts\\python.exe</InterpreterPath></Interpreter></ItemGroup></Project>");
            string projectDir = Path.GetDirectoryName(pyproj);

            var locator = CreateLocator();

            PythonExecutable executable;
            string error;
            Assert.That(locator.TryLocate(projectDir, _folder.Path, pyproj, out executable, out error), Is.True);
            Assert.That(executable.ExecutablePath, Is.EqualTo(customVenvPython));
            Assert.That(executable.Source, Is.EqualTo(PythonExecutable.PyProjectSource));
        }

        [Test]
        public void TryLocateGlobal_NegativeResult_ExpiresAfterTtlAndRecovers()
        {
            string realPython = _folder.CreateFile(Path.Combine("Python313", "python.exe"));
            DateTime now = new DateTime(2026, 12, 11, 10, 0, 0, DateTimeKind.Utc);
            int calls = 0;
            _runner.Handler = invocation =>
            {
                calls++;
                return calls == 1
                    ? new PythonProcessResult { TimedOut = true, ExitCode = -1 }
                    : new PythonProcessResult { ExitCode = 0, StdOut = "Python 3.13.15" };
            };

            var locator = new PythonExecutableLocator(
                _runner,
                fileName => fileName == "python.exe" ? new[] { realPython } : new string[0],
                () => new string[0],
                () => now,
                TimeSpan.FromSeconds(30));

            PythonExecutable executable;
            string error;
            Assert.That(locator.TryLocateGlobal(out executable, out error), Is.False);
            Assert.That(calls, Is.EqualTo(1));

            now = now.AddSeconds(10);
            Assert.That(locator.TryLocateGlobal(out executable, out error), Is.False);
            Assert.That(calls, Is.EqualTo(1), "negative result stays cached within TTL");

            now = now.AddSeconds(25);
            Assert.That(locator.TryLocateGlobal(out executable, out error), Is.True);
            Assert.That(executable.ExecutablePath, Is.EqualTo(realPython));
            Assert.That(calls, Is.EqualTo(2));
        }

        [Test]
        public void TryLocate_VenvVersionProbe_IsCachedByWriteTime()
        {
            string venvPython = _folder.CreateFile(Path.Combine(".venv", "Scripts", "python.exe"));
            int calls = 0;
            _runner.Handler = invocation =>
            {
                calls++;
                return new PythonProcessResult { ExitCode = 0, StdOut = "Python 3.12.4" };
            };

            var locator = new PythonExecutableLocator(_runner, _ => new string[0], () => new string[0]);

            PythonExecutable first;
            PythonExecutable second;
            string error;
            Assert.That(locator.TryLocate(_folder.Path, null, null, out first, out error), Is.True);
            Assert.That(locator.TryLocate(_folder.Path, null, null, out second, out error), Is.True);
            Assert.That(first.ExecutablePath, Is.EqualTo(venvPython));
            Assert.That(second.DisplayVersion, Is.EqualTo("3.12.4"));
            Assert.That(calls, Is.EqualTo(1));
        }

        [Test]
        public void TryLocate_StoreAliasAlone_WorksAsLastResortWhenItIsARealPython()
        {
            string storePython = _folder.CreateFile(Path.Combine("Microsoft", "WindowsApps", "python.exe"));
            var locator = CreateLocator(
                pathCandidates: new[] { storePython },
                versions: new Dictionary<string, string> { [storePython] = "3.12.7" });

            PythonExecutable executable;
            string error;
            Assert.That(locator.TryLocateGlobal(out executable, out error), Is.True);
            Assert.That(executable.ExecutablePath, Is.EqualTo(storePython));
        }

        private static PythonExecutable PythonFor(string path)
        {
            return new PythonExecutable(path, new Version(3, 13, 0), PythonExecutable.PathSource);
        }

        private static string VersionFor(string path)
        {
            return "3.13.15";
        }

        private PythonExecutableLocator CreateLocator(
            string[] pathCandidates = null,
            string[] standardCandidates = null,
            string[] launcherCandidates = null,
            string[] ruffCandidates = null,
            IDictionary<string, string> versions = null)
        {
            Func<string, IReadOnlyList<string>> findInPath = fileName =>
            {
                if (string.Equals(fileName, "py.exe", StringComparison.OrdinalIgnoreCase))
                    return launcherCandidates ?? new string[0];

                if (string.Equals(fileName, "ruff.exe", StringComparison.OrdinalIgnoreCase))
                    return ruffCandidates ?? new string[0];

                return pathCandidates ?? new string[0];
            };

            Func<IReadOnlyList<string>> standard = () => standardCandidates ?? new string[0];

            if (versions != null)
            {
                _runner.Handler = invocation =>
                {
                    string version;
                    if (!versions.TryGetValue(invocation.ExecutablePath, out version))
                        version = "3.13.15";

                    return new PythonProcessResult { ExitCode = 0, StdOut = "Python " + version };
                };
            }

            return new PythonExecutableLocator(_runner, findInPath, standard);
        }
    }
}
