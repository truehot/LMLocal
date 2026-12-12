using System.Collections.Generic;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Application.Skills;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Application
{
    /// <summary>Resolving the "/name task" form of a prompt against the skills of the solution.</summary>
    [TestFixture]
    public class SkillInvocationTests
    {
        private const string Folder = @"C:\repo\.lmlocal\skills\ui-design";

        [Test]
        public void Apply_NameAndTask_SendsTheSkillTextAndTheTask()
        {
            var result = SkillInvocation.Apply("/ui-design make the settings dialog", Skills());

            Assert.That(result, Is.Not.Null);
            Assert.That(result.SkillName, Is.EqualTo("ui-design"));
            Assert.That(result.DisplayText, Is.EqualTo("/ui-design make the settings dialog"));
            Assert.That(result.ModelPrompt, Does.Contain("ui-design"));
            Assert.That(result.ModelPrompt, Does.Contain(Folder));
            Assert.That(result.ModelPrompt, Does.Contain("How UI is built here"));
            Assert.That(result.ModelPrompt, Does.Contain("make the settings dialog"));
        }

        [Test]
        public void Apply_NameInAnotherCase_IsResolved()
        {
            var result = SkillInvocation.Apply("/UI-Design do it", Skills());

            Assert.That(result, Is.Not.Null);
            Assert.That(result.SkillName, Is.EqualTo("ui-design"));
        }

        [Test]
        public void Apply_NameWithoutTask_SendsOnlyTheSkill()
        {
            var result = SkillInvocation.Apply("/ui-design", Skills());

            Assert.That(result, Is.Not.Null);
            Assert.That(result.ModelPrompt, Does.Contain("How UI is built here"));
        }

        [Test]
        public void Apply_ArgumentsPlaceholder_IsReplacedByTheTask()
        {
            var skill = new SkillInfo("ui-design", "d", Folder, "Do this: $ARGUMENTS", 10, false);

            var result = SkillInvocation.Apply("/ui-design make the dialog", new List<SkillInfo> { skill });

            Assert.That(result.ModelPrompt, Does.Contain("Do this: make the dialog"));
            Assert.That(result.ModelPrompt, Does.Not.Contain(SkillInvocation.ArgumentsPlaceholder));
        }

        [Test]
        public void Apply_UnknownName_LeavesThePromptAsItIs()
        {
            Assert.That(SkillInvocation.Apply("/unknown do it", Skills()), Is.Null);
        }

        [Test]
        public void Apply_PromptWithoutASlash_IsNotChanged()
        {
            Assert.That(SkillInvocation.Apply("please look at the file", Skills()), Is.Null);
        }

        [Test]
        public void Apply_PromptThatStartsWithAPath_IsNotChanged()
        {
            Assert.That(SkillInvocation.Apply("/some/path/secrets read it", Skills()), Is.Null);
            Assert.That(SkillInvocation.Apply("/some\\path read it", Skills()), Is.Null);
        }

        [Test]
        public void Apply_EmptyField_IsNotChanged()
        {
            Assert.That(SkillInvocation.Apply("", Skills()), Is.Null);
            Assert.That(SkillInvocation.Apply(null, Skills()), Is.Null);
        }

        [Test]
        public void Apply_NoSkills_LeavesThePromptAsItIs()
        {
            Assert.That(SkillInvocation.Apply("/ui-design do it", new List<SkillInfo>()), Is.Null);
        }

        private static List<SkillInfo> Skills()
        {
            return new List<SkillInfo>
            {
                new SkillInfo("ui-design", "UI rules", Folder, "How UI is built here", 100, false)
            };
        }
    }
}
