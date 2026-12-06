using System.Collections.Generic;
using System.Collections.Concurrent;
using System.Threading.Tasks;
using LMLocal.Infrastructure.Syntax;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Syntax
{
    [TestFixture]
    public class HtmlCssSyntaxCheckerTests
    {
        [TestCase("index.html", "<!doctype html><title>T</title><div>OK</div>")]
        [TestCase("index.HTM", "<!doctype html><title>T</title><div>OK</div>")]
        [TestCase("style.css", ".box { color: red; }")]
        public void ValidFiles_AreAccepted(string path, string source)
        {
            var checker = CreateFactory().GetChecker(path);
            Assert.That(checker, Is.Not.Null);
            Assert.That(checker.IsSyntaxValid(source, out List<SyntaxError> errors), Is.True);
            Assert.That(errors, Is.Empty);
        }

        [TestCase("index.html", "<!doctype html><title>T</title>\n<div><span>text</div></span>", "HTML-")]
        [TestCase("style.css", ".box {\n color red;\n}", "CSS-")]
        public void BrokenFiles_ReportPositionAndMessage(string path, string source, string idPrefix)
        {
            var checker = CreateFactory().GetChecker(path);
            Assert.That(checker.IsSyntaxValid(source, out List<SyntaxError> errors), Is.False);
            Assert.That(errors, Is.Not.Empty);
            Assert.That(errors[0].Id, Does.StartWith(idPrefix));
            Assert.That(errors[0].StartLine, Is.EqualTo(2));
            Assert.That(errors[0].StartColumn, Is.GreaterThan(0));
            Assert.That(errors[0].Message, Is.Not.Empty);
        }

        [Test]
        public void SharedCheckers_KeepParallelResultsSeparate()
        {
            var factory = CreateFactory();
            var html = factory.GetChecker("index.html");
            var css = factory.GetChecker("style.css");
            var failures = new ConcurrentQueue<string>();

            Parallel.For(0, 400, new ParallelOptions { MaxDegreeOfParallelism = 16 }, i =>
            {
                bool isHtml = i % 2 == 0;
                bool valid = i % 4 < 2;
                int line = i % 7 + 2;
                string prefix = new string('\n', line - 1);
                string source = isHtml
                    ? (valid ? "<!doctype html><title>T</title><div>OK</div>" : "<!doctype html><title>T</title>" + prefix + "<div><span>text</div></span>")
                    : (valid ? ".box { color: red; }" : prefix + ".box { color red; }");
                bool actual = (isHtml ? html : css).IsSyntaxValid(source, out List<SyntaxError> errors);
                if (actual != valid || (valid && errors.Count != 0) ||
                    (!valid && (errors.Count == 0 || errors[0].StartLine != line ||
                     !errors[0].Id.StartsWith(isHtml ? "HTML-" : "CSS-"))))
                    failures.Enqueue("Unexpected result for case " + i);
            });

            Assert.That(failures, Is.Empty);
        }

        private static SyntaxCheckerFactory CreateFactory()
        {
            return new SyntaxCheckerFactory();
        }
    }
}
