using System;
using System.Collections.Generic;
using System.Linq;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Application.SubAgents;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.SubAgents;
using LMLocal.Infrastructure.Tooling;
using LMLocal.Infrastructure.Tooling.BuiltInVs;
using LMLocal.Infrastructure.Tooling.Mcp.Abstractions;
using LMLocal.Tests.Unit.Internal.TestHelpers;
using Moq;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Tooling
{
    [TestFixture]
    public class ToolQueueProviderTests
    {
        private Mock<ISettingsManager> _settingsManagerMock;
        private Mock<IBuiltInVsToolProvider> _builtInMock;
        private Mock<IMcpToolManager> _mcpToolManagerMock;
        private Mock<ISubAgentsCatalog> _catalogMock;
        private Mock<ISubAgentsParallelPolicy> _parallelPolicyMock;
        private TestWorkspaceContext _workspace;
        private ToolQueueProvider _provider;

        private static SubAgentsConfig Config(params SubAgentDefinition[] agents)
        {
            var cfg = new SubAgentsConfig();
            cfg.Agents.AddRange(agents);
            return cfg;
        }

        private static SubAgentDefinition Agent(string id, List<string> allowedTools, bool enabled = true)
        {
            return new SubAgentDefinition
            {
                Id = id,
                Description = $"Agent {id}",
                CustomBaseUrl = "http://localhost:1234",
                Model = "m",
                Enabled = enabled,
                AllowedTools = allowedTools
            };
        }

        [SetUp]
        public void SetUp()
        {
            _settingsManagerMock = new Mock<ISettingsManager>();
            _builtInMock = new Mock<IBuiltInVsToolProvider>();
            _mcpToolManagerMock = new Mock<IMcpToolManager>();
            _catalogMock = new Mock<ISubAgentsCatalog>();
            _parallelPolicyMock = new Mock<ISubAgentsParallelPolicy>();

            _settingsManagerMock.SetupGet(s => s.Current)
                .Returns(new AppSettings { EnableAiTools = true, EnableSubAgents = true, EnableAiWriteTools = false });
            _mcpToolManagerMock.Setup(m => m.GetMcpToolDefinitions())
                .Returns(new List<ToolDefinition>().AsReadOnly());

            _workspace = TestWorkspaceContext.ForSolution(@"C:\Work\Solution");

            _provider = new ToolQueueProvider(
                _settingsManagerMock.Object,
                _builtInMock.Object,
                _mcpToolManagerMock.Object,
                _catalogMock.Object,
                _parallelPolicyMock.Object,
                _workspace);
        }

        private void SetBuiltIn(params ToolDefinition[] tools)
        {
            _builtInMock.Setup(b => b.GetAllToolDefinitions())
                .Returns(tools.ToList().AsReadOnly());
            foreach (var t in tools)
            {
                _builtInMock.Setup(b => b.GetToolAccessLevel(t.Name))
                    .Returns(ToolAccessLevel.ReadOnly);
                // Agent visibility resolves allowed names against the built-in registry (mode-independent),
                // so every registered tool must answer ToolExists=true even when mode filtering drops it.
                _builtInMock.Setup(b => b.ToolExists(t.Name)).Returns(true);

                // A tool that works in the open workspace is shown without its unsupported ones; the workspace rule has its own tests.
                _builtInMock.Setup(b => b.IsSupportedInWorkspace(t.Name)).Returns(true);
            }
        }

        private void SetSnapshot(SubAgentsConfig config)
        {
            _catalogMock.Setup(c => c.TryGetSnapshot()).Returns(config);
        }

        // =====================================================================
        // GetMainQueue
        // =====================================================================

        [Test]
        public void GetMainQueue_WithoutWriteMode_HidesRunCommand()
        {
            SetBuiltIn(new ToolDefinition { Name = "run_command" });
            _builtInMock.Setup(b => b.GetToolAccessLevel("run_command"))
                .Returns(ToolAccessLevel.FullAccess);

            Assert.That(_provider.GetMainQueue().Definitions.Select(d => d.Name), Does.Not.Contain("run_command"));
        }

        [Test]
        public void GetMainQueue_WhenSubAgentsDisabled_IncludesBuiltInAndMcp()
        {
            _settingsManagerMock.SetupGet(s => s.Current)
                .Returns(new AppSettings { EnableAiTools = true, EnableSubAgents = false });
            SetBuiltIn(new ToolDefinition { Name = "read_file_lines" });
            _mcpToolManagerMock.Setup(m => m.GetMcpToolDefinitions())
                .Returns(new List<ToolDefinition> { new ToolDefinition { Name = "mcp_tool" } }.AsReadOnly());

            var names = _provider.GetMainQueue().Definitions.Select(d => d.Name);

            Assert.That(names, Is.EquivalentTo(new[] { "read_file_lines", "mcp_tool" }));
        }

        [Test]
        public void GetMainQueue_WhenAiToolsDisabled_ReturnsEmpty()
        {
            _settingsManagerMock.SetupGet(s => s.Current)
                .Returns(new AppSettings { EnableAiTools = false, EnableSubAgents = false });

            Assert.That(_provider.GetMainQueue().Definitions, Is.Empty);
        }

        [Test]
        public void GetMainQueue_ReasoningOnlyAgent_AlwaysVisible()
        {
            SetBuiltIn(new ToolDefinition { Name = "read_file_lines" });
            SetSnapshot(Config(Agent("reasoner", new List<string>())));

            var names = _provider.GetMainQueue().Definitions.Select(d => d.Name);

            Assert.That(names, Is.EquivalentTo(new[] { "read_file_lines", "reasoner" }));
        }

        [Test]
        public void GetMainQueue_Ownership_HidesOwnedBuiltIn()
        {
            SetBuiltIn(
                new ToolDefinition { Name = "read_file_lines" },
                new ToolDefinition { Name = "search_file_content" });
            SetSnapshot(Config(Agent("research", new List<string> { "read_file_lines" })));

            var names = _provider.GetMainQueue().Definitions.Select(d => d.Name);

            Assert.That(names, Is.EquivalentTo(new[] { "search_file_content", "research" }));
        }

        [Test]
        public void GetMainQueue_SharedTool_StaysWithMainModelAndAgent()
        {
            SetBuiltIn(
                new ToolDefinition { Name = "read_file_lines" },
                new ToolDefinition { Name = "search_file_content" });
            var config = Config(Agent("explorer", new List<string> { "read_file_lines", "search_file_content" }));
            config.SharedTools = new List<string> { " READ_FILE_LINES " };
            SetSnapshot(config);

            var names = _provider.GetMainQueue().Definitions.Select(d => d.Name);

            Assert.That(names, Is.EquivalentTo(new[] { "read_file_lines", "explorer" }));
        }

        [Test]
        public void GetMainQueue_SharedToolNotOwned_ChangesNothing()
        {
            SetBuiltIn(
                new ToolDefinition { Name = "read_file_lines" },
                new ToolDefinition { Name = "search_file_content" });
            var config = Config(Agent("explorer", new List<string> { "search_file_content" }));
            config.SharedTools = new List<string> { "read_file_lines", "ghost_tool", "" };
            SetSnapshot(config);

            var names = _provider.GetMainQueue().Definitions.Select(d => d.Name);

            Assert.That(names, Is.EquivalentTo(new[] { "read_file_lines", "explorer" }));
        }

        [Test]
        public void GetMainQueue_NonEmptyAllowlistAllUnavailable_ExcludesAgent()
        {
            // Registered in the built-in registry but gated by the current mode: the agent would have
            // nothing to run with, so it must not be offered to the model.
            SetBuiltIn(new ToolDefinition { Name = "build_solution" });
            _builtInMock.Setup(b => b.GetToolAccessLevel("build_solution"))
                .Returns(ToolAccessLevel.Execution);
            SetSnapshot(Config(Agent("research", new List<string> { "build_solution" })));

            Assert.That(_provider.GetMainQueue().Definitions, Is.Empty);
        }

        [Test]
        public void GetMainQueue_PartiallyAvailableAllowlist_ExcludesAgentAndReleasesTools()
        {
            // build_subagent shape in read-only mode: read-only tools are available, execution tools are gated.
            SetBuiltIn(
                new ToolDefinition { Name = "read_file_lines" },
                new ToolDefinition { Name = "build_solution" });
            _builtInMock.Setup(b => b.GetToolAccessLevel("build_solution"))
                .Returns(ToolAccessLevel.Execution);
            SetSnapshot(Config(Agent("builder", new List<string> { "read_file_lines", "build_solution" })));

            var names = _provider.GetMainQueue().Definitions.Select(d => d.Name).ToList();

            // The agent cannot run (build_solution is gated), so it must not be offered to the model...
            Assert.That(names, Does.Not.Contain("builder"));
            // ...and because it is hidden it no longer owns its available tool.
            Assert.That(names, Does.Contain("read_file_lines"));
        }

        [Test]
        public void GetMainQueue_PartiallyAvailableAllowlist_ShowsAgentInWriteMode()
        {
            _settingsManagerMock.SetupGet(s => s.Current)
                .Returns(new AppSettings { EnableAiTools = true, EnableSubAgents = true, EnableAiWriteTools = true });

            SetBuiltIn(
                new ToolDefinition { Name = "read_file_lines" },
                new ToolDefinition { Name = "build_solution" });
            _builtInMock.Setup(b => b.GetToolAccessLevel("build_solution"))
                .Returns(ToolAccessLevel.Execution);
            SetSnapshot(Config(Agent("builder", new List<string> { "read_file_lines", "build_solution" })));

            var names = _provider.GetMainQueue().Definitions.Select(d => d.Name).ToList();

            // Every allowed tool is available now, so the agent is visible and owns both tools.
            Assert.That(names, Is.EquivalentTo(new[] { "builder" }));
        }

        [Test]
        public void GetMainQueue_UnknownToolInAllowlist_DoesNotHideAgent()
        {
            SetBuiltIn(new ToolDefinition { Name = "read_file_lines" });
            SetSnapshot(Config(Agent("researcher", new List<string> { "read_file_lines", "ghost_tool" })));

            var names = _provider.GetMainQueue().Definitions.Select(d => d.Name).ToList();

            // Unknown names never execute inside a SubAgent, so they must not affect visibility.
            Assert.That(names, Does.Contain("researcher"));
            Assert.That(names, Does.Not.Contain("read_file_lines"));
        }

        [Test]
        public void GetMainQueue_WriteMode_AllowsWriteToolsAndShowsAgent()
        {
            _settingsManagerMock.SetupGet(s => s.Current)
                .Returns(new AppSettings { EnableAiTools = true, EnableSubAgents = true, EnableAiWriteTools = true });

            var writeTool = new ToolDefinition { Name = "replace_file_content" };
            SetBuiltIn(writeTool);
            _builtInMock.Setup(b => b.GetToolAccessLevel("replace_file_content"))
                .Returns(ToolAccessLevel.FullAccess);
            SetSnapshot(Config(Agent("editor", new List<string> { "replace_file_content" })));

            var names = _provider.GetMainQueue().Definitions.Select(d => d.Name);

            Assert.That(names, Is.EquivalentTo(new[] { "editor" }));
        }

        [Test]
        public void GetMainQueue_IncludesMcpTools()
        {
            SetBuiltIn(new ToolDefinition { Name = "read_file_lines" });
            _mcpToolManagerMock.Setup(m => m.GetMcpToolDefinitions())
                .Returns(new List<ToolDefinition> { new ToolDefinition { Name = "mcp_tool" } }.AsReadOnly());
            SetSnapshot(Config(Agent("reasoner", new List<string>())));

            var names = _provider.GetMainQueue().Definitions.Select(d => d.Name);

            Assert.That(names, Is.EquivalentTo(new[] { "read_file_lines", "reasoner", "mcp_tool" }));
        }

        [Test]
        public void GetMainQueue_WhenAiToolsDisabled_KeepsMcpTools()
        {
            _settingsManagerMock.SetupGet(s => s.Current)
                .Returns(new AppSettings { EnableAiTools = false, EnableSubAgents = false });
            SetBuiltIn(new ToolDefinition { Name = "read_file_lines" });
            _mcpToolManagerMock.Setup(m => m.GetMcpToolDefinitions())
                .Returns(new List<ToolDefinition> { new ToolDefinition { Name = "mcp_tool" } }.AsReadOnly());

            Assert.That(_provider.GetMainQueue().Definitions.Select(d => d.Name), Is.EqualTo(new[] { "mcp_tool" }));
        }

        [Test]
        public void GetMainQueue_BuiltInAndMcpToolOfOneServerName_AreBothOffered()
        {
            SetBuiltIn(new ToolDefinition { Name = "run_command" });
            _mcpToolManagerMock.Setup(m => m.GetMcpToolDefinitions())
                .Returns(new List<ToolDefinition> { new ToolDefinition { Name = "mcp__github__run_command" } }.AsReadOnly());

            var names = _provider.GetMainQueue().Definitions.Select(d => d.Name);

            Assert.That(names, Is.EquivalentTo(new[] { "run_command", "mcp__github__run_command" }),
                "the server prefix keeps the MCP tool out of the way of the built-in one");
        }

        [Test]
        public void GetMainQueue_WhenAServerConnectsLater_AddsItsTools()
        {
            SetBuiltIn(new ToolDefinition { Name = "read_file_lines" });
            Assert.That(_provider.GetMainQueue().Definitions.Select(d => d.Name), Is.EqualTo(new[] { "read_file_lines" }));

            _mcpToolManagerMock.Setup(m => m.GetMcpToolDefinitions())
                .Returns(new List<ToolDefinition> { new ToolDefinition { Name = "mcp_tool" } }.AsReadOnly());

            Assert.That(_provider.GetMainQueue().Definitions.Select(d => d.Name), Is.EquivalentTo(new[] { "read_file_lines", "mcp_tool" }));
        }

        [Test]
        public void GetMainQueue_WhenAServerChangesAToolAndKeepsItsName_OffersTheNewDefinition()
        {
            SetBuiltIn();
            _mcpToolManagerMock.Setup(m => m.GetMcpToolDefinitions())
                .Returns(new List<ToolDefinition> { new ToolDefinition { Name = "mcp__docs__search", Description = "old" } }.AsReadOnly());
            ToolQueue before = _provider.GetMainQueue();
            Assert.That(_provider.GetMainQueue(), Is.SameAs(before), "nothing changed, so the queue is kept");

            _mcpToolManagerMock.Setup(m => m.GetMcpToolDefinitions())
                .Returns(new List<ToolDefinition> { new ToolDefinition { Name = "mcp__docs__search", Description = "new" } }.AsReadOnly());

            Assert.That(_provider.GetMainQueue().Definitions.Single().Description, Is.EqualTo("new"));
        }

        [Test]
        public void GetMainQueue_CachesUntilSnapshotChanges()
        {
            var config1 = Config(Agent("reasoner", new List<string>()));
            SetSnapshot(config1);

            var first = _provider.GetMainQueue();
            var second = _provider.GetMainQueue();
            Assert.That(first, Is.SameAs(second));

            var config2 = Config(Agent("reasoner", new List<string>()));
            SetSnapshot(config2);

            var third = _provider.GetMainQueue();
            Assert.That(third, Is.Not.SameAs(first));
        }

        [Test]
        public void GetMainQueue_AgentDescription_OmitsRunLimits()
        {
            SetBuiltIn(new ToolDefinition { Name = "read_file_lines" });
            var agent = new SubAgentDefinition
            {
                Id = "editor",
                Description = "Edits files.",
                CustomBaseUrl = "http://localhost:1234",
                Model = "m",
                MaxRounds = 35,
                TimeoutSeconds = 180,
                AllowedTools = new List<string> { "read_file_lines" }
            };
            SetSnapshot(Config(agent));

            var def = _provider.GetMainQueue().Definitions.Single(d => d.Name == "editor");

            Assert.That(def.Description, Is.EqualTo("Edits files."));
        }

        [Test]
        public void GetMainQueue_AgentDescription_WithoutLimits_KeepsOriginal()
        {
            SetBuiltIn(new ToolDefinition { Name = "read_file_lines" });
            SetSnapshot(Config(Agent("reasoner", new List<string>())));

            var def = _provider.GetMainQueue().Definitions.Single(d => d.Name == "reasoner");

            Assert.That(def.Description, Is.EqualTo("Agent reasoner"));
        }

        [Test]
        public void GetMainQueue_AgentDescription_ParallelAgent_AppendsParallelHint()
        {
            SetBuiltIn(new ToolDefinition { Name = "read_file_lines" });
            SetSnapshot(Config(
                Agent("reader", new List<string> { "read_file_lines" }),
                Agent("reasoner", new List<string>())));
            _parallelPolicyMock.Setup(p => p.IsParallelEnabled("reader")).Returns(true);

            var defs = _provider.GetMainQueue().Definitions;

            Assert.That(defs.Single(d => d.Name == "reader").Description,
                Is.EqualTo("Agent reader Safe to call several times in parallel."));
            Assert.That(defs.Single(d => d.Name == "reasoner").Description,
                Is.EqualTo("Agent reasoner"));
        }

        // =====================================================================
        // GetSubAgentQueue
        // =====================================================================

        [Test]
        public void GetSubAgentQueue_IntersectsAllowedWithBuiltIn()
        {
            SetBuiltIn(
                new ToolDefinition { Name = "read_file_lines" },
                new ToolDefinition { Name = "search_file_content" });

            var request = new SubAgentRunRequest
            {
                AgentName = "research",
                AllowedTools = new List<string> { "read_file_lines", "ghost" }
            };

            var queue = _provider.GetSubAgentQueue(request);

            Assert.That(queue.IsSubAgent, Is.True);
            Assert.That(queue.SubAgentName, Is.EqualTo("research"));
            Assert.That(queue.Definitions.Select(d => d.Name), Is.EquivalentTo(new[] { "read_file_lines" }));
        }

        [Test]
        public void GetSubAgentQueue_WriteGate_BlocksWriteToolsInReadMode()
        {
            var writeTool = new ToolDefinition { Name = "replace_file_content" };
            SetBuiltIn(writeTool);
            _builtInMock.Setup(b => b.GetToolAccessLevel("replace_file_content"))
                .Returns(ToolAccessLevel.FullAccess);

            var request = new SubAgentRunRequest
            {
                AgentName = "editor",
                AllowedTools = new List<string> { "replace_file_content" }
            };

            Assert.That(_provider.GetSubAgentQueue(request).Definitions, Is.Empty);
        }

        [Test]
        public void GetSubAgentQueue_NeverIncludesAgentsOrMcp()
        {
            SetBuiltIn(new ToolDefinition { Name = "read_file_lines" });
            _mcpToolManagerMock.Setup(m => m.GetMcpToolDefinitions())
                .Returns(new List<ToolDefinition> { new ToolDefinition { Name = "mcp_tool" } }.AsReadOnly());
            _catalogMock.Setup(c => c.TryGetSnapshot())
                .Returns(Config(Agent("research", new List<string>())));

            var request = new SubAgentRunRequest
            {
                AgentName = "research",
                AllowedTools = new List<string> { "research", "mcp_tool", "read_file_lines" }
            };

            Assert.That(
                _provider.GetSubAgentQueue(request).Definitions.Select(d => d.Name),
                Is.EquivalentTo(new[] { "read_file_lines" }));
        }

        [Test]
        public void GetSubAgentQueue_EmptyAllowed_ReturnsEmpty()
        {
            var request = new SubAgentRunRequest
            {
                AgentName = "reasoner",
                AllowedTools = new List<string>()
            };

            Assert.That(_provider.GetSubAgentQueue(request).Definitions, Is.Empty);
        }

        [Test]
        public void GetSubAgentQueue_RunCommandRequiresConfirmation_IsNotGiven()
        {
            _settingsManagerMock.SetupGet(s => s.Current)
                .Returns(new AppSettings { EnableAiTools = true, EnableSubAgents = true, EnableAiWriteTools = true, EnableRunCommand = true });
            SetBuiltIn(new ToolDefinition { Name = "run_command" });
            _builtInMock.Setup(b => b.GetToolAccessLevel("run_command"))
                .Returns(ToolAccessLevel.FullAccess);
            _builtInMock.Setup(b => b.RequiresConfirmation("run_command"))
                .Returns(true);

            var request = new SubAgentRunRequest
            {
                AgentName = "runner",
                AllowedTools = new List<string> { "run_command" }
            };

            Assert.That(_provider.GetSubAgentQueue(request).Definitions, Is.Empty);
        }

        // =====================================================================
        // Workspace rule
        // =====================================================================

        [Test]
        public void GetMainQueue_AgentWithAToolOfAnotherWorkspace_StaysVisible()
        {
            SetBuiltIn(new ToolDefinition { Name = "read_file_lines" }, new ToolDefinition { Name = "get_symbol_info" });
            _builtInMock.Setup(b => b.IsSupportedInWorkspace("get_symbol_info")).Returns(false);
            SetSnapshot(Config(Agent("explorer", new List<string> { "read_file_lines", "get_symbol_info" })));

            Assert.That(_provider.GetMainQueue().Definitions.Select(d => d.Name), Is.EquivalentTo(new[] { "explorer" }),
                "the agent works without the tool that is not available in this workspace");
        }

        [Test]
        public void GetMainQueue_AgentWithoutAnyToolOfThisWorkspace_IsHidden()
        {
            SetBuiltIn(new ToolDefinition { Name = "get_symbol_info" });
            _builtInMock.Setup(b => b.IsSupportedInWorkspace("get_symbol_info")).Returns(false);
            SetSnapshot(Config(Agent("inspector", new List<string> { "get_symbol_info" })));

            Assert.That(_provider.GetMainQueue().Definitions.Select(d => d.Name), Does.Not.Contain("inspector"),
                "an agent with no tool that works here is not offered at all");
        }

        [Test]
        public void GetMainQueue_AgentWithAToolSwitchedOffByTheMode_IsStillHidden()
        {
            SetBuiltIn(new ToolDefinition { Name = "write_file" });
            _builtInMock.Setup(b => b.GetToolAccessLevel("write_file")).Returns(ToolAccessLevel.FullAccess);
            SetSnapshot(Config(Agent("writer", new List<string> { "write_file" })));

            Assert.That(_provider.GetMainQueue().Definitions, Is.Empty, "a tool hidden by the write mode is not the same as a tool of another workspace");
        }

        [Test]
        public void GetMainQueue_AfterTheWorkspaceChanges_ReturnsTheToolsOfTheNewWorkspace()
        {
            SetBuiltIn(new ToolDefinition { Name = "read_file_lines" }, new ToolDefinition { Name = "get_symbol_info" });
            SetSnapshot(Config(Agent("explorer", new List<string> { "read_file_lines" })));

            Assert.That(_provider.GetMainQueue().Definitions.Select(d => d.Name), Does.Contain("get_symbol_info"));

            _builtInMock.Setup(b => b.IsSupportedInWorkspace("get_symbol_info")).Returns(false);
            _builtInMock.Setup(b => b.GetAllToolDefinitions())
                .Returns(new List<ToolDefinition> { new ToolDefinition { Name = "read_file_lines" } }.AsReadOnly());

            Assert.That(_provider.GetMainQueue().Definitions.Select(d => d.Name), Is.EquivalentTo(new[] { "explorer" }));
        }

        [Test]
        public void GetMainQueue_WhenOnlyTheReasonOfAMissingToolChanges_RebuildsTheAgents()
        {
            // get_symbol_info is switched off by the user, so the list of available tools is the same in a folder and in a solution.
            SetBuiltIn(new ToolDefinition { Name = "read_file_lines" });
            _builtInMock.Setup(b => b.ToolExists("get_symbol_info")).Returns(true);
            _builtInMock.Setup(b => b.IsSupportedInWorkspace("get_symbol_info")).Returns(() => _workspace.Current.Kind == WorkspaceKind.Solution);
            SetSnapshot(Config(Agent("explorer", new List<string> { "read_file_lines", "get_symbol_info" })));

            _workspace.Set(WorkspaceInfo.Folder(@"C:\Work\Folder"));
            Assert.That(_provider.GetMainQueue().Definitions.Select(d => d.Name), Is.EquivalentTo(new[] { "explorer" }));

            _workspace.Set(WorkspaceInfo.Solution(@"C:\Work\Solution", @"C:\Work\Solution\Solution.sln"));
            Assert.That(_provider.GetMainQueue().Definitions.Select(d => d.Name), Is.EquivalentTo(new[] { "read_file_lines" }));
        }

        [Test]
        public void GetMainQueue_WhenTheWorkspaceChangesWhileTheQueueIsBuilt_DoesNotKeepIt()
        {
            SetBuiltIn(new ToolDefinition { Name = "read_file_lines" });
            SetSnapshot(Config(Agent("explorer", new List<string> { "read_file_lines" })));

            WorkspaceInfo solution = _workspace.Current;
            bool change = true;
            _builtInMock.Setup(b => b.IsSupportedInWorkspace("read_file_lines")).Returns(() =>
            {
                if (change)
                    _workspace.Set(WorkspaceInfo.Folder(@"C:\Work\Folder"));
                return true;
            });

            ToolQueue mixed = _provider.GetMainQueue();

            change = false;
            _workspace.Set(solution);

            Assert.That(_provider.GetMainQueue(), Is.Not.SameAs(mixed));
        }
    }
}
