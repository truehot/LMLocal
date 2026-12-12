using System;
using LMLocal.Core.Common;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Debugger.Interop;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;

namespace LMLocal.Infrastructure.VisualStudio.DebuggerContext
{
    /// <summary>Receives debug engine events and copies the exception ones into plain snapshots; the only place that sees <see cref="IDebugExceptionEvent2"/>.</summary>
    internal sealed class VsDebuggerExceptionEventSource : IDebuggerExceptionEventSource, IDebugEventCallback2, IDisposable
    {
        private readonly DebuggerThreading _threading;

        private IVsDebugger _debugger;
        private bool _subscribed;
        private bool _disposed;

        public VsDebuggerExceptionEventSource(DebuggerThreading threading)
        {
            _threading = threading ?? throw new ArgumentNullException(nameof(threading));
        }

        /// <inheritdoc />
        public bool IsAvailable => _debugger != null;

        /// <inheritdoc />
        public event Action<DebugExceptionEventSnapshot> ExceptionEvent;

        /// <inheritdoc />
        public void Subscribe()
        {
            if (_subscribed || _disposed)
                return;

            try
            {
                ThreadHelper.ThrowIfNotOnUIThread();

                _debugger = ServiceProvider.GlobalProvider.GetService(typeof(SVsShellDebugger)) as IVsDebugger;
                if (_debugger == null)
                {
                    InternalLogger.Warn(
                        "VsDebuggerExceptionEventSource: IVsDebugger is not available; debug engine exception metadata is not read.");
                    return;
                }

                int hr = _debugger.AdviseDebugEventCallback(this);
                if (hr != VSConstants.S_OK)
                {
                    InternalLogger.Warn(
                        $"VsDebuggerExceptionEventSource: AdviseDebugEventCallback failed with 0x{hr:X8}; " +
                        "debug engine exception metadata is not read.");
                    _debugger = null;
                    return;
                }

                _subscribed = true;

                InternalLogger.Info("VsDebuggerExceptionEventSource: subscribed to the debug engine events.");
            }
            catch (Exception ex)
            {
                InternalLogger.Error("VsDebuggerExceptionEventSource: cannot subscribe to the debug engine events.", ex);
                _debugger = null;
            }
        }

        /// <inheritdoc />
        /// <remarks>Off the UI thread nothing changes, so a later call on the UI thread can still unadvise.</remarks>
        public void Unsubscribe()
        {
            if (!_subscribed)
                return;

            try
            {
                ThreadHelper.ThrowIfNotOnUIThread();

                IVsDebugger debugger = _debugger;
                _subscribed = false;
                _debugger = null;

                debugger?.UnadviseDebugEventCallback(this);
                InternalLogger.Info("VsDebuggerExceptionEventSource: unsubscribed from the debug engine events.");
            }
            catch (Exception ex)
            {
                InternalLogger.Warn("VsDebuggerExceptionEventSource: cannot unsubscribe from the debug engine events", ex);
            }
        }

        /// <summary>The debug engine callback: it stores a small snapshot and always returns success, so the debugger is never broken here.</summary>
        public int Event(
            IDebugEngine2 pEngine,
            IDebugProcess2 pProcess,
            IDebugProgram2 pProgram,
            IDebugThread2 pThread,
            IDebugEvent2 pEvent,
            ref Guid riidEvent,
            uint dwAttrib)
        {
            if (_disposed)
                return VSConstants.S_OK;

            try
            {
                if (!(pEvent is IDebugExceptionEvent2 exceptionEvent))
                    return VSConstants.S_OK;

                var snapshot = new DebugExceptionEventSnapshot();

                var exceptions = new EXCEPTION_INFO[1];
                if (exceptionEvent.GetException(exceptions) == VSConstants.S_OK)
                {
                    EXCEPTION_INFO info = exceptions[0];
                    snapshot.Name = Trimmed(info.bstrExceptionName);
                    snapshot.Code = info.dwCode != 0 ? (uint?)info.dwCode : null;
                }

                if (exceptionEvent.GetExceptionDescription(out string description) == VSConstants.S_OK)
                    snapshot.Description = Trimmed(description);

                if (pThread != null)
                {
                    if (pThread.GetThreadId(out uint threadId) == VSConstants.S_OK
                        && threadId > 0
                        && threadId <= int.MaxValue)
                    {
                        snapshot.ThreadId = (int)threadId;
                    }
                }

                snapshot.Attributes = dwAttrib;

                // Debug level: first-chance exceptions can be frequent, the used snapshot is logged once per collection.
                InternalLogger.Debug(
                    $"VsDebuggerExceptionEventSource: exception '{snapshot.Name}', code 0x{(snapshot.Code ?? 0):X8}, " +
                    $"thread {snapshot.ThreadId}, attributes 0x{dwAttrib:X8}.");

                ExceptionEvent?.Invoke(snapshot);
            }
            catch (Exception ex)
            {
                InternalLogger.Warn("VsDebuggerExceptionEventSource: reading the debug engine exception event failed", ex);
            }

            return VSConstants.S_OK;
        }

        public void Dispose()
        {
            if (_disposed)
                return;

            _disposed = true;
            ExceptionEvent = null;

            try
            {
                _threading.RunOnMainThread(() =>
                {
                    ThreadHelper.ThrowIfNotOnUIThread();
                    Unsubscribe();
                });
            }
            catch (Exception ex)
            {
                InternalLogger.Warn("VsDebuggerExceptionEventSource: cannot unsubscribe on disposal", ex);
            }
        }

        private static string Trimmed(string value)
        {
            return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        }
    }
}
