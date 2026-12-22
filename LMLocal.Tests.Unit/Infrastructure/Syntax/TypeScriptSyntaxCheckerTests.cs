using System.Collections.Generic;
using System.IO;
using LMLocal.Infrastructure.Syntax;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.NodeJs;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Python;
using LMLocal.Tests.Unit.Infrastructure.Tooling.BuiltInVs.Common.Python;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Syntax
{
    /// <summary>The TypeScript check runs Visual Studio's Node with the source on stdin; a missing tool or a failed run accepts the source.</summary>
    [TestFixture]
    public class TypeScriptSyntaxCheckerTests
    {
        private const string NodePath = @"C:\VS\MSBuild\Microsoft\VisualStudio\NodeJs\node.exe";
        private const string TsServerPath = @"C:\VS\Common7\IDE\CommonExtensions\Microsoft\TSServer\tsserver.js";

        [Test]
        public void IsSyntaxValid_ValidSource_ReturnsTrueWithoutErrors()
        {
            var runner = new FakeToolProcessRunner();
            var checker = new TypeScriptSyntaxChecker(false, Locator(), runner);

            Assert.That(checker.IsSyntaxValid("const x: number = 1;", out List<SyntaxError> errors), Is.True);
            Assert.That(errors, Is.Empty);
        }

        [Test]
        public void IsSyntaxValid_RunsNodeWithTheCheckScriptAndTheSourceWithoutBomOnStdin()
        {
            var runner = new FakeToolProcessRunner();
            var checker = new TypeScriptSyntaxChecker(false, Locator(), runner);

            checker.IsSyntaxValid("\uFEFFconst x = 1;", out _);

            Assert.That(runner.Invocations.Count, Is.EqualTo(1));
            PythonInvocation invocation = runner.Invocations[0];
            Assert.Multiple(() =>
            {
                Assert.That(invocation.ExecutablePath, Is.EqualTo(NodePath));
                Assert.That(invocation.Arguments[0], Is.EqualTo("-e"));
                Assert.That(invocation.Arguments[1], Does.Contain("createSourceFile"));
                Assert.That(invocation.Arguments[2], Is.EqualTo(TsServerPath));
                Assert.That(invocation.Arguments[3], Is.EqualTo("file.ts"));
                Assert.That(invocation.StandardInput, Is.EqualTo("const x = 1;"));
                Assert.That(invocation.WorkingDirectory, Is.EqualTo(Path.GetTempPath()));
                Assert.That(invocation.RemovedVariables, Is.EqualTo(new[] { "NODE_OPTIONS" }));
            });
        }

        [Test]
        public void IsSyntaxValid_TsxChecker_PassesTheTsxFileName()
        {
            var runner = new FakeToolProcessRunner();
            var checker = new TypeScriptSyntaxChecker(true, Locator(), runner);

            checker.IsSyntaxValid("const element = <span />;", out _);

            Assert.That(runner.Invocations[0].Arguments[3], Is.EqualTo("file.tsx"));
        }

        [Test]
        public void IsSyntaxValid_SyntaxErrorJson_ReturnsAllErrorsWithPositionsAndText()
        {
            var runner = new FakeToolProcessRunner
            {
                Handler = invocation => new ToolProcessResult
                {
                    ExitCode = 1,
                    StdOut = "[{\"id\": \"TS1005\", \"line\": 1, \"column\": 11, \"end_line\": 1, \"end_column\": 12, \"message\": \"')' expected.\"}, " +
                             "{\"id\": \"TS1128\", \"line\": 2, \"column\": 1, \"end_line\": 2, \"end_column\": 2, \"message\": \"Declaration or statement expected.\"}]"
                }
            };

            var checker = new TypeScriptSyntaxChecker(false, Locator(), runner);

            Assert.That(checker.IsSyntaxValid("let y = (1;\nconst x = ;", out List<SyntaxError> errors), Is.False);
            Assert.That(errors.Count, Is.EqualTo(2));
            Assert.Multiple(() =>
            {
                Assert.That(errors[0].Id, Is.EqualTo("TS1005"));
                Assert.That(errors[0].StartLine, Is.EqualTo(1));
                Assert.That(errors[0].StartColumn, Is.EqualTo(11));
                Assert.That(errors[0].EndLine, Is.EqualTo(1));
                Assert.That(errors[0].EndColumn, Is.EqualTo(12));
                Assert.That(errors[0].Message, Is.EqualTo("Line 1, col 11: ')' expected."));
                Assert.That(errors[0].Severity, Is.EqualTo("Error"));
                Assert.That(errors[1].Id, Is.EqualTo("TS1128"));
                Assert.That(errors[1].Message, Is.EqualTo("Line 2, col 1: Declaration or statement expected."));
            });
        }

        [Test]
        public void IsSyntaxValid_MissingTools_AcceptsTheSource()
        {
            var runner = new FakeToolProcessRunner();
            var checker = new TypeScriptSyntaxChecker(false, new FakeTypeScriptToolLocator(), runner);

            Assert.That(checker.IsSyntaxValid("let y = (1;", out List<SyntaxError> errors), Is.True);
            Assert.That(errors, Is.Empty);
            Assert.That(runner.Invocations, Is.Empty);
        }

        [Test]
        public void IsSyntaxValid_CheckTimedOut_AcceptsTheSource()
        {
            var runner = new FakeToolProcessRunner { Handler = invocation => new ToolProcessResult { ExitCode = -1, TimedOut = true } };
            var checker = new TypeScriptSyntaxChecker(false, Locator(), runner);

            Assert.That(checker.IsSyntaxValid("let y = (1;", out List<SyntaxError> errors), Is.True);
            Assert.That(errors, Is.Empty);
        }

        [Test]
        public void IsSyntaxValid_NodeFailure_AcceptsTheSource()
        {
            var runner = new FakeToolProcessRunner { Handler = invocation => new ToolProcessResult { ExitCode = 2, StdErr = "Cannot find module" } };
            var checker = new TypeScriptSyntaxChecker(false, Locator(), runner);

            Assert.That(checker.IsSyntaxValid("let y = (1;", out List<SyntaxError> errors), Is.True);
            Assert.That(errors, Is.Empty);
        }

        [Test]
        public void IsSyntaxValid_UnexpectedOutput_AcceptsTheSource()
        {
            var runner = new FakeToolProcessRunner { Handler = invocation => new ToolProcessResult { ExitCode = 1, StdOut = "not json" } };
            var checker = new TypeScriptSyntaxChecker(false, Locator(), runner);

            Assert.That(checker.IsSyntaxValid("let y = (1;", out List<SyntaxError> errors), Is.True);
            Assert.That(errors, Is.Empty);
        }

        [TestCase(null)]
        [TestCase("")]
        public void IsSyntaxValid_EmptySource_IsValidWithoutRunningNode(string source)
        {
            var runner = new FakeToolProcessRunner();
            var checker = new TypeScriptSyntaxChecker(false, Locator(), runner);

            Assert.That(checker.IsSyntaxValid(source, out List<SyntaxError> errors), Is.True);
            Assert.That(errors, Is.Empty);
            Assert.That(runner.Invocations, Is.Empty);
        }

        [Test]
        public void ParseErrors_NotJson_IsNull()
        {
            Assert.That(TypeScriptSyntaxChecker.ParseErrors("just text"), Is.Null);
            Assert.That(TypeScriptSyntaxChecker.ParseErrors(null), Is.Null);
        }

        [TestCase("[{}]")]
        [TestCase("[{\"message\":null}]")]
        [TestCase("[{\"message\":{}}]")]
        [TestCase("[{\"id\":[1],\"message\":\"x\"}]")]
        [TestCase("{\"message\":\"x\"}")]
        [TestCase("[1]")]
        public void IsSyntaxValid_UnexpectedJsonStructure_AcceptsTheSource(string output)
        {
            var runner = new FakeToolProcessRunner { Handler = invocation => new ToolProcessResult { ExitCode = 1, StdOut = output } };
            var checker = new TypeScriptSyntaxChecker(false, Locator(), runner);

            Assert.That(checker.IsSyntaxValid("let y = (1;", out List<SyntaxError> errors), Is.True);
            Assert.That(errors, Is.Empty);
        }

        private static FakeTypeScriptToolLocator Locator()
        {
            return new FakeTypeScriptToolLocator { NodePath = NodePath, TsServerPath = TsServerPath };
        }
    }

    /// <summary>Locator that returns configured tool paths instead of searching the Visual Studio folders.</summary>
    internal sealed class FakeTypeScriptToolLocator : ITypeScriptToolLocator
    {
        public string NodePath { get; set; }

        public string TsServerPath { get; set; }

        public bool TryLocate(out string nodePath, out string tsServerPath)
        {
            nodePath = NodePath;
            tsServerPath = TsServerPath;
            return nodePath != null && tsServerPath != null;
        }
    }
}
