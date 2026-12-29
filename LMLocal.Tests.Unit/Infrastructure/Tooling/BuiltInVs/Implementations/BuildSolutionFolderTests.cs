using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Python;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Implementations;
using LMLocal.Infrastructure.VisualStudio;
using LMLocal.Tests.Unit.Infrastructure.Tooling.BuiltInVs.Common.Python;
using LMLocal.Tests.Unit.Internal.TestHelpers;
using Moq;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Tooling.BuiltInVs.Implementations
{
    /// <summary>build_solution in an open folder, from the call to the response, without a real process or a real Visual Studio build.</summary>
    [TestFixture]
    public class BuildSolutionFolderTests
    {
        private TempFolder _folder;
        private FakeToolProcessRunner _runner;
        private FakeFolderBuildService _folderBuild;

        [SetUp]
        public void SetUp()
        {
            _folder = new TempFolder();
            _runner = new FakeToolProcessRunner
            {
                DefaultResult = new ToolProcessResult { ExitCode = 0, StdOut = "[]", StdErr = string.Empty }
            };
            _folderBuild = new FakeFolderBuildService();
        }

        [TearDown]
        public void TearDown()
        {
            _folder.Dispose();
        }

        [Test]
        public async Task Execute_PythonInTheRoot_IsCheckedWithoutAProjectName()
        {
            _folder.CreateFile("requirements.txt", "pytest\n");
            _folder.CreateFile("app.py", "print(1)\n");

            BuildSolutionResponse response = await ExecuteAsync(null);

            Assert.That(response.Success, Is.True, response.ErrorMessage);
            Assert.That(response.SolutionName, Is.EqualTo(Path.GetFileName(_folder.Path)));
            Assert.That(response.SolutionPath, Is.EqualTo(_folder.Path));
            Assert.That(response.ProjectName, Is.Not.Null.And.Not.Empty);
            Assert.That(response.Configuration, Does.EndWith("(compile)"));
            Assert.That(response.TimeoutSecondsApplied, Is.EqualTo(30));
            Assert.That(response.Messages, Is.Empty);
            Assert.That(_runner.Invocations.Single().WorkingDirectory, Is.EqualTo(_folder.Path));
        }

        [Test]
        public async Task Execute_PythonError_IsReportedWithFileAndLine()
        {
            _folder.CreateFile("requirements.txt", "pytest\n");
            _folder.CreateFile("app.py", "def broken(\n");
            _runner.DefaultResult.StdOut = "[{\"file\":\"app.py\",\"line\":1,\"column\":12,\"code\":\"PY-SYNTAX\",\"message\":\"'(' was never closed\"}]";

            BuildSolutionResponse response = await ExecuteAsync(null);

            Assert.That(response.Success, Is.False);
            Assert.That(response.ErrorMessage, Is.EqualTo("Python check failed with 1 error(s)."));
            Assert.That(response.Messages.Single().File, Is.EqualTo("app.py"));
            Assert.That(response.Messages.Single().Line, Is.EqualTo(1));
            Assert.That(response.Messages.Single().Code, Is.EqualTo("PY-SYNTAX"));
        }

        [TestCase(@"services\api")]
        [TestCase(@"services\api\pyproject.toml")]
        public async Task Execute_NestedPythonProject_OnlyItIsChecked(string projectName)
        {
            _folder.CreateFile("requirements.txt", "pytest\n");
            _folder.CreateFile("root.py", "print(1)\n");
            _folder.CreateFile(@"services\api\pyproject.toml", "[project]\n");
            string nested = _folder.CreateFile(@"services\api\main.py", "print(1)\n");

            BuildSolutionResponse response = await ExecuteAsync(projectName);

            Assert.That(response.Success, Is.True, response.ErrorMessage);
            Assert.That(_runner.Invocations.Single().WorkingDirectory, Is.EqualTo(Path.GetDirectoryName(nested)));
            Assert.That(_runner.Invocations.Single().StandardInput, Is.EqualTo(nested));
        }

        [Test]
        public async Task Execute_EmptyFolder_FailsWithoutRunningAProcess()
        {
            BuildSolutionResponse response = await ExecuteAsync(null);

            Assert.That(response.Success, Is.False);
            Assert.That(response.ErrorMessage, Is.EqualTo(BuildSolution.DescribeMissingFolderTarget(null)));
            Assert.That(response.SolutionPath, Is.EqualTo(_folder.Path));
            Assert.That(_runner.Invocations, Is.Empty);
        }

        [Test]
        public async Task Execute_Cancelled_SaysSo()
        {
            _folder.CreateFile("requirements.txt", "pytest\n");
            _folder.CreateFile("app.py", "print(1)\n");
            _runner.DefaultResult = new ToolProcessResult { Cancelled = true };

            BuildSolutionResponse response = await ExecuteAsync(null);

            Assert.That(response.Success, Is.False);
            Assert.That(response.ErrorMessage, Is.EqualTo("Build was cancelled."));
        }

        [Test]
        public async Task Execute_CmakeInTheRoot_IsBuiltInsteadOfPython()
        {
            string cmakeLists = _folder.CreateFile("CMakeLists.txt", "project(App)\n");
            _folder.CreateFile("requirements.txt", "pytest\n");
            _folder.CreateFile("app.py", "print(1)\n");

            BuildSolutionResponse response = await ExecuteAsync(null);

            Assert.That(response.Success, Is.True, response.ErrorMessage);
            Assert.That(_folderBuild.CmakeListsPath, Is.EqualTo(cmakeLists));
            Assert.That(_runner.Invocations, Is.Empty);
        }

        [Test]
        public async Task Execute_CmakeSuccess_ReportsTheFolderAndTheConfiguration()
        {
            string cmakeLists = _folder.CreateFile("CMakeLists.txt", "project(App)\n");
            _folderBuild.Result = new FolderBuildResult { Success = true, Configuration = "Release" };

            BuildSolutionResponse response = await ExecuteAsync(null);

            Assert.That(response.Success, Is.True, response.ErrorMessage);
            Assert.That(response.SolutionName, Is.EqualTo(Path.GetFileName(_folder.Path)));
            Assert.That(response.SolutionPath, Is.EqualTo(_folder.Path));
            Assert.That(response.ProjectName, Is.EqualTo("CMakeLists.txt"));
            Assert.That(response.Configuration, Is.EqualTo("Release"));
            Assert.That(response.TimeoutSecondsApplied, Is.EqualTo(30));
            Assert.That(response.Messages, Is.Empty);
            Assert.That(response.ErrorMessage, Is.Null);
            Assert.That(_folderBuild.CmakeListsPath, Is.EqualTo(cmakeLists));
        }

        [Test]
        public async Task Execute_FolderInProjectName_IsSentAsItsCmakeListsFile()
        {
            string nestedLists = _folder.CreateFile(@"services\lib\CMakeLists.txt", "project(Lib)\n");
            _folder.CreateFile(@"services\lib\pyproject.toml", "[project]\n");
            _folder.CreateFile(@"services\lib\main.py", "print(1)\n");

            BuildSolutionResponse response = await ExecuteAsync(@"services\lib");

            Assert.That(response.Success, Is.True, response.ErrorMessage);
            Assert.That(_folderBuild.CmakeListsPath, Is.EqualTo(nestedLists));
            Assert.That(response.ProjectName, Is.EqualTo(@"services\lib\CMakeLists.txt"));
            Assert.That(_runner.Invocations, Is.Empty);
        }

        [Test]
        public async Task Execute_PythonProjectFileOfACmakeFolder_ChecksPython()
        {
            _folder.CreateFile("CMakeLists.txt", "project(App)\n");
            _folder.CreateFile("pyproject.toml", "[project]\n");
            _folder.CreateFile("app.py", "print(1)\n");

            BuildSolutionResponse response = await ExecuteAsync("pyproject.toml");

            Assert.That(response.Success, Is.True, response.ErrorMessage);
            Assert.That(_folderBuild.Calls, Is.EqualTo(0));
            Assert.That(_runner.Invocations.Single().WorkingDirectory, Is.EqualTo(_folder.Path));
        }

        [Test]
        public async Task Execute_ProjectNameOutsideTheFolder_IsRejected()
        {
            _folder.CreateFile("CMakeLists.txt", "project(App)\n");

            BuildSolutionResponse response = await ExecuteAsync(@"..\elsewhere\CMakeLists.txt");

            Assert.That(response.Success, Is.False);
            Assert.That(response.ErrorMessage, Is.EqualTo(BuildSolution.DescribeMissingFolderTarget(@"..\elsewhere\CMakeLists.txt")));
            Assert.That(_folderBuild.Calls, Is.EqualTo(0));
            Assert.That(_runner.Invocations, Is.Empty);
        }

        [TestCase("pyproject.toml")]
        [TestCase("setup.cfg")]
        [TestCase("tox.ini")]
        [TestCase("App.pyproj")]
        public async Task Execute_NoBuildAction_NamesThePythonProjectFileNearby(string pythonFile)
        {
            _folder.CreateFile("CMakeLists.txt", "project(App)\n");
            _folder.CreateFile(pythonFile, string.Empty);

            string serviceError = NoBuildActionError();
            _folderBuild.Result = new FolderBuildResult { NoBuildAction = true, ErrorMessage = serviceError };

            BuildSolutionResponse response = await ExecuteAsync(null);

            Assert.That(response.Success, Is.False);
            Assert.That(response.ErrorMessage, Does.StartWith(serviceError));
            Assert.That(response.ErrorMessage, Does.Contain($"'{pythonFile}'"));
            Assert.That(response.ErrorMessage, Does.Contain("'project_name'"));
            Assert.That(_runner.Invocations, Is.Empty);
        }

        [Test]
        public async Task Execute_NoBuildAction_WithOnlyPythonScripts_GivesNoHint()
        {
            _folder.CreateFile("CMakeLists.txt", "project(App)\n");
            _folder.CreateFile("helper.py", "print(1)\n");

            string serviceError = NoBuildActionError();
            _folderBuild.Result = new FolderBuildResult { NoBuildAction = true, ErrorMessage = serviceError };

            BuildSolutionResponse response = await ExecuteAsync(null);

            Assert.That(response.ErrorMessage, Is.EqualTo(serviceError));
            Assert.That(_runner.Invocations, Is.Empty);
        }

        [Test]
        public async Task Execute_NoBuildAction_KeepsTheCmakeErrorsOfTheService()
        {
            _folder.CreateFile("CMakeLists.txt", "project(App)\n");
            string serviceError = NoBuildActionError() + "\nCMake errors:\nCMakeLists.txt:16: Unknown CMake command \"no_such_command\".";
            _folderBuild.Result = new FolderBuildResult { NoBuildAction = true, ErrorMessage = serviceError };

            BuildSolutionResponse response = await ExecuteAsync(null);

            Assert.That(response.ErrorMessage, Is.EqualTo(serviceError));
        }

        [Test]
        public async Task Execute_WorkspaceChanged_IsReported()
        {
            _folder.CreateFile("CMakeLists.txt", "project(App)\n");
            _folderBuild.Result = FolderBuildResult.Failure(WorkspaceMessages.ChangedDuringCall);

            BuildSolutionResponse response = await ExecuteAsync(null);

            Assert.That(response.Success, Is.False);
            Assert.That(response.ErrorMessage, Is.EqualTo(WorkspaceMessages.ChangedDuringCall));
        }

        [Test]
        public async Task Execute_BuildAlreadyInProgress_IsReported()
        {
            _folder.CreateFile("CMakeLists.txt", "project(App)\n");
            _folderBuild.Result = FolderBuildResult.Failure("Build is already in progress.");

            BuildSolutionResponse response = await ExecuteAsync(null);

            Assert.That(response.Success, Is.False);
            Assert.That(response.ErrorMessage, Is.EqualTo("Build is already in progress."));
        }

        [Test]
        public async Task Execute_UnsavedFile_ErrorNamesTheFile()
        {
            _folder.CreateFile("CMakeLists.txt", "project(App)\n");
            _folderBuild.Result = FolderBuildResult.Failure(@"Could not save 'D:\Work\App\src\calc.cpp' before the build: The process cannot access the file.");

            BuildSolutionResponse response = await ExecuteAsync(null);

            Assert.That(response.Success, Is.False);
            Assert.That(response.ErrorMessage, Does.Contain("calc.cpp"));
        }

        [Test]
        public async Task Execute_CompilerError_IsReportedWithFileAndLine()
        {
            _folder.CreateFile("CMakeLists.txt", "project(App)\n");
            _folderBuild.Result = FailedResult();
            _folderBuild.Result.Issues.Add(new FolderBuildIssue
            {
                Code = "C2065",
                File = @"src\calc.cpp",
                Line = 12,
                Column = 0,
                Message = "'x': undeclared identifier"
            });

            BuildSolutionResponse response = await ExecuteAsync(null);

            Assert.That(response.Success, Is.False);
            Assert.That(response.Configuration, Is.EqualTo("Debug"));
            Assert.That(response.Messages, Has.Count.EqualTo(1));
            Assert.That(response.Messages[0].Code, Is.EqualTo("C2065"));
            Assert.That(response.Messages[0].File, Is.EqualTo(@"src\calc.cpp"));
            Assert.That(response.Messages[0].Line, Is.EqualTo(12));
            Assert.That(response.Messages[0].Message, Is.EqualTo("'x': undeclared identifier"));
            Assert.That(response.ErrorMessage, Is.EqualTo("Build failed. See messages for details."));
        }

        [Test]
        public async Task Execute_CmakeError_IsParsedFromTheOutput()
        {
            _folder.CreateFile("CMakeLists.txt", "project(App)\n");
            _folderBuild.Result = FailedResult();
            _folderBuild.Result.OutputLines.AddRange(new[]
            {
                "    CMake Error at CMakeLists.txt:16 (no_such_command):",
                "      Unknown CMake command \"no_such_command\".",
                "    -- Configuring incomplete, errors occurred!"
            });

            BuildSolutionResponse response = await ExecuteAsync(null);

            Assert.That(response.Success, Is.False);
            Assert.That(response.Messages, Has.Count.EqualTo(1));
            Assert.That(response.Messages[0].Code, Is.EqualTo("CMAKE"));
            Assert.That(response.Messages[0].File, Is.EqualTo("CMakeLists.txt"));
            Assert.That(response.Messages[0].Line, Is.EqualTo(16));
            Assert.That(response.Messages[0].Message, Is.EqualTo("Unknown CMake command \"no_such_command\"."));
        }

        [Test]
        public async Task Execute_CmakeErrorOfANestedProject_NamesTheNestedFile()
        {
            _folder.CreateFile("CMakeLists.txt", "project(App)\n");
            _folder.CreateFile(@"native\CMakeLists.txt", "project(Native)\n");
            _folderBuild.Result = FailedResult();
            _folderBuild.Result.OutputLines.AddRange(new[]
            {
                "  CMake Error at CMakeLists.txt:3 (no_such_command):",
                "    Unknown CMake command \"no_such_command\"."
            });

            BuildSolutionResponse response = await ExecuteAsync("native");

            Assert.That(response.Messages.Single().File, Is.EqualTo(@"native\CMakeLists.txt"));
            Assert.That(response.Messages.Single().Line, Is.EqualTo(3));
        }

        [Test]
        public async Task Execute_HeaderErrorRepeatedByEveryFile_IsReportedOnce()
        {
            _folder.CreateFile("CMakeLists.txt", "project(App)\n");
            _folderBuild.Result = FailedResult();
            for (int i = 0; i < 40; i++)
                _folderBuild.Result.Issues.Add(new FolderBuildIssue { Code = "C2065", File = @"C:\App\broken.h", Line = 2, Message = "'nope': undeclared identifier" });
            _folderBuild.Result.Issues.Add(new FolderBuildIssue { Code = "C2065", File = @"C:\App\broken.h", Line = 3, Message = "'nope': undeclared identifier" });
            _folderBuild.Result.Issues.Add(new FolderBuildIssue { Code = "C2143", File = @"C:\App\calc.cpp", Line = 7, Message = "syntax error" });

            BuildSolutionResponse response = await ExecuteAsync(null);

            Assert.That(response.Messages.Select(m => m.Line), Is.EqualTo(new[] { 2, 3, 7 }));
            Assert.That(response.ErrorMessage, Does.Not.Contain("Showing"));
        }

        [Test]
        public async Task Execute_CmakeSyntaxError_ReplacesTheNinjaError()
        {
            _folder.CreateFile("CMakeLists.txt", "project(App)\n");
            _folderBuild.Result = FailedResult();
            _folderBuild.Result.Issues.Add(NinjaRegenerationIssue());
            _folderBuild.Result.OutputLines.AddRange(new[]
            {
                "  CMake Error at CMakeLists.txt:3:",
                "    Parse error.  Function missing ending \")\".  End of file reached."
            });

            BuildSolutionResponse response = await ExecuteAsync(null);

            Assert.That(response.Messages.Single().Line, Is.EqualTo(3));
            Assert.That(response.Messages.Single().Message, Does.StartWith("Parse error."));
        }

        [Test]
        public async Task Execute_NinjaRegenerationError_IsDroppedNextToOtherErrors()
        {
            _folder.CreateFile("CMakeLists.txt", "project(App)\n");
            _folderBuild.Result = FailedResult();
            _folderBuild.Result.Issues.Add(NinjaRegenerationIssue());
            _folderBuild.Result.Issues.Add(new FolderBuildIssue { Code = "C2065", File = @"src\calc.cpp", Line = 12, Message = "'x': undeclared identifier" });

            BuildSolutionResponse response = await ExecuteAsync(null);

            Assert.That(response.Messages, Has.Count.EqualTo(1));
            Assert.That(response.Messages[0].Code, Is.EqualTo("C2065"));
        }

        [Test]
        public async Task Execute_NinjaRegenerationError_AloneIsReported()
        {
            _folder.CreateFile("CMakeLists.txt", "project(App)\n");
            _folderBuild.Result = FailedResult();
            _folderBuild.Result.Issues.Add(NinjaRegenerationIssue());

            BuildSolutionResponse response = await ExecuteAsync(null);

            Assert.That(response.Messages, Has.Count.EqualTo(1));
            Assert.That(response.Messages[0].Message, Does.Contain("build.ninja"));
        }

        [Test]
        public async Task Execute_MoreThan25Errors_AreCappedAndCounted()
        {
            _folder.CreateFile("CMakeLists.txt", "project(App)\n");
            _folderBuild.Result = FailedResult();
            for (int i = 1; i <= 30; i++)
            {
                _folderBuild.Result.Issues.Add(new FolderBuildIssue
                {
                    Code = "C2065",
                    File = @"src\calc.cpp",
                    Line = i,
                    Message = "error " + i
                });
            }

            BuildSolutionResponse response = await ExecuteAsync(null);

            Assert.That(response.Messages, Has.Count.EqualTo(25));
            Assert.That(response.ErrorMessage, Is.EqualTo("Build failed. Showing 25 of 30 errors. See messages for details."));
        }

        [Test]
        public async Task Execute_UnrecognizedFailure_ReturnsTheLastOutputLines()
        {
            _folder.CreateFile("CMakeLists.txt", "project(App)\n");
            _folderBuild.Result = FailedResult();
            _folderBuild.Result.OutputLines.AddRange(new[] { "    something went wrong", "    nothing built" });

            BuildSolutionResponse response = await ExecuteAsync(null);

            Assert.That(response.Success, Is.False);
            Assert.That(response.Messages, Is.Empty);
            Assert.That(response.ErrorMessage, Does.StartWith("Build failed. Last output lines:"));
            Assert.That(response.ErrorMessage, Does.Contain("something went wrong"));
        }

        [Test]
        public async Task Execute_Timeout_IsReported()
        {
            _folder.CreateFile("CMakeLists.txt", "project(App)\n");
            _folderBuild.OnBuild = async token =>
            {
                await Task.Delay(Timeout.Infinite, token);
                return null;
            };

            BuildSolutionResponse response = await ExecuteAsync(null, TimeSpan.FromMilliseconds(100));

            Assert.That(response.Success, Is.False);
            Assert.That(response.ErrorMessage, Is.EqualTo("Build timed out after 1 second(s). It may still be running in Visual Studio."));
        }

        [Test]
        public async Task Execute_CancelledWhileBuilding_SaysSo()
        {
            _folder.CreateFile("CMakeLists.txt", "project(App)\n");
            _folderBuild.OnBuild = async token =>
            {
                await Task.Delay(Timeout.Infinite, token);
                return null;
            };

            using (var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(200)))
            {
                BuildSolutionResponse response = await ExecuteAsync(null, TimeSpan.FromSeconds(30), cancellation.Token);

                Assert.That(response.Success, Is.False);
                Assert.That(response.ErrorMessage, Is.EqualTo("Build was cancelled."));
            }
        }

        private string NoBuildActionError()
        {
            return $"Visual Studio has no build for '{Path.Combine(_folder.Path, "CMakeLists.txt")}': the CMake project is still being configured, its configuration failed, it is not a source directory of the folder's CMake settings, or the CMake tools are not installed.";
        }

        private static FolderBuildResult FailedResult()
        {
            return new FolderBuildResult { Success = false, Configuration = "Debug" };
        }

        private static FolderBuildIssue NinjaRegenerationIssue()
        {
            return new FolderBuildIssue
            {
                File = @"C:\Program Files\CMake\bin\ninja",
                Message = "ninja: error: rebuilding 'build.ninja': subcommand failed"
            };
        }

        private async Task<BuildSolutionResponse> ExecuteAsync(string projectName, TimeSpan? appliedTimeout = null, CancellationToken cancellationToken = default)
        {
            var locator = new FakePythonExecutableLocator
            {
                Executable = new PythonExecutable(@"C:\Python\python.exe", new Version(3, 12), PythonExecutable.PathSource)
            };
            var tool = new BuildSolution(
                Mock.Of<IVsDependencies>(), TestWorkspaceContext.ForFolder(_folder.Path), locator, _runner, _folderBuild);

            var parameters = new Dictionary<string, object>();
            if (projectName != null)
                parameters["project_name"] = projectName;

            return (BuildSolutionResponse)await tool.ExecuteAsync(parameters, appliedTimeout ?? TimeSpan.FromSeconds(30), cancellationToken);
        }

        /// <summary>Stands in for the Visual Studio folder build: records the call and returns what the test set up.</summary>
        private sealed class FakeFolderBuildService : IFolderBuildService
        {
            public int Calls { get; private set; }

            public string CmakeListsPath { get; private set; }

            public WorkspaceInfo Workspace { get; private set; }

            public FolderBuildResult Result { get; set; } = new FolderBuildResult { Success = true, Configuration = "Debug" };

            public Func<CancellationToken, Task<FolderBuildResult>> OnBuild { get; set; }

            public Task<FolderBuildResult> BuildCMakeProjectAsync(WorkspaceInfo workspace, string cmakeListsPath, CancellationToken cancellationToken)
            {
                Calls++;
                Workspace = workspace;
                CmakeListsPath = cmakeListsPath;

                return OnBuild != null ? OnBuild(cancellationToken) : Task.FromResult(Result);
            }
        }
    }
}
