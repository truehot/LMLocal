using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.Tooling;
using LMLocal.Infrastructure.Tooling.BuiltInVs;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Abstractions;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common;
using LMLocal.Tests.Unit.Internal.TestHelpers;
using Moq;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Tooling.BuiltInVs
{
    /// <summary>
    /// Which built-in tools are offered in each workspace: a tool that does not work in the open workspace is hidden,
    /// and a call of it does not run it.
    /// </summary>
    [TestFixture]
    public class BuiltInVsToolProviderWorkspaceTests
    {
        private sealed class StubTool : IBuiltInTool
        {
            private readonly WorkspaceSupport _support;

            public StubTool(string name, WorkspaceSupport support)
            {
                ToolName = name;
                _support = support;
            }

            public int Calls { get; private set; }

            public string ToolName { get; }

            public ToolAccessLevel AccessLevel => ToolAccessLevel.ReadOnly;

            public WorkspaceSupport SupportedWorkspaces => _support;

            public ToolDefinition GetToolInfo()
            {
                return new ToolDefinition { Name = ToolName, Description = ToolName };
            }

            public string GetProcessingMessage(Dictionary<string, object> parameters) => ToolName + "...";

            public string GetCompletionMessage(object result) => ToolName + " done";

            public Task<object> ExecuteAsync(Dictionary<string, object> parameters, CancellationToken cancellationToken = default)
            {
                Calls++;
                return Task.FromResult<object>(new { ok = true });
            }
        }

        private static StubTool[] AllTools()
        {
            return new[]
            {
                new StubTool("any_tool", WorkspaceSupport.All),
                new StubTool("open_tool", WorkspaceSupport.SolutionOrFolder),
                new StubTool("solution_tool", WorkspaceSupport.Solution),
                new StubTool("folder_tool", WorkspaceSupport.Folder),
                new StubTool("nothing_tool", WorkspaceSupport.NothingOpen)
            };
        }

        private static BuiltInVsToolProvider CreateProvider(TestWorkspaceContext workspace, IBuiltInTool[] tools, IToolsConfigManager configManager = null)
        {
            return new BuiltInVsToolProvider(
                tools,
                configManager ?? Mock.Of<IToolsConfigManager>(),
                Mock.Of<ISearchResultCache>(),
                Mock.Of<IToolFileOpener>(),
                workspace);
        }

        private static string[] OfferedNames(BuiltInVsToolProvider provider)
        {
            return provider.GetAllToolDefinitions().Select(d => d.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray();
        }

        [Test]
        public void GetAllToolDefinitions_OffersTheToolsOfTheOpenWorkspaceOnly()
        {
            var workspace = TestWorkspaceContext.Closed;
            var provider = CreateProvider(workspace, AllTools());

            Assert.That(OfferedNames(provider), Is.EqualTo(new[] { "any_tool", "nothing_tool" }));

            workspace.Set(WorkspaceInfo.Solution(@"C:\Work\Solution", @"C:\Work\Solution\Solution.sln"));

            Assert.That(OfferedNames(provider), Is.EqualTo(new[] { "any_tool", "open_tool", "solution_tool" }));

            workspace.Set(WorkspaceInfo.Folder(@"C:\Work\Folder"));

            Assert.That(OfferedNames(provider), Is.EqualTo(new[] { "any_tool", "folder_tool", "open_tool" }));
        }

        [Test]
        public void GetAllToolDefinitions_UserDisabledTool_StaysHiddenInEveryWorkspace()
        {
            var config = new ToolsConfigFile
            {
                Tools = new List<ToolConfig>
                {
                    new ToolConfig { Id = "open_tool", Enabled = false },
                    new ToolConfig { Id = "any_tool", Enabled = false }
                }
            };
            var configManager = new Mock<IToolsConfigManager>();
            configManager.SetupGet(c => c.Current).Returns(config);

            var workspace = TestWorkspaceContext.Closed;
            var provider = CreateProvider(workspace, AllTools(), configManager.Object);

            foreach (WorkspaceInfo open in new[]
            {
                WorkspaceInfo.None,
                WorkspaceInfo.Solution(@"C:\Work\Solution", @"C:\Work\Solution\Solution.sln"),
                WorkspaceInfo.Folder(@"C:\Work\Folder")
            })
            {
                workspace.Set(open);

                string[] offered = OfferedNames(provider);

                Assert.That(offered, Does.Not.Contain("any_tool"), open.ToString());
                Assert.That(offered, Does.Not.Contain("open_tool"), open.ToString());
            }
        }

        [Test]
        public void GetUnsupportedWorkspaceReason_NamesTheWorkspaceTheToolNeeds()
        {
            var provider = CreateProvider(TestWorkspaceContext.ForFolder(@"C:\Work\Folder"), AllTools());

            Assert.That(provider.GetUnsupportedWorkspaceReason("solution_tool"),
                Is.EqualTo("Tool 'solution_tool' did not run: it needs an open solution; a folder is open."));
            Assert.That(provider.GetUnsupportedWorkspaceReason("open_tool"), Is.Null);
            Assert.That(provider.GetUnsupportedWorkspaceReason("unknown_tool"), Is.Null);
        }

        [Test]
        public void ExecuteAsync_ToolOfAnotherWorkspace_DoesNotRunItAndNamesTheTool()
        {
            var solutionTool = new StubTool("solution_tool", WorkspaceSupport.Solution);
            var provider = CreateProvider(TestWorkspaceContext.ForFolder(@"C:\Work\Folder"), new IBuiltInTool[] { solutionTool });

            var ex = Assert.ThrowsAsync<InvalidOperationException>(
                () => provider.ExecuteAsync("solution_tool", new Dictionary<string, object>(), CancellationToken.None));

            Assert.That(ex.Message, Does.Contain("solution_tool"));
            Assert.That(ex.Message, Does.Contain("an open solution"));
            Assert.That(ex.Message, Does.Contain("a folder is open"));
            Assert.That(solutionTool.Calls, Is.Zero, "the tool must not run");
        }

        [Test]
        public void ExecuteAsync_ToolOfTheOpenWorkspace_RunsIt()
        {
            var openTool = new StubTool("open_tool", WorkspaceSupport.SolutionOrFolder);
            var provider = CreateProvider(TestWorkspaceContext.ForFolder(@"C:\Work\Folder"), new IBuiltInTool[] { openTool });

            Assert.DoesNotThrowAsync(() => provider.ExecuteAsync("open_tool", new Dictionary<string, object>(), CancellationToken.None));
            Assert.That(openTool.Calls, Is.EqualTo(1));
        }

        [Test]
        public void IsSupportedInWorkspace_IgnoresTheUserSetting()
        {
            var config = new ToolsConfigFile
            {
                Tools = new List<ToolConfig> { new ToolConfig { Id = "open_tool", Enabled = false } }
            };
            var configManager = new Mock<IToolsConfigManager>();
            configManager.SetupGet(c => c.Current).Returns(config);

            var workspace = TestWorkspaceContext.ForSolution(@"C:\Work\Solution");
            var provider = CreateProvider(workspace, AllTools(), configManager.Object);

            Assert.That(provider.IsSupportedInWorkspace("open_tool"), Is.True, "switched off by the user is not the same as unsupported here");
            Assert.That(provider.IsSupportedInWorkspace("solution_tool"), Is.True);
            Assert.That(provider.IsSupportedInWorkspace("folder_tool"), Is.False);
            Assert.That(provider.IsSupportedInWorkspace("unknown_tool"), Is.False);
        }
    }
}
