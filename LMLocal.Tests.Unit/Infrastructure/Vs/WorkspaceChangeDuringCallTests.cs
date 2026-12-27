using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Core.Common;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.Persistence;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.FileListing;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Search;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Implementations;
using LMLocal.Infrastructure.VisualStudio;
using LMLocal.Tests.Unit.Internal.TestHelpers;
using Microsoft.VisualStudio.Shell.Interop;
using Moq;
using NUnit.Framework;
using static LMLocal.Infrastructure.Tooling.BuiltInVs.Common.FileListing.VsSolutionFilesScanner;

namespace LMLocal.Tests.Unit.Infrastructure.Vs
{
    /// <summary>The workspace can be replaced while a tool runs: the call keeps the workspace it started with, and the solution source refuses to answer for another one.</summary>
    [TestFixture]
    public class WorkspaceChangeDuringCallTests
    {
        private string _root;

        [SetUp]
        public void SetUp()
        {
            _root = Path.Combine(Path.GetTempPath(), "WorkspaceChangeDuringCallTests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_root);
        }

        [TearDown]
        public void TearDown()
        {
            try { if (Directory.Exists(_root)) Directory.Delete(_root, true); } catch { }
        }

        [Test]
        public void SolutionSource_AnotherWorkspaceIsOpen_RefusesTheCall()
        {
            var context = TestWorkspaceContext.ForSolution(_root);
            WorkspaceInfo callWorkspace = context.Current;
            var dependencies = new Mock<IVsDependencies>();
            dependencies.Setup(d => d.GetSolution()).Returns(Mock.Of<IVsSolution>());
            var source = new SolutionSource(dependencies.Object, context, new TestUiThreadGuard(), new FixedFileProvider(Path.Combine(_root, "a.cs")));

            context.Set(WorkspaceInfo.Solution(Path.Combine(_root, "other"), Path.Combine(_root, "other", "Other.sln")));

            var ex = Assert.ThrowsAsync<InvalidOperationException>(() => source.GetFilesAsync(callWorkspace, false, CancellationToken.None));
            Assert.That(ex.Message, Is.EqualTo(WorkspaceMessages.ChangedDuringCall));
        }

        [Test]
        public async Task SearchFileContent_SourceReportsAnotherWorkspace_ReturnsTheErrorToTheModel()
        {
            var context = TestWorkspaceContext.ForSolution(_root);
            var source = new Mock<IWorkspaceSource>();
            source
                .Setup(s => s.FindProjectDirectoriesAsync(It.IsAny<WorkspaceInfo>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .Returns(() => Task.FromException<IReadOnlyList<string>>(new InvalidOperationException(WorkspaceMessages.ChangedDuringCall)));
            var sources = new Mock<IWorkspaceSourceFactory>();
            sources.Setup(f => f.Get(It.IsAny<WorkspaceInfo>())).Returns(source.Object);
            var tool = new SearchFileContent(context, sources.Object, new PathResolver(), Mock.Of<IVsSolutionFilesScanner>(), new SearchResultCache(), new DefaultFileSystem());

            var response = (SearchResultsResponse)await tool.ExecuteAsync(
                new Dictionary<string, object> { { "text", "x" }, { "path", "SomeProject" } });

            Assert.That(response.Success, Is.False);
            Assert.That(response.ErrorMessage, Does.Contain(WorkspaceMessages.ChangedDuringCall));
        }

        [Test]
        public async Task Scanner_UsesTheWorkspaceOfTheCall_NotTheOneOpenNow()
        {
            var context = TestWorkspaceContext.ForSolution(_root);
            WorkspaceInfo callWorkspace = context.Current;
            string file = Path.Combine(_root, "Src", "a.cs");
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            File.WriteAllText(file, "x");

            var source = new Mock<IWorkspaceSource>();
            source
                .Setup(s => s.GetFilesAsync(It.IsAny<WorkspaceInfo>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new WorkspaceFileListing(new[] { file }, false));
            var scanner = new VsSolutionFilesScanner(new FixedSourceFactory(source.Object), new PathResolver(), new DefaultFileSystem());

            context.Set(WorkspaceInfo.Solution(Path.Combine(_root, "other"), Path.Combine(_root, "other", "Other.sln")));

            var listings = await scanner.EnumerateWorkspaceFilesAsync(callWorkspace, new[] { new EnumerateSolutionFilesFilter { ExtensionFilter = ".cs" } });

            Assert.That(listings[0].Files, Is.EqualTo(new[] { Path.Combine("Src", "a.cs") }), "paths are relative to the workspace of the call");
            source.Verify(s => s.GetFilesAsync(callWorkspace, false, It.IsAny<CancellationToken>()), Times.Once);
        }

        private sealed class FixedFileProvider : ISolutionFileProvider
        {
            private readonly string[] _paths;

            public FixedFileProvider(params string[] paths)
            {
                _paths = paths;
            }

            public IEnumerable<string> GetFiles(IVsSolution solution, bool includeProjects = false) => _paths;
        }

        private sealed class FixedSourceFactory : IWorkspaceSourceFactory
        {
            private readonly IWorkspaceSource _source;

            public FixedSourceFactory(IWorkspaceSource source)
            {
                _source = source;
            }

            public IWorkspaceSource Get(WorkspaceInfo workspace) => _source;
        }
    }
}
