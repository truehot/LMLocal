using System.Threading;
using System.Threading.Tasks;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Application.Tool;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Implementations;
using LMLocal.Infrastructure.Tooling.ConsoleCommands;
using Moq;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Tooling
{
    /// <summary>The approval rules of <c>run_command</c>: the setting decides between asking every time and allowing every call; a session permission covers one command in one folder.</summary>
    [TestFixture]
    public class RunCommandApprovalRulesTests
    {
        private Mock<ISettingsManager> _settings;
        private RunCommandApprovalRules _rules;

        [SetUp]
        public void SetUp()
        {
            _settings = new Mock<ISettingsManager>();
            _settings.SetupGet(s => s.Current).Returns(new AppSettings { EnableAiTools = true, EnableRunCommand = true, RunCommandApprovalMode = ToolApprovalModes.Ask });
            _rules = new RunCommandApprovalRules(_settings.Object);
        }

        [TestCase("ask", ToolApprovalModes.Ask)]
        [TestCase("allow", ToolApprovalModes.Allow)]
        [TestCase("ALLOW", ToolApprovalModes.Allow)]
        [TestCase("session", ToolApprovalModes.Ask)]
        [TestCase("something", ToolApprovalModes.Ask)]
        [TestCase(null, ToolApprovalModes.Ask)]
        public async Task Mode_ComesFromTheSetting(string mode, string expected)
        {
            _settings.SetupGet(s => s.Current).Returns(new AppSettings { EnableAiTools = true, EnableRunCommand = true, RunCommandApprovalMode = mode });

            ToolApprovalRequirement requirement = await _rules.GetRequirementAsync(RunCommand.Name);

            Assert.That(requirement.Required, Is.True);
            Assert.That(requirement.Mode, Is.EqualTo(expected));
        }

        [Test]
        public async Task Requirement_IsExactCallOnlyAndJournalsCommands()
        {
            ToolApprovalRequirement requirement = await _rules.GetRequirementAsync(RunCommand.Name);

            Assert.That(requirement.ServerName, Is.EqualTo(RunCommandApprovalRules.ServerName));
            Assert.That(requirement.ToolName, Is.EqualTo(RunCommand.Name));
            Assert.That(requirement.ExactCallOnly, Is.True);
            Assert.That(requirement.AllowedByConfig, Is.False);
            Assert.That(requirement.Journal, Is.EqualTo(ToolApprovalJournals.Command));
        }

        [TestCase("Run_Command")]
        [TestCase("RUN_COMMAND")]
        public async Task NameInAnotherCase_StillNeedsTheCard(string toolName)
        {
            ToolApprovalRequirement requirement = await _rules.GetRequirementAsync(toolName);

            Assert.That(requirement.Required, Is.True);
            Assert.That(requirement.ToolName, Is.EqualTo(RunCommand.Name));
        }

        [Test]
        public async Task BuiltInToolsOff_NameIsLeftToTheMcpRules()
        {
            _settings.SetupGet(s => s.Current).Returns(new AppSettings { EnableAiTools = false, EnableRunCommand = true });

            ToolApprovalRequirement requirement = await _rules.GetRequirementAsync(RunCommand.Name);

            Assert.That(requirement.Required, Is.False);
        }

        [Test]
        public async Task OtherTool_IsNotRequired()
        {
            ToolApprovalRequirement requirement = await _rules.GetRequirementAsync("read_file_lines");

            Assert.That(requirement.Required, Is.False);
        }

        [Test]
        public async Task SetAlwaysAllow_StoresNothing()
        {
            await _rules.SetAlwaysAllowAsync(await _rules.GetRequirementAsync(RunCommand.Name));

            _settings.Verify(s => s.SaveAsync(It.IsAny<AppSettings>(), It.IsAny<CancellationToken>()), Times.Never);
        }
    }
}
