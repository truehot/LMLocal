using System;
using System.Collections.Generic;
using System.Linq;
using LMLocal.Core.Common;
using LMLocal.Core.Models;
using NUnit.Framework;

namespace LMLocal.Tests.Unit
{
    [TestFixture]
    public class DebugStopFrameSelectorTests
    {
        private const string SolutionDirectory = @"D:\Work\Solution";

        private static DebugStackFrameInfo Frame(string name, string file = null)
        {
            return new DebugStackFrameInfo { FunctionName = name, File = file };
        }

        private static bool IsInSolution(string file)
        {
            return file != null && file.StartsWith(SolutionDirectory, StringComparison.OrdinalIgnoreCase);
        }

        // ────────────────────────────── TakeTop ──────────────────────────────

        [Test]
        public void TakeTop_KeepsTheFirstFramesInOrder()
        {
            var frames = new List<DebugStackFrameInfo> { Frame("a"), Frame("b"), Frame("c") };

            IReadOnlyList<DebugStackFrameInfo> result = DebugStopFrameSelector.TakeTop(frames, 2);

            Assert.That(result.Select(frame => frame.FunctionName), Is.EqualTo(new[] { "a", "b" }));
        }

        [Test]
        public void TakeTop_HandlesNullEmptyAndZeroLimit()
        {
            Assert.Multiple(() =>
            {
                Assert.That(DebugStopFrameSelector.TakeTop(null, 5), Is.Empty);
                Assert.That(DebugStopFrameSelector.TakeTop(new List<DebugStackFrameInfo>(), 5), Is.Empty);
                Assert.That(DebugStopFrameSelector.TakeTop(new List<DebugStackFrameInfo> { Frame("a") }, 0), Is.Empty);
            });
        }

        [Test]
        public void TakeTop_SkipsNullEntries()
        {
            var frames = new List<DebugStackFrameInfo> { Frame("a"), null, Frame("b") };

            Assert.That(DebugStopFrameSelector.TakeTop(frames, 5).Select(frame => frame.FunctionName),
                Is.EqualTo(new[] { "a", "b" }));
        }

        // ────────────────────────────── SelectForNativeException ──────────────────────────────

        [Test]
        public void SelectForNativeException_KeepsTheTopFrameAndSolutionSources()
        {
            var frames = new List<DebugStackFrameInfo>
            {
                Frame("RaiseException", @"C:\Windows\System32\KernelBase.dll"),
                Frame("std::runtime_error"),
                Frame("Matrix::operator*", SolutionDirectory + @"\Matrix.h"),
                Frame("main", SolutionDirectory + @"\CPlusApplication1.cpp"),
                Frame("invoke_main", @"C:\Program Files\VS\exe_common.inl"),
                Frame("__scrt_common_main_seh", @"C:\Program Files\VS\exe_common.inl")
            };

            IReadOnlyList<DebugStackFrameInfo> result =
                DebugStopFrameSelector.SelectForNativeException(frames, IsInSolution);

            Assert.That(result.Select(frame => frame.FunctionName), Is.EqualTo(new[]
            {
                "RaiseException",
                "std::runtime_error",
                "Matrix::operator*",
                "main",
                "invoke_main"
            }));
        }

        [Test]
        public void SelectForNativeException_WithoutSolutionSources_FillsInOrder()
        {
            var frames = new List<DebugStackFrameInfo>();
            for (int i = 0; i < 8; i++)
                frames.Add(Frame("Frame" + i));

            IReadOnlyList<DebugStackFrameInfo> result =
                DebugStopFrameSelector.SelectForNativeException(frames, IsInSolution);

            Assert.That(result.Select(frame => frame.FunctionName),
                Is.EqualTo(new[] { "Frame0", "Frame1", "Frame2", "Frame3", "Frame4" }));
        }

        [Test]
        public void SelectForNativeException_WithoutPredicate_FillsInOrder()
        {
            var frames = new List<DebugStackFrameInfo> { Frame("a", SolutionDirectory + @"\a.cpp"), Frame("b") };

            IReadOnlyList<DebugStackFrameInfo> result =
                DebugStopFrameSelector.SelectForNativeException(frames, null);

            Assert.That(result.Select(frame => frame.FunctionName), Is.EqualTo(new[] { "a", "b" }));
        }

        [Test]
        public void SelectForNativeException_AllSolutionSources_IsLimited()
        {
            var frames = new List<DebugStackFrameInfo>();
            for (int i = 0; i < 10; i++)
                frames.Add(Frame("Frame" + i, SolutionDirectory + @"\frame" + i + ".cpp"));

            IReadOnlyList<DebugStackFrameInfo> result =
                DebugStopFrameSelector.SelectForNativeException(frames, IsInSolution);

            Assert.That(result, Has.Count.EqualTo(DebugStopFrameSelector.MaxFrames));
            Assert.That(result[0].FunctionName, Is.EqualTo("Frame0"));
            Assert.That(result[4].FunctionName, Is.EqualTo("Frame4"));
        }

        [Test]
        public void SelectForNativeException_ThrowingPredicate_IsTreatedAsNotInSolution()
        {
            var frames = new List<DebugStackFrameInfo> { Frame("a"), Frame("b", @"D:\x\b.cpp"), Frame("c") };

            IReadOnlyList<DebugStackFrameInfo> result = DebugStopFrameSelector.SelectForNativeException(
                frames,
                _ => throw new InvalidOperationException("no solution"));

            Assert.That(result.Select(frame => frame.FunctionName), Is.EqualTo(new[] { "a", "b", "c" }));
        }

        [Test]
        public void SelectForNativeException_EmptyInput_IsEmpty()
        {
            Assert.Multiple(() =>
            {
                Assert.That(DebugStopFrameSelector.SelectForNativeException(null, IsInSolution), Is.Empty);
                Assert.That(DebugStopFrameSelector.SelectForNativeException(new List<DebugStackFrameInfo>(), IsInSolution), Is.Empty);
            });
        }
    }
}
