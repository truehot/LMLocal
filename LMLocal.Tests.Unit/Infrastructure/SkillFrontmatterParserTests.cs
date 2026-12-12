using LMLocal.Infrastructure.Skills;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure
{
    /// <summary>Reading the frontmatter of SKILL.md with YamlDotNet.</summary>
    [TestFixture]
    public class SkillFrontmatterParserTests
    {
        [Test]
        public void Parse_PlainFrontmatter_ReturnsNameDescriptionAndBody()
        {
            const string text = "---\nname: ui-design\ndescription: How UI is built here\n---\n\nUse the shared colors.\n";

            var result = SkillFrontmatterParser.Parse(text);

            Assert.That(result.Error, Is.Null);
            Assert.That(result.Name, Is.EqualTo("ui-design"));
            Assert.That(result.Description, Is.EqualTo("How UI is built here"));
            Assert.That(result.Body, Is.EqualTo("Use the shared colors."));
        }

        [Test]
        public void Parse_FoldedDescription_IsOneLine()
        {
            const string text = "---\nname: a\ndescription: >\n  first part\n  second part\n---\nbody";

            var result = SkillFrontmatterParser.Parse(text);

            Assert.That(result.Error, Is.Null);
            Assert.That(result.Description, Is.EqualTo("first part second part"));
        }

        [Test]
        public void Parse_LiteralDescription_KeepsLineBreaks()
        {
            const string text = "---\nname: a\ndescription: |\n  first line\n  second line\n---\nbody";

            var result = SkillFrontmatterParser.Parse(text);

            Assert.That(result.Description, Does.Contain("first line"));
            Assert.That(result.Description, Does.Contain("second line"));
        }

        [Test]
        public void Parse_QuotedValues_AreUnquoted()
        {
            const string text = "---\nname: \"ui: design\"\ndescription: 'quoted description'\n---\nbody";

            var result = SkillFrontmatterParser.Parse(text);

            Assert.That(result.Error, Is.Null);
            Assert.That(result.Name, Is.EqualTo("ui: design"));
            Assert.That(result.Description, Is.EqualTo("quoted description"));
        }

        [Test]
        public void Parse_BrokenYaml_ReportsTheLineOfTheFile()
        {
            const string text = "---\nname: ui-design\ndescription: \"not closed\n---\nbody";

            var result = SkillFrontmatterParser.Parse(text);

            Assert.That(result.Error, Does.Contain("YAML error at line 3"));
            Assert.That(result.Name, Is.Null);
        }

        [Test]
        public void Parse_ErrorInTheMiddle_ReportsItsOwnLine()
        {
            const string text = "---\nname: ui-design\ndescription: a: b\nother: 1\n---\nbody";

            var result = SkillFrontmatterParser.Parse(text);

            Assert.That(result.Error, Does.Contain("YAML error at line 3"));
        }

        [Test]
        public void Parse_UnclosedFrontmatter_IsAnError()
        {
            const string text = "---\nname: ui-design\nbody without the closing delimiter";

            var result = SkillFrontmatterParser.Parse(text);

            Assert.That(result.Error, Does.Contain("not closed"));
        }

        [Test]
        public void Parse_WithoutFrontmatter_WholeTextIsTheBody()
        {
            const string text = "# Just a note\n\nNo frontmatter here.";

            var result = SkillFrontmatterParser.Parse(text);

            Assert.That(result.Error, Is.Null);
            Assert.That(result.Name, Is.Null);
            Assert.That(result.Description, Is.Null);
            Assert.That(result.Body, Is.EqualTo(text));
        }

        [Test]
        public void Parse_WithoutNameOrDescription_LeavesThemNull()
        {
            const string text = "---\nother: value\n---\nbody";

            var result = SkillFrontmatterParser.Parse(text);

            Assert.That(result.Error, Is.Null);
            Assert.That(result.Name, Is.Null);
            Assert.That(result.Description, Is.Null);
            Assert.That(result.Body, Is.EqualTo("body"));
        }

        [Test]
        public void Parse_InvocationKeysDoNotHideTheSkill()
        {
            const string text = "---\nname: a\ndescription: d\nuser-invocable: false\ndisable-model-invocation: true\n---\nbody";

            var result = SkillFrontmatterParser.Parse(text);

            Assert.That(result.Error, Is.Null);
            Assert.That(result.Name, Is.EqualTo("a"));
            Assert.That(result.Description, Is.EqualTo("d"));
        }

        [Test]
        public void Parse_LongDescription_IsReturnedWhole()
        {
            string description = new string('d', 1500);
            string text = "---\nname: a\ndescription: " + description + "\n---\nbody";

            var result = SkillFrontmatterParser.Parse(text);

            Assert.That(result.Description.Length, Is.EqualTo(1500));
        }

        [Test]
        public void Parse_BomAndCrlf_AreHandled()
        {
            const string text = "\uFEFF---\r\nname: a\r\ndescription: d\r\n---\r\nbody line\r\n";

            var result = SkillFrontmatterParser.Parse(text);

            Assert.That(result.Error, Is.Null);
            Assert.That(result.Name, Is.EqualTo("a"));
            Assert.That(result.Description, Is.EqualTo("d"));
            Assert.That(result.Body, Is.EqualTo("body line"));
        }
    }
}
