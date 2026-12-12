using System;
using System.Collections.Generic;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Application.Skills;
using LMLocal.Core.Models;
using Moq;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Application
{
    /// <summary>The main chat request before it starts: a "/name task" prompt gets the skill text.</summary>
    [TestFixture]
    public class SkillPromptExpanderTests
    {
        private const string Folder = @"C:\repo\.lmlocal\skills\ui-design";

        [Test]
        public void Expand_SkillCall_PutsTheSkillTextIntoThePromptAndKeepsTheTypedText()
        {
            var catalog = Catalog();
            var context = new GenerateStreamContext { Prompt = "/ui-design make the settings dialog" };

            new SkillPromptExpander(catalog.Object).Expand(context);

            Assert.That(context.Prompt, Does.Contain("How UI is built here"));
            Assert.That(context.Prompt, Does.Contain("make the settings dialog"));
            Assert.That(context.DisplayText, Is.EqualTo("/ui-design make the settings dialog"));
            Assert.That(context.SkillName, Is.EqualTo("ui-design"));
            catalog.Verify(c => c.Refresh(), Times.Once);
        }

        [Test]
        public void Expand_PlainPrompt_LeavesTheContextAndDoesNotScan()
        {
            var catalog = Catalog();
            var context = new GenerateStreamContext { Prompt = "make the settings dialog" };

            new SkillPromptExpander(catalog.Object).Expand(context);

            Assert.That(context.Prompt, Is.EqualTo("make the settings dialog"));
            Assert.That(context.DisplayText, Is.Null);
            Assert.That(context.SkillName, Is.Null);
            catalog.Verify(c => c.Refresh(), Times.Never);
            catalog.Verify(c => c.GetSkills(), Times.Never);
        }

        [Test]
        public void Expand_UnknownName_LeavesThePrompt()
        {
            var context = new GenerateStreamContext { Prompt = "/review this file" };

            new SkillPromptExpander(Catalog().Object).Expand(context);

            Assert.That(context.Prompt, Is.EqualTo("/review this file"));
            Assert.That(context.SkillName, Is.Null);
        }

        [Test]
        public void Expand_CatalogFails_LeavesThePrompt()
        {
            var catalog = new Mock<ISkillCatalog>();
            catalog.Setup(c => c.GetSkills()).Throws(new InvalidOperationException("disk"));
            var context = new GenerateStreamContext { Prompt = "/ui-design make the settings dialog" };

            new SkillPromptExpander(catalog.Object).Expand(context);

            Assert.That(context.Prompt, Is.EqualTo("/ui-design make the settings dialog"));
            Assert.That(context.SkillName, Is.Null);
        }

        private static Mock<ISkillCatalog> Catalog()
        {
            var catalog = new Mock<ISkillCatalog>();
            catalog.Setup(c => c.GetSkills()).Returns(new SkillsInfo(
                SkillsMode.Auto,
                new List<SkillInfo> { new SkillInfo("ui-design", "UI rules", Folder, "How UI is built here.", 40, false) },
                new List<SkippedSkill>()));

            return catalog;
        }
    }
}
