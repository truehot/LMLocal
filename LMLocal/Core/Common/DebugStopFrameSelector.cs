using System;
using System.Collections.Generic;
using LMLocal.Core.Models;

namespace LMLocal.Core.Common
{
    /// <summary>Chooses which read frames end up in the prompt; the debugger may inspect more frames than are sent.</summary>
    internal static class DebugStopFrameSelector
    {
        /// <summary>Maximum number of frames sent to the model.</summary>
        public const int MaxFrames = 5;

        /// <summary>Maximum number of frames read for a native exception before the selection.</summary>
        public const int MaxInspectedNativeFrames = 20;

        /// <summary>The first <paramref name="max"/> frames in their original order.</summary>
        public static IReadOnlyList<DebugStackFrameInfo> TakeTop(IReadOnlyList<DebugStackFrameInfo> frames, int max)
        {
            if (frames == null || frames.Count == 0 || max <= 0)
                return new List<DebugStackFrameInfo>();

            int count = Math.Min(frames.Count, max);
            var result = new List<DebugStackFrameInfo>(count);

            for (int i = 0; i < count; i++)
            {
                if (frames[i] != null)
                    result.Add(frames[i]);
            }

            return result;
        }

        /// <summary>Native exception frames: the top frame, then the frames with source inside the solution, then the rest in order.</summary>
        /// <param name="inspected">Frames read from the debugger, innermost first.</param>
        /// <param name="isInSolution">Tells whether a frame source belongs to the open solution. May be null.</param>
        public static IReadOnlyList<DebugStackFrameInfo> SelectForNativeException(
            IReadOnlyList<DebugStackFrameInfo> inspected,
            Func<string, bool> isInSolution)
        {
            if (inspected == null || inspected.Count == 0)
                return new List<DebugStackFrameInfo>();

            var selected = new bool[inspected.Count];
            int selectedCount = 0;

            if (inspected[0] != null)
            {
                selected[0] = true;
                selectedCount++;
            }

            for (int i = 1; i < inspected.Count && selectedCount < MaxFrames; i++)
            {
                if (inspected[i] == null || !IsInSolution(inspected[i], isInSolution))
                    continue;

                selected[i] = true;
                selectedCount++;
            }

            for (int i = 1; i < inspected.Count && selectedCount < MaxFrames; i++)
            {
                if (inspected[i] == null || selected[i])
                    continue;

                selected[i] = true;
                selectedCount++;
            }

            var result = new List<DebugStackFrameInfo>(selectedCount);
            for (int i = 0; i < inspected.Count; i++)
            {
                if (selected[i])
                    result.Add(inspected[i]);
            }

            return result;
        }

        private static bool IsInSolution(DebugStackFrameInfo frame, Func<string, bool> isInSolution)
        {
            if (isInSolution == null || string.IsNullOrWhiteSpace(frame.File))
                return false;

            try
            {
                return isInSolution(frame.File);
            }
            catch (Exception ex)
            {
                InternalLogger.Warn($"ExplainDebugStop: cannot classify the frame source '{frame.File}'", ex);
                return false;
            }
        }
    }
}
