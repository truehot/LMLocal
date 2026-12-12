using System;
using System.IO;
using LMLocal.Infrastructure.Syntax;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Python;
using LMLocal.Tests.Unit.Infrastructure.Tooling.BuiltInVs.Common.Python;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Syntax
{
    /// <summary>
    /// The Python check runs the interpreter with the source on stdin and must never block an edit: every failure of the
    /// check itself accepts the source.
    /// </summary>
    [TestFixture]
    public class PythonSyntaxCheckerTests
    {
        private static readonly PythonExecutable Python =
            new PythonExecutable(@"C:\Python313\python.exe", new Version(3, 13, 0), PythonExecutable.PathSource);

        [Test]
        public void IsSyntaxValid_ValidSource_ReturnsTrueWithoutErrors()
        {
            var runner = new FakePythonProcessRunner();
            runner.Handler = invocation => new PythonProcessResult { ExitCode = 0 };

            var checker = new PythonSyntaxChecker(Locator(Python), runner);

            Assert.That(checker.IsSyntaxValid("print('hi')", out var errors), Is.True);
            Assert.That(errors, Is.Empty);
        }

        [Test]
        public void IsSyntaxValid_RunsTheIsolatedInterpreterWithTheSourceOnStdin()
        {
            var runner = new FakePythonProcessRunner();
            var checker = new PythonSyntaxChecker(Locator(Python), runner);

            checker.IsSyntaxValid("print('hi')", out _);

            Assert.That(runner.Invocations.Count, Is.EqualTo(1));
            PythonInvocation invocation = runner.Invocations[0];
            Assert.That(invocation.Arguments[0], Is.EqualTo("-I"), "isolated mode keeps the workspace out of the check");
            Assert.That(invocation.Arguments[1], Is.EqualTo("-B"));
            Assert.That(invocation.Arguments[2], Is.EqualTo("-X"));
            Assert.That(invocation.Arguments[3], Is.EqualTo("utf8"), "UTF-8 mode must be passed on the command line because -I ignores PYTHON* env vars");
            Assert.That(invocation.Arguments[4], Is.EqualTo("-c"));
            Assert.That(invocation.StandardInput, Is.EqualTo("print('hi')"));
            Assert.That(invocation.WorkingDirectory, Is.EqualTo(Path.GetTempPath()));
        }

        [Test]
        public void IsSyntaxValid_LeadingBom_IsRemovedFromTheSource()
        {
            var runner = new FakePythonProcessRunner();
            var checker = new PythonSyntaxChecker(Locator(Python), runner);

            checker.IsSyntaxValid("\uFEFFprint('hi')", out _);

            Assert.That(runner.Invocations[0].StandardInput, Is.EqualTo("print('hi')"));
        }

        [Test]
        public void IsSyntaxValid_SyntaxErrorJson_ReturnsTheReportedPosition()
        {
            var runner = new FakePythonProcessRunner();
            runner.Handler = invocation => new PythonProcessResult
            {
                ExitCode = 1,
                StdOut = "{\"id\": \"PY-SYNTAX\", \"line\": 3, \"column\": 12, \"end_line\": 3, \"end_column\": 13, \"message\": \"expected ':'\"}"
            };

            var checker = new PythonSyntaxChecker(Locator(Python), runner);

            Assert.That(checker.IsSyntaxValid("def f()\n    pass", out var errors), Is.False);
            Assert.That(errors.Count, Is.EqualTo(1));

            SyntaxError error = errors[0];
            Assert.Multiple(() =>
            {
                Assert.That(error.Id, Is.EqualTo("PY-SYNTAX"));
                Assert.That(error.StartLine, Is.EqualTo(3));
                Assert.That(error.StartColumn, Is.EqualTo(12));
                Assert.That(error.EndLine, Is.EqualTo(3));
                Assert.That(error.EndColumn, Is.EqualTo(13));
                Assert.That(error.Message, Is.EqualTo("expected ':'"));
                Assert.That(error.Severity, Is.EqualTo("Error"));
            });
        }

        [Test]
        public void IsSyntaxValid_NoInterpreter_AcceptsTheSource()
        {
            var runner = new FakePythonProcessRunner();
            var checker = new PythonSyntaxChecker(new FakePythonExecutableLocator(), runner);

            Assert.That(checker.IsSyntaxValid("def broken(", out var errors), Is.True);
            Assert.That(errors, Is.Empty);
            Assert.That(runner.Invocations, Is.Empty);
        }

        [Test]
        public void IsSyntaxValid_CheckTimedOut_AcceptsTheSource()
        {
            var runner = new FakePythonProcessRunner();
            runner.Handler = invocation => new PythonProcessResult { ExitCode = -1, TimedOut = true };

            var checker = new PythonSyntaxChecker(Locator(Python), runner);

            Assert.That(checker.IsSyntaxValid("def broken(", out var errors), Is.True);
            Assert.That(errors, Is.Empty);
        }

        [Test]
        public void IsSyntaxValid_UnexpectedOutput_AcceptsTheSource()
        {
            var runner = new FakePythonProcessRunner();
            runner.Handler = invocation => new PythonProcessResult { ExitCode = 1, StdOut = "Traceback (most recent call last):" };

            var checker = new PythonSyntaxChecker(Locator(Python), runner);

            Assert.That(checker.IsSyntaxValid("def broken(", out _), Is.True);
        }

        [TestCase(null)]
        [TestCase("")]
        public void IsSyntaxValid_EmptySource_IsValidWithoutRunningPython(string source)
        {
            var runner = new FakePythonProcessRunner();
            var checker = new PythonSyntaxChecker(Locator(Python), runner);

            Assert.That(checker.IsSyntaxValid(source, out var errors), Is.True);
            Assert.That(errors, Is.Empty);
            Assert.That(runner.Invocations, Is.Empty);
        }

        [Test]
        public void ParseError_MissingPositions_FallBackToTheReportedLine()
        {
            SyntaxError error = PythonSyntaxChecker.ParseError(
                "{\"line\": 7, \"column\": 2, \"message\": \"invalid syntax\"}");

            Assert.That(error.StartLine, Is.EqualTo(7));
            Assert.That(error.StartColumn, Is.EqualTo(2));
            Assert.That(error.EndLine, Is.EqualTo(7));
            Assert.That(error.EndColumn, Is.EqualTo(3));
            Assert.That(error.Id, Is.EqualTo("PY-SYNTAX"), "the id defaults to the check's own code");
        }

        [Test]
        public void ParseError_NotJson_IsNull()
        {
            Assert.That(PythonSyntaxChecker.ParseError("just text"), Is.Null);
            Assert.That(PythonSyntaxChecker.ParseError(null), Is.Null);
        }

        [TestCase("\uFEFFcode", "code")]
        [TestCase("code", "code")]
        [TestCase("", "")]
        public void StripBom_RemovesOnlyTheLeadingBom(string source, string expected)
        {
            Assert.That(PythonSyntaxChecker.StripBom(source), Is.EqualTo(expected));
        }

        private static IPythonExecutableLocator Locator(PythonExecutable python)
        {
            return new FakePythonExecutableLocator { Executable = python };
        }
    }
}
