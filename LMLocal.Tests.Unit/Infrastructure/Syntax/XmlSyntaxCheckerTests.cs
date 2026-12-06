using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading.Tasks;
using LMLocal.Infrastructure.Syntax;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Syntax
{
    [TestFixture]
    public class XmlSyntaxCheckerTests
    {
        [TestCase("<?xml version=\"1.0\"?><root><child /></root>")]
        [TestCase("<root xmlns=\"urn:test\"><child attribute=\"value\" /></root>")]
        [TestCase("<!DOCTYPE root [<!ENTITY name 'value'>]><root>&name;</root>")]
        [TestCase("<!DOCTYPE root SYSTEM 'file:///missing-lmlocal-test.dtd'><root />")]
        public void WellFormedDocument_IsAccepted(string source)
        {
            var checker = new XmlSyntaxChecker();
            Assert.That(checker.IsSyntaxValid(source, out List<SyntaxError> errors), Is.True);
            Assert.That(errors, Is.Empty);
        }

        [TestCase("<root>\n<child></root>", 2)]
        [TestCase("<root>\n<child a=\"1\" a=\"2\"/></root>", 2)]
        [TestCase("<root>\n<prefix:child /></root>", 2)]
        [TestCase("", 0)]
        public void InvalidDocument_ReportsError(string source, int expectedLine)
        {
            var checker = new XmlSyntaxChecker();
            Assert.That(checker.IsSyntaxValid(source, out List<SyntaxError> errors), Is.False);
            Assert.That(errors, Has.Count.EqualTo(1));
            Assert.That(errors[0].Id, Is.EqualTo("XML-SYNTAX"));
            Assert.That(errors[0].StartLine, Is.EqualTo(expectedLine));
            Assert.That(errors[0].Message, Is.Not.Empty);
        }

        [TestCase("sample.XML")]
        [TestCase("sample.CSPROJ")]
        [TestCase("sample.XAML")]
        [TestCase("sample.PROPS")]
        [TestCase("sample.TARGETS")]
        [TestCase("sample.CONFIG")]
        public void Factory_UsesXmlCheckerForXmlExtension(string path)
        {
            var factory = new SyntaxCheckerFactory();
            Assert.That(factory.GetChecker(path), Is.InstanceOf<XmlSyntaxChecker>());
        }

        [TestCase("app.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net472</TargetFramework></PropertyGroup></Project>", "<Project><PropertyGroup></Project>")]
        [TestCase("view.xaml", "<Window xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\"><Grid /></Window>", "<Window><Grid></Window>")]
        [TestCase("Directory.Build.props", "<Project><PropertyGroup><LangVersion>7.3</LangVersion></PropertyGroup></Project>", "<Project><PropertyGroup></Project>")]
        [TestCase("Directory.Build.targets", "<Project><Target Name=\"Build\" /></Project>", "<Project><Target></Project>")]
        [TestCase("app.config", "<configuration><runtime /></configuration>", "<configuration><runtime></configuration>")]
        public void FactoryChecker_ValidatesXmlStructure(string path, string valid, string invalid)
        {
            var checker = new SyntaxCheckerFactory().GetChecker(path);
            Assert.That(checker.IsSyntaxValid(valid, out List<SyntaxError> validErrors), Is.True);
            Assert.That(validErrors, Is.Empty);
            Assert.That(checker.IsSyntaxValid(invalid, out List<SyntaxError> invalidErrors), Is.False);
            Assert.That(invalidErrors, Is.Not.Empty);
        }

        [Test]
        public void SharedChecker_HandlesParallelDocuments()
        {
            var checker = new XmlSyntaxChecker();
            var failures = new ConcurrentQueue<int>();
            Parallel.For(0, 200, new ParallelOptions { MaxDegreeOfParallelism = 16 }, i =>
            {
                bool expected = i % 2 == 0;
                string source = expected ? "<root />" : "<root>\n<child></root>";
                bool actual = checker.IsSyntaxValid(source, out List<SyntaxError> errors);
                if (actual != expected || (expected && errors.Count != 0) ||
                    (!expected && (errors.Count != 1 || errors[0].StartLine != 2)))
                    failures.Enqueue(i);
            });
            Assert.That(failures, Is.Empty);
        }
    }
}
