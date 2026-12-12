using System.Collections.Generic;
using LMLocal.Core.Models;

namespace LMLocal.Infrastructure.VisualStudio.DebuggerContext
{
    /// <summary>Result of one stack read: the frames plus an explicit statement of what was and was not obtained.</summary>
    internal sealed class DebugStackReadResult
    {
        private DebugStackReadResult()
        {
        }

        public DebugStackAvailability Availability { get; private set; }

        /// <summary>Short reason why the result is not complete. Null when nothing is known to be missing.</summary>
        public string Note { get; private set; }

        public IReadOnlyList<DebugStackFrameInfo> Frames { get; private set; } = new List<DebugStackFrameInfo>();

        public bool HasFrames => Frames != null && Frames.Count > 0;

        public static DebugStackReadResult Unavailable(string note)
        {
            return new DebugStackReadResult { Availability = DebugStackAvailability.Unavailable, Note = note };
        }

        public static DebugStackReadResult Empty()
        {
            return new DebugStackReadResult { Availability = DebugStackAvailability.Empty };
        }

        public static DebugStackReadResult Available(IReadOnlyList<DebugStackFrameInfo> frames)
        {
            if (frames == null || frames.Count == 0)
                return Empty();

            return new DebugStackReadResult { Availability = DebugStackAvailability.Available, Frames = frames };
        }

        public static DebugStackReadResult Partial(IReadOnlyList<DebugStackFrameInfo> frames, string note)
        {
            if (frames == null || frames.Count == 0)
                return Unavailable(note);

            return new DebugStackReadResult { Availability = DebugStackAvailability.Partial, Note = note, Frames = frames };
        }

        /// <summary>Result of an enumeration; <paramref name="stopNote"/> says why it was cut short, so no frames with a note is unavailable, not empty.</summary>
        public static DebugStackReadResult FromEnumeration(IReadOnlyList<DebugStackFrameInfo> frames, string stopNote)
        {
            return stopNote == null ? Available(frames) : Partial(frames, stopNote);
        }
    }
}
