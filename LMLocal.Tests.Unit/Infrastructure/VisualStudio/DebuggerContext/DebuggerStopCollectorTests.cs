using System.Collections.Generic;
using System.Linq;
using LMLocal.Core.Common;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common;
using LMLocal.Infrastructure.VisualStudio.DebuggerContext;
using Moq;
using NUnit.Framework;

namespace LMLocal.Tests.Unit
{
    [TestFixture]
    public class DebuggerStopCollectorTests
    {
        private const string SolutionDirectory = @"D:\Work\Solution";

        private Mock<IDebuggerSessionReader> _session;
        private Mock<IManagedExceptionReader> _managed;
        private Mock<IVsDependencies> _vs;
        private DebuggerStopCollector _collector;

        [SetUp]
        public void SetUp()
        {
            _session = new Mock<IDebuggerSessionReader>();
            _managed = new Mock<IManagedExceptionReader>();
            _vs = new Mock<IVsDependencies>();

            _session.Setup(reader => reader.IsBreakMode()).Returns(true);
            _session.Setup(reader => reader.ReadCurrentRuntimeFamily()).Returns(DebugRuntimeFamily.Managed);
            _session.Setup(reader => reader.ReadFrames(It.IsAny<DebuggerCollectBudget>(), It.IsAny<int>()))
                .Returns(DebugStackReadResult.Available(new List<DebugStackFrameInfo>
                {
                    new DebugStackFrameInfo { FunctionName = "OrderService.Process", Language = DebugRuntimeFamily.Managed }
                }));
            _session.Setup(reader => reader.ReadLocals(It.IsAny<DebugRuntimeFamily>(), It.IsAny<DebuggerCollectBudget>()))
                .Returns(new List<DebugLocalVariable> { new DebugLocalVariable { Name = "count", Type = "int", Value = "42" } });
            _managed.Setup(reader => reader.ReadExceptionChain(It.IsAny<DebuggerCollectBudget>()))
                .Returns(new List<DebugExceptionInfo>());
            _vs.Setup(dependencies => dependencies.GetSolutionDirectory()).Returns(SolutionDirectory);

            _collector = new DebuggerStopCollector(
                _session.Object,
                _managed.Object,
                _vs.Object,
                new FixedBudgetFactory());
        }

        // ────────────────────────────── nothing to collect ──────────────────────────────

        [Test]
        public void Collect_WithoutStop_ReturnsNull()
        {
            Assert.That(_collector.Collect(null, EngineSnapshot("E")), Is.Null);
        }

        [Test]
        public void Collect_NotInBreakMode_ReadsNothing()
        {
            _session.Setup(reader => reader.IsBreakMode()).Returns(false);

            DebugStopContext result = _collector.Collect(ExceptionStop(), EngineSnapshot("E"));

            Assert.That(result, Is.Null);
            _session.Verify(reader => reader.ReadFrames(It.IsAny<DebuggerCollectBudget>(), It.IsAny<int>()), Times.Never);
            _session.Verify(reader => reader.ReadLocals(It.IsAny<DebugRuntimeFamily>(), It.IsAny<DebuggerCollectBudget>()), Times.Never);
            _managed.Verify(reader => reader.ReadExceptionChain(It.IsAny<DebuggerCollectBudget>()), Times.Never);
        }

        // ────────────────────────────── managed exceptions ──────────────────────────────

        [Test]
        public void Collect_ManagedException_UsesTheManagedChain()
        {
            var chain = new List<DebugExceptionInfo>
            {
                new DebugExceptionInfo { Type = "System.InvalidOperationException", Message = "Sequence contains no elements." }
            };
            _managed.Setup(reader => reader.ReadExceptionChain(It.IsAny<DebuggerCollectBudget>())).Returns(chain);

            DebugStopContext result = _collector.Collect(ExceptionStop(), EngineSnapshot("Ignored"));

            Assert.That(result.Exceptions, Is.EqualTo(chain),
                "the full .NET chain must not be replaced by the engine description");
        }

        [Test]
        public void Collect_ManagedWithoutChain_FallsBackToTheEngineMetadata()
        {
            DebugStopContext result = _collector.Collect(
                ExceptionStop(),
                EngineSnapshot("System.NullReferenceException", 0xE0434352));

            Assert.That(result.Exceptions, Has.Count.EqualTo(1));
            Assert.Multiple(() =>
            {
                Assert.That(result.Exceptions[0].Type, Is.EqualTo("System.NullReferenceException"));
                Assert.That(result.Exceptions[0].Message, Is.EqualTo("described by the engine"));
                Assert.That(result.Exceptions[0].Code, Is.EqualTo(0xE0434352));
            });
        }

        [Test]
        public void Collect_ManagedWithoutChainAndWithoutEngineMetadata_HasNoException()
        {
            DebugStopContext result = _collector.Collect(ExceptionStop(), null);

            Assert.That(result.Exceptions, Is.Empty);
        }

        // ────────────────────────────── other runtimes ──────────────────────────────

        [Test]
        public void Collect_PythonException_NeverCallsTheManagedReader()
        {
            _session.Setup(reader => reader.ReadCurrentRuntimeFamily()).Returns(DebugRuntimeFamily.Python);

            DebugStopContext result = _collector.Collect(
                ExceptionStop(),
                EngineSnapshot("RuntimeError", 0xE06D7363));

            _managed.Verify(reader => reader.ReadExceptionChain(It.IsAny<DebuggerCollectBudget>()), Times.Never);
            Assert.That(result.Exceptions[0].Type, Is.EqualTo("RuntimeError"));
        }

        [Test]
        public void Collect_RealPythonSyntaxError_IsKeptAsTheException()
        {
            _session.Setup(reader => reader.ReadCurrentRuntimeFamily()).Returns(DebugRuntimeFamily.Python);

            DebugStopContext result = _collector.Collect(ExceptionStop(), EngineSnapshot("SyntaxError"));

            Assert.That(result.Exceptions[0].Type, Is.EqualTo("SyntaxError"),
                "SyntaxError is a real application exception, not a sign of a broken evaluator");
        }

        [Test]
        public void Collect_NativeException_NeverCallsTheManagedReader()
        {
            _session.Setup(reader => reader.ReadCurrentRuntimeFamily()).Returns(DebugRuntimeFamily.Native);

            DebugStopContext result = _collector.Collect(ExceptionStop(), EngineSnapshot("std::runtime_error", 0xE06D7363));

            _managed.Verify(reader => reader.ReadExceptionChain(It.IsAny<DebuggerCollectBudget>()), Times.Never);
            Assert.That(result.Exceptions[0].Type, Is.EqualTo("std::runtime_error"));
        }

        [Test]
        public void Collect_UnknownLanguage_NeverCallsTheManagedReader()
        {
            _session.Setup(reader => reader.ReadCurrentRuntimeFamily()).Returns(DebugRuntimeFamily.Unknown);

            DebugStopContext result = _collector.Collect(ExceptionStop(), EngineSnapshot("SomeException"));

            _managed.Verify(reader => reader.ReadExceptionChain(It.IsAny<DebuggerCollectBudget>()), Times.Never);
            Assert.That(result.Exceptions[0].Type, Is.EqualTo("SomeException"));
        }

        [Test]
        public void Collect_NativeExceptionWithoutEngineMetadata_HasNoInventedChain()
        {
            _session.Setup(reader => reader.ReadCurrentRuntimeFamily()).Returns(DebugRuntimeFamily.Native);

            DebugStopContext result = _collector.Collect(ExceptionStop(), null);

            Assert.That(result.Exceptions, Is.Empty);
            _managed.Verify(reader => reader.ReadExceptionChain(It.IsAny<DebuggerCollectBudget>()), Times.Never);
        }

        // ────────────────────────────── independent parts ──────────────────────────────

        [Test]
        public void Collect_UnavailableStack_StillCarriesTheException()
        {
            _session.Setup(reader => reader.ReadCurrentRuntimeFamily()).Returns(DebugRuntimeFamily.Python);
            _session.Setup(reader => reader.ReadFrames(It.IsAny<DebuggerCollectBudget>(), It.IsAny<int>()))
                .Returns(DebugStackReadResult.Unavailable("the debugger has no current thread"));

            DebugStopContext result = _collector.Collect(ExceptionStop(), EngineSnapshot("ValueError"));

            Assert.Multiple(() =>
            {
                Assert.That(result.StackState, Is.EqualTo(DebugStackAvailability.Unavailable));
                Assert.That(result.StackNote, Is.EqualTo("the debugger has no current thread"));
                Assert.That(result.Frames, Is.Empty);
                Assert.That(result.Exceptions, Has.Count.EqualTo(1));
            });
        }

        [Test]
        public void Collect_Locals_AreReadEvenWhenTheStackIsUnavailable()
        {
            _session.Setup(reader => reader.ReadFrames(It.IsAny<DebuggerCollectBudget>(), It.IsAny<int>()))
                .Returns(DebugStackReadResult.Unavailable("the stack frames cannot be read"));

            DebugStopContext result = _collector.Collect(BreakpointStop(), null);

            _session.Verify(reader => reader.ReadLocals(DebugRuntimeFamily.Managed, It.IsAny<DebuggerCollectBudget>()), Times.Once);
            Assert.That(result.Locals, Has.Count.EqualTo(1));
        }

        [Test]
        public void Collect_BreakpointStop_HasNoException()
        {
            DebugStopContext result = _collector.Collect(BreakpointStop(), EngineSnapshot("Ignored"));

            Assert.That(result.Exceptions, Is.Empty);
            _managed.Verify(reader => reader.ReadExceptionChain(It.IsAny<DebuggerCollectBudget>()), Times.Never);
        }

        [Test]
        public void Collect_EmptyStack_IsReportedAsEmpty()
        {
            _session.Setup(reader => reader.ReadFrames(It.IsAny<DebuggerCollectBudget>(), It.IsAny<int>()))
                .Returns(DebugStackReadResult.Empty());

            DebugStopContext result = _collector.Collect(BreakpointStop(), null);

            Assert.Multiple(() =>
            {
                Assert.That(result.StackState, Is.EqualTo(DebugStackAvailability.Empty));
                Assert.That(result.Frames, Is.Empty);
            });
        }

        [Test]
        public void Collect_PartialStack_KeepsTheReadFramesAndTheReason()
        {
            _session.Setup(reader => reader.ReadFrames(It.IsAny<DebuggerCollectBudget>(), It.IsAny<int>()))
                .Returns(DebugStackReadResult.Partial(
                    new List<DebugStackFrameInfo> { new DebugStackFrameInfo { FunctionName = "OrderService.Process" } },
                    "the stack frames cannot be read to the end"));

            DebugStopContext result = _collector.Collect(BreakpointStop(), null);

            Assert.Multiple(() =>
            {
                Assert.That(result.StackState, Is.EqualTo(DebugStackAvailability.Partial));
                Assert.That(result.StackNote, Is.EqualTo("the stack frames cannot be read to the end"));
                Assert.That(result.Frames, Has.Count.EqualTo(1));
            });
        }

        // ────────────────────────────── frame selection ──────────────────────────────

        [Test]
        public void Collect_ManagedStop_ReadsAndSendsFiveFrames()
        {
            _collector.Collect(BreakpointStop(), null);

            _session.Verify(reader => reader.ReadFrames(It.IsAny<DebuggerCollectBudget>(), DebugStopFrameSelector.MaxFrames), Times.Once);
        }

        [Test]
        public void Collect_TopFrameWithoutSource_KeepsTheStopLocation()
        {
            _session.Setup(reader => reader.ReadFrames(It.IsAny<DebuggerCollectBudget>(), It.IsAny<int>()))
                .Returns(DebugStackReadResult.Available(new List<DebugStackFrameInfo>
                {
                    new DebugStackFrameInfo { FunctionName = "OrderService.Process" },
                    new DebugStackFrameInfo { FunctionName = "Program.Main" }
                }));

            DebugStopContext result = _collector.Collect(BreakpointStop(), null);

            Assert.Multiple(() =>
            {
                Assert.That(result.Frames[0].File, Is.EqualTo(SolutionDirectory + @"\OrderService.cs"));
                Assert.That(result.Frames[0].Line, Is.EqualTo(12));
                Assert.That(result.Frames[1].File, Is.Null, "only the top frame gets the stop location");
            });
        }

        [Test]
        public void Collect_NativeException_ReadsMoreFramesAndKeepsTheSolutionOnes()
        {
            _session.Setup(reader => reader.ReadCurrentRuntimeFamily()).Returns(DebugRuntimeFamily.Native);
            _session.Setup(reader => reader.ReadFrames(It.IsAny<DebuggerCollectBudget>(), It.IsAny<int>()))
                .Returns(DebugStackReadResult.Available(new List<DebugStackFrameInfo>
                {
                    Frame("RaiseException"),
                    Frame("std::runtime_error"),
                    Frame("Matrix::operator*", SolutionDirectory + @"\Matrix.h"),
                    Frame("main", SolutionDirectory + @"\CPlusApplication1.cpp"),
                    Frame("invoke_main")
                }));

            DebugStopContext result = _collector.Collect(ExceptionStop(), EngineSnapshot("0xC0000005"));

            _session.Verify(
                reader => reader.ReadFrames(It.IsAny<DebuggerCollectBudget>(), DebugStopFrameSelector.MaxInspectedNativeFrames),
                Times.Once);

            Assert.That(result.Frames.Select(frame => frame.FunctionName), Is.EqualTo(new[]
            {
                "RaiseException",
                "std::runtime_error",
                "Matrix::operator*",
                "main",
                "invoke_main"
            }));
        }

        [Test]
        public void Collect_NativeBreakpoint_DoesNotReachOutsideTheSolution()
        {
            _session.Setup(reader => reader.ReadCurrentRuntimeFamily()).Returns(DebugRuntimeFamily.Native);

            _collector.Collect(BreakpointStop(), null);

            _session.Verify(reader => reader.ReadFrames(It.IsAny<DebuggerCollectBudget>(), DebugStopFrameSelector.MaxFrames), Times.Once);
        }

        [Test]
        public void Collect_NativeExceptionWithDroppedFrames_ReportsTheStackAsIncomplete()
        {
            _session.Setup(reader => reader.ReadCurrentRuntimeFamily()).Returns(DebugRuntimeFamily.Native);
            _session.Setup(reader => reader.ReadFrames(It.IsAny<DebuggerCollectBudget>(), It.IsAny<int>()))
                .Returns(DebugStackReadResult.Available(Enumerable.Range(1, 7).Select(i => Frame("f" + i)).ToList()));

            DebugStopContext result = _collector.Collect(ExceptionStop(), null);

            Assert.Multiple(() =>
            {
                Assert.That(result.Frames, Has.Count.EqualTo(DebugStopFrameSelector.MaxFrames));
                Assert.That(result.StackState, Is.EqualTo(DebugStackAvailability.Partial));
                Assert.That(result.StackNote, Is.EqualTo("5 of the 7 inspected frames are shown"));
            });
        }

        [Test]
        public void Collect_NativeExceptionAtTheReadLimit_KeepsBothReasons()
        {
            _session.Setup(reader => reader.ReadCurrentRuntimeFamily()).Returns(DebugRuntimeFamily.Native);
            _session.Setup(reader => reader.ReadFrames(It.IsAny<DebuggerCollectBudget>(), It.IsAny<int>()))
                .Returns(DebugStackReadResult.Partial(
                    Enumerable.Range(1, 20).Select(i => Frame("f" + i)).ToList(),
                    "the stack is limited to 20 frames"));

            DebugStopContext result = _collector.Collect(ExceptionStop(), null);

            Assert.That(result.StackNote,
                Is.EqualTo("5 of the 20 inspected frames are shown; the stack is limited to 20 frames"));
        }

        [Test]
        public void Collect_AllReadFramesSent_KeepsTheReaderState()
        {
            _session.Setup(reader => reader.ReadFrames(It.IsAny<DebuggerCollectBudget>(), It.IsAny<int>()))
                .Returns(DebugStackReadResult.Available(Enumerable.Range(1, 5).Select(i => Frame("f" + i)).ToList()));

            DebugStopContext result = _collector.Collect(BreakpointStop(), null);

            Assert.Multiple(() =>
            {
                Assert.That(result.StackState, Is.EqualTo(DebugStackAvailability.Available));
                Assert.That(result.StackNote, Is.Null);
            });
        }

        [Test]
        public void Collect_NativeException_TreatsForwardSlashSourcesAsSolutionOnes()
        {
            _session.Setup(reader => reader.ReadCurrentRuntimeFamily()).Returns(DebugRuntimeFamily.Native);
            _session.Setup(reader => reader.ReadFrames(It.IsAny<DebuggerCollectBudget>(), It.IsAny<int>()))
                .Returns(DebugStackReadResult.Available(new List<DebugStackFrameInfo>
                {
                    Frame("RaiseException"),
                    Frame("f2"), Frame("f3"), Frame("f4"), Frame("f5"), Frame("f6"),
                    Frame("main", "D:/Work/Solution/main.cpp")
                }));

            DebugStopContext result = _collector.Collect(ExceptionStop(), null);

            Assert.That(result.Frames.Select(frame => frame.FunctionName), Does.Contain("main"));
        }

        // ────────────────────────────── combined failures ──────────────────────────────

        [Test]
        public void Collect_PartialStackAndBrokenManagedChain_KeepsEverythingElse()
        {
            _session.Setup(reader => reader.ReadFrames(It.IsAny<DebuggerCollectBudget>(), It.IsAny<int>()))
                .Returns(DebugStackReadResult.Partial(
                    new List<DebugStackFrameInfo> { new DebugStackFrameInfo { FunctionName = "OrderService.Process" } },
                    "the collection budget is exhausted"));
            _managed.Setup(reader => reader.ReadExceptionChain(It.IsAny<DebuggerCollectBudget>())).Returns((List<DebugExceptionInfo>)null);

            DebugStopContext result = _collector.Collect(ExceptionStop(), EngineSnapshot("System.NullReferenceException"));

            Assert.Multiple(() =>
            {
                Assert.That(result.StackState, Is.EqualTo(DebugStackAvailability.Partial));
                Assert.That(result.Frames, Has.Count.EqualTo(1));
                Assert.That(result.Locals, Has.Count.EqualTo(1), "a broken chain must not remove the locals");
                Assert.That(result.Exceptions, Has.Count.EqualTo(1));
                Assert.That(result.Exceptions[0].Type, Is.EqualTo("System.NullReferenceException"));
            });
        }

        // ────────────────────────────── helpers ──────────────────────────────

        private static DebugStopInfo ExceptionStop()
        {
            return new DebugStopInfo
            {
                Reason = DebugStopReason.ExceptionThrown,
                Kind = DebugStopKind.Exception,
                File = SolutionDirectory + @"\OrderService.cs",
                Line = 42
            };
        }

        private static DebugStopInfo BreakpointStop()
        {
            return new DebugStopInfo
            {
                Reason = DebugStopReason.Breakpoint,
                Kind = DebugStopKind.Breakpoint,
                File = SolutionDirectory + @"\OrderService.cs",
                Line = 12
            };
        }

        private static DebugExceptionEventSnapshot EngineSnapshot(string name, uint? code = null)
        {
            return new DebugExceptionEventSnapshot { Name = name, Description = "described by the engine", Code = code };
        }

        private static DebugStackFrameInfo Frame(string name, string file = null)
        {
            return new DebugStackFrameInfo { FunctionName = name, File = file };
        }

        private sealed class FixedBudgetFactory : DebuggerBudgetFactory
        {
            public override DebuggerCollectBudget Create()
            {
                return new DebuggerCollectBudget(DebuggerBudgetFactory.CollectBudgetMs, () => 0);
            }
        }
    }
}
