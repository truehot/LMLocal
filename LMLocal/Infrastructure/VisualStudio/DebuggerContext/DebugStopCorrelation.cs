using System;
using System.Diagnostics;
using LMLocal.Core.Common;
using LMLocal.Core.Models;

namespace LMLocal.Infrastructure.VisualStudio.DebuggerContext
{
    /// <summary>Ties engine exception events to the stop they belong to: only an event received during an exception stop is used.</summary>
    /// <remarks>
    /// An event received before the break cannot be told apart from a caught exception that did not stop, so it is only logged
    /// with its age. The process does not run in Break Mode, so an event received during the stop belongs to it.
    /// </remarks>
    internal sealed class DebugStopCorrelation
    {
        private readonly object _sync = new object();
        private readonly Func<long> _nowMs;

        private long _generation;
        private bool _inStop;
        private DebugStopReason _reason = DebugStopReason.None;
        private int _threadId;
        private DebugExceptionEventSnapshot _attached;
        private long _attachedGeneration;

        // The last event before the break: kept for the diagnostic log only, never attached.
        private DebugExceptionEventSnapshot _beforeBreak;
        private long _beforeBreakReceivedMs;

        public DebugStopCorrelation()
            : this(() => Stopwatch.GetTimestamp() * 1000 / Stopwatch.Frequency)
        {
        }

        /// <summary>Test seam: <paramref name="nowMs"/> is a monotonic clock in milliseconds.</summary>
        internal DebugStopCorrelation(Func<long> nowMs)
        {
            _nowMs = nowMs ?? throw new ArgumentNullException(nameof(nowMs));
        }

        /// <summary>Starts a new stop episode and returns its generation; an event received before the break is logged and dropped.</summary>
        public long BeginStop(DebugStopReason reason, int threadId)
        {
            lock (_sync)
            {
                _generation++;
                _inStop = true;
                _reason = reason;
                _threadId = threadId;
                _attached = null;
                _attachedGeneration = 0;

                if (_beforeBreak != null && DebugStopPolicy.GetKind(reason) == DebugStopKind.Exception)
                {
                    long ageMs = _nowMs() - _beforeBreakReceivedMs;
                    InternalLogger.Info(
                        $"DebugStopCorrelation: the engine event '{_beforeBreak.Name}' (thread {_beforeBreak.ThreadId}) " +
                        $"came {ageMs} ms before the break; not used.");
                }

                _beforeBreak = null;
                return _generation;
            }
        }

        /// <summary>Records an event: the first one of the same thread during an exception stop belongs to it; any other is not used.</summary>
        public void OnExceptionEvent(DebugExceptionEventSnapshot snapshot)
        {
            if (snapshot == null)
                return;

            lock (_sync)
            {
                if (!_inStop)
                {
                    _beforeBreak = snapshot;
                    _beforeBreakReceivedMs = _nowMs();
                    return;
                }

                if (DebugStopPolicy.GetKind(_reason) == DebugStopKind.Exception
                    && _attached == null
                    && MatchesThread(snapshot, _threadId))
                {
                    _attached = snapshot;
                    _attachedGeneration = _generation;
                }
            }
        }

        /// <summary>The exception event of this stop, or null when none was received during it.</summary>
        public DebugExceptionEventSnapshot GetSnapshot(long generation)
        {
            lock (_sync)
            {
                return generation > 0 && generation == _attachedGeneration ? _attached : null;
            }
        }

        /// <summary>Ends the stop episode on continue, step, end of program, stop, disabled feature or disposal.</summary>
        public void Invalidate()
        {
            lock (_sync)
            {
                _generation++;
                _inStop = false;
                _reason = DebugStopReason.None;
                _threadId = 0;
                _attached = null;
                _attachedGeneration = 0;
                _beforeBreak = null;
            }
        }

        /// <summary>Unknown ids on either side do not block the match; two known and different ids do.</summary>
        private static bool MatchesThread(DebugExceptionEventSnapshot snapshot, int threadId)
        {
            return threadId <= 0 || snapshot.ThreadId <= 0 || snapshot.ThreadId == threadId;
        }
    }
}
