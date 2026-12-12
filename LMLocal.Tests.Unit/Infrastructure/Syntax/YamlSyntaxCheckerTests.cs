using System.Collections.Generic;
using LMLocal.Infrastructure.Syntax;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Syntax
{
    [TestFixture]
    public class YamlSyntaxCheckerTests
    {
        [TestCase("a: 1\nb:\n  - x\n  - y\n")]
        [TestCase("a: 1\n---\nb: 2\n")]
        [TestCase("Value: !Ref MyParam\nOther: !Sub '${A}'\n")]
        [TestCase("ключ: значение\n")]
        [TestCase("")]
        [TestCase(null)]
        [TestCase("# only a comment\n")]
        [TestCase("\uFEFFa: 1\r\nb: 2\r\n")]
        public void ValidYaml_IsAccepted(string source)
        {
            Assert.That(new YamlSyntaxChecker().IsSyntaxValid(source, out List<SyntaxError> errors), Is.True);
            Assert.That(errors, Is.Empty);
        }

        [TestCase("a:\n  b: 1\n c: 2\n", 3)]
        [TestCase("a: 1\nb: b: c\n", 2)]
        [TestCase("a: 1\nb: \"not closed\nc: 3\n", 2)]
        public void InvalidYaml_ReportsTheLine(string source, int line)
        {
            Assert.That(new YamlSyntaxChecker().IsSyntaxValid(source, out List<SyntaxError> errors), Is.False);
            Assert.That(errors, Has.Count.EqualTo(1));
            Assert.That(errors[0].Id, Is.EqualTo("YAML-SYNTAX"));
            Assert.That(errors[0].StartLine, Is.EqualTo(line));
            Assert.That(errors[0].StartColumn, Is.GreaterThanOrEqualTo(1));
            Assert.That(errors[0].Message, Is.Not.Empty.And.Not.Contain("\n"));
        }

        [Test]
        public void Factory_UsesYamlCheckerForYamlAndYml()
        {
            var factory = new SyntaxCheckerFactory();
            Assert.That(factory.GetChecker("ci.YAML"), Is.InstanceOf<YamlSyntaxChecker>());
            Assert.That(factory.GetChecker("ci.yml"), Is.InstanceOf<YamlSyntaxChecker>());
            Assert.That(factory.GetChecker("SKILL.md"), Is.Null);
        }
    }
}
