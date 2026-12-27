using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Core.Common;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.Persistence;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.FileListing;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Js;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Search;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Implementations;
using LMLocal.Infrastructure.VisualStudio;
using LMLocal.Tests.Unit.Internal.TestHelpers;
using Microsoft.VisualStudio.Shell.Interop;
using Moq;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Vs
{
    /// <summary>A tool asks for the UI thread only for the walk of a solution; in an open folder it never does. A direct switch in a tool fails here, because a test has no Visual Studio UI thread.</summary>
    [TestFixture]
    public class ToolUiThreadUsageTests
    {
        private string _root;
        private TestUiThreadGuard _uiThread;
        private List<bool> _walksOnUiThread;

        [SetUp]
        public void SetUp()
        {
            _root = Path.Combine(Path.GetTempPath(), "ToolUiThreadUsageTests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_root);
            File.WriteAllText(Path.Combine(_root, "alpha.py"), "needle = 1");
            File.WriteAllText(Path.Combine(_root, "beta.ts"), "export function needle() { return 1; }");
            _uiThread = new TestUiThreadGuard();
            _walksOnUiThread = new List<bool>();
        }

        [TearDown]
        public void TearDown()
        {
            try { if (Directory.Exists(_root)) Directory.Delete(_root, true); } catch { }
        }

        [Test]
        public async Task FindFiles_Folder_DoesNotUseTheUiThread()
        {
            var context = TestWorkspaceContext.ForFolder(_root);

            var response = (FindFiles.FileSearchResultsResponse)await new FindFiles(context, Scanner(context), new SearchResultCache())
                .ExecuteAsync(new Dictionary<string, object> { { "file_name", "alpha.py" } });

            Assert.That(response.Success, Is.True, response.ErrorMessage);
            Assert.That(response.TotalFiles, Is.EqualTo(1));
            Assert.That(_uiThread.Requests, Is.Zero);
        }

        [Test]
        public async Task SearchFileContent_Folder_DoesNotUseTheUiThread()
        {
            var context = TestWorkspaceContext.ForFolder(_root);

            var response = (SearchResultsResponse)await Search(context).ExecuteAsync(new Dictionary<string, object> { { "text", "needle" } });

            Assert.That(response.Success, Is.True, response.ErrorMessage);
            Assert.That(response.Results.Count, Is.EqualTo(2));
            Assert.That(_uiThread.Requests, Is.Zero);
        }

        [Test]
        public async Task GetWorkspaceOverview_Folder_DoesNotUseTheUiThread()
        {
            var context = TestWorkspaceContext.ForFolder(_root);

            var response = (GetWorkspaceOverview.WorkspaceOverviewResponse)await new GetWorkspaceOverview(context, Sources(context))
                .ExecuteAsync(new Dictionary<string, object>());

            Assert.That(response.Success, Is.True, response.ErrorMessage);
            Assert.That(response.Kind, Is.EqualTo("folder"));
            Assert.That(response.TotalFiles, Is.EqualTo(2));
            Assert.That(_uiThread.Requests, Is.Zero);
        }

        [Test]
        public async Task RunTests_Folder_DoesNotUseTheUiThread()
        {
            var tool = new RunTests(Mock.Of<IVsDependencies>(), TestWorkspaceContext.ForFolder(_root), new PathResolver(), new DefaultFileSystem());

            var response = (RunProjectTestsResponse)await tool.ExecuteAsync(new Dictionary<string, object> { { "project_path", "App.csproj" } });

            Assert.That(response.ErrorMessage, Does.StartWith("Only Python tests can run in an open folder"));
        }

        [Test]
        public async Task BuildSolution_Folder_DoesNotUseTheUiThread()
        {
            var tool = new BuildSolution(Mock.Of<IVsDependencies>(), TestWorkspaceContext.ForFolder(_root));

            var response = (BuildSolutionResponse)await tool.ExecuteAsync(new Dictionary<string, object> { { "project_name", "Missing" } });

            Assert.That(response.ErrorMessage, Is.EqualTo(BuildSolution.DescribeMissingFolderTarget("Missing")));
        }

        [Test]
        public async Task FindFiles_Solution_UsesTheUiThreadOnceForTheWalk()
        {
            var context = TestWorkspaceContext.ForSolution(_root);

            var response = (FindFiles.FileSearchResultsResponse)await new FindFiles(context, Scanner(context), new SearchResultCache())
                .ExecuteAsync(new Dictionary<string, object> { { "file_name", "alpha.py" } });

            Assert.That(response.Success, Is.True, response.ErrorMessage);
            Assert.That(response.TotalFiles, Is.EqualTo(1));
            Assert.That(_uiThread.Requests, Is.EqualTo(1));
            Assert.That(_walksOnUiThread, Is.EqualTo(new[] { true }));
        }

        [Test]
        public async Task SearchFileContent_Solution_UsesTheUiThreadOnceForTheWalk()
        {
            var context = TestWorkspaceContext.ForSolution(_root);

            var response = (SearchResultsResponse)await Search(context).ExecuteAsync(new Dictionary<string, object> { { "text", "needle" } });

            Assert.That(response.Success, Is.True, response.ErrorMessage);
            Assert.That(response.Results.Count, Is.EqualTo(2));
            Assert.That(_uiThread.Requests, Is.EqualTo(1));
            Assert.That(_walksOnUiThread, Is.EqualTo(new[] { true }));
        }

        [TestCase(false, 0)]
        [TestCase(true, 1)]
        public async Task GetSymbolInfoJs_UsesTheUiThreadOnlyForASolution(bool solution, int expectedRequests)
        {
            var context = solution ? TestWorkspaceContext.ForSolution(_root) : TestWorkspaceContext.ForFolder(_root);
            var tool = new GetSymbolInfoJs(context, new PathResolver(), Scanner(context), new SearchResultCache(), new DefaultFileSystem(), Mock.Of<IJsConfigResolver>());

            var response = (GetSymbolInfoJs.JsSymbolInfoResponse)await tool.ExecuteAsync(new Dictionary<string, object> { { "symbol_name", "needle" } });

            Assert.That(response.Success, Is.True, response.ErrorMessage);
            Assert.That(_uiThread.Requests, Is.EqualTo(expectedRequests));
            Assert.That(_walksOnUiThread, Is.EqualTo(Enumerable.Repeat(true, expectedRequests)));
        }

        private SearchFileContent Search(IWorkspaceContext context)
        {
            return new SearchFileContent(context, Sources(context), new PathResolver(), Scanner(context), new SearchResultCache(), new DefaultFileSystem());
        }

        private VsSolutionFilesScanner Scanner(IWorkspaceContext context)
        {
            return new VsSolutionFilesScanner(Sources(context), new PathResolver(), new DefaultFileSystem());
        }

        private WorkspaceSourceFactory Sources(IWorkspaceContext context)
        {
            var dependencies = new Mock<IVsDependencies>();
            dependencies.Setup(d => d.GetSolution()).Returns(Mock.Of<IVsSolution>());
            var provider = new Mock<ISolutionFileProvider>();
            provider
                .Setup(p => p.GetFiles(It.IsAny<IVsSolution>(), It.IsAny<bool>()))
                .Callback(() => _walksOnUiThread.Add(_uiThread.IsInside))
                .Returns(() => Directory.GetFiles(_root));

            return new WorkspaceSourceFactory(
                new SolutionSource(dependencies.Object, context, _uiThread, provider.Object),
                new FolderSource(new DefaultFileSystem(), new PathResolver()));
        }
    }
}
