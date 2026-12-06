using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading.Tasks;
using LMLocal.Infrastructure.Syntax;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Syntax
{
    [TestFixture]
    public class JsonSyntaxCheckerTests
    {
        [TestCase("{}")]
        [TestCase("[1, true, null, \"текст\"]")]
        [TestCase("42")]
        [TestCase("// comment\n{\"x\": 1,}")]
        public void ValidOrSupportedJson_IsAccepted(string source)
        {
            Assert.That(new JsonSyntaxChecker().IsSyntaxValid(source, out List<SyntaxError> errors), Is.True);
            Assert.That(errors, Is.Empty);
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase("// comment")]
        [TestCase("{\"x\": }")]
        [TestCase("{\"x\": 1} {}")]
        [TestCase("{\"x\":")]
        public void InvalidJson_ReportsAnError(string source)
        {
            Assert.That(new JsonSyntaxChecker().IsSyntaxValid(source, out List<SyntaxError> errors), Is.False);
            Assert.That(errors, Has.Count.EqualTo(1));
            Assert.That(errors[0].Id, Is.EqualTo("JSON-SYNTAX"));
            Assert.That(errors[0].Message, Is.Not.Empty);
        }

        [Test]
        public void ErrorPosition_AfterCyrillic_IsInCharacters()
        {
            const string source = "{\n\"ключ\": }";
            Assert.That(new JsonSyntaxChecker().IsSyntaxValid(source, out List<SyntaxError> errors), Is.False);
            Assert.That(errors[0].StartLine, Is.EqualTo(2));
            Assert.That(errors[0].StartColumn, Is.EqualTo(8));
        }

        [Test]
        public void Factory_UsesJsonCheckerOnlyForJson()
        {
            var factory = new SyntaxCheckerFactory();
            Assert.That(factory.GetChecker("test.JSON"), Is.InstanceOf<JsonSyntaxChecker>());
            Assert.That(factory.GetChecker("test.jsonc"), Is.Null);
        }

        [Test]
        public void SharedChecker_HandlesParallelInputs()
        {
            var checker = new JsonSyntaxChecker();
            var failures = new ConcurrentQueue<int>();
            Parallel.For(0, 200, new ParallelOptions { MaxDegreeOfParallelism = 16 }, i =>
            {
                bool expected = i % 2 == 0;
                string source = expected ? "{\"value\": 1}" : "{\n\"ключ\": }";
                bool actual = checker.IsSyntaxValid(source, out List<SyntaxError> errors);
                if (actual != expected || (expected && errors.Count != 0) ||
                    (!expected && (errors.Count != 1 || errors[0].StartLine != 2 || errors[0].StartColumn != 8)))
                    failures.Enqueue(i);
            });
            Assert.That(failures, Is.Empty);
        }
    }
}
