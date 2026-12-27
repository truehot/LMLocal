using System.Collections.Generic;
using System.Threading.Tasks;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Application.Chat;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common;
using LMLocal.Infrastructure.WebView.Controllers;
using Moq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure
{
    /// <summary>JSON the page receives for the "/" list and the status bar tip.</summary>
    [TestFixture]
    public class WebViewHostControllerSkillsTests
    {
        [Test]
        public async Task GetSkillsInfoAsync_ReturnsTheListTheLargeFlagAndTheSkippedFolders()
        {
            var info = new SkillsInfo(
                SkillsMode.Auto,
                new List<SkillInfo>
                {
                    new SkillInfo("ui-design", "UI rules", @"C:\repo\.lmlocal\skills\ui-design", "body", 31000, true)
                },
                new List<SkippedSkill>
                {
                    new SkippedSkill("broken", @"C:\repo\.lmlocal\skills\broken", "YAML error at line 3")
                });

            string json = await CreateController(info).GetSkillsInfoAsync().ConfigureAwait(false);

            var parsed = JObject.Parse(json);

            Assert.That(parsed.Value<string>("mode"), Is.EqualTo(SkillsMode.Auto));

            var skill = parsed["skills"][0];
            Assert.That(skill.Value<string>("name"), Is.EqualTo("ui-design"));
            Assert.That(skill.Value<string>("description"), Is.EqualTo("UI rules"));
            Assert.That(skill.Value<string>("folder"), Is.EqualTo(@"C:\repo\.lmlocal\skills\ui-design"));
            Assert.That(skill.Value<int>("size"), Is.EqualTo(31000));
            Assert.That(skill.Value<bool>("large"), Is.True);

            var skipped = parsed["skipped"][0];
            Assert.That(skipped.Value<string>("name"), Is.EqualTo("broken"));
            Assert.That(skipped.Value<string>("reason"), Is.EqualTo("YAML error at line 3"));
        }

        [Test]
        public async Task GetSkillsInfoAsync_Off_ReturnsTheModeWithoutSkills()
        {
            string json = await CreateController(new SkillsInfo(SkillsMode.Off, new List<SkillInfo>(), new List<SkippedSkill>()))
                .GetSkillsInfoAsync().ConfigureAwait(false);

            var parsed = JObject.Parse(json);

            Assert.That(parsed.Value<string>("mode"), Is.EqualTo(SkillsMode.Off));
            Assert.That(((JArray)parsed["skills"]).Count, Is.EqualTo(0));
        }

        [Test]
        public async Task GetSkillsInfoAsync_RescansTheFoldersOnEveryCall()
        {
            var catalog = new Mock<ISkillCatalog>();
            catalog.Setup(c => c.GetSkills()).Returns(new SkillsInfo(SkillsMode.Auto, new List<SkillInfo>(), new List<SkippedSkill>()));

            var controller = new WebViewHostController(
                new Mock<IDebuggerContextService>().Object,
                new Mock<IWorkspaceContext>().Object,
                new Mock<IPathResolver>().Object,
                () => null,
                new Mock<IChatHistoryManager>().Object,
                new Mock<IProjectInstructionsProvider>().Object,
                catalog.Object);

            await controller.GetSkillsInfoAsync().ConfigureAwait(false);
            await controller.GetSkillsInfoAsync().ConfigureAwait(false);

            catalog.Verify(c => c.Refresh(), Times.Exactly(2));
        }

        private static WebViewHostController CreateController(SkillsInfo info)
        {
            var catalog = new Mock<ISkillCatalog>();
            catalog.Setup(c => c.GetSkills()).Returns(info);

            return new WebViewHostController(
                new Mock<IDebuggerContextService>().Object,
                new Mock<IWorkspaceContext>().Object,
                new Mock<IPathResolver>().Object,
                () => null,
                new Mock<IChatHistoryManager>().Object,
                new Mock<IProjectInstructionsProvider>().Object,
                catalog.Object);
        }
    }
}
