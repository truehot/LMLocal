using System;
using System.Threading;
using System.Threading.Tasks;
using EnvDTE;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Core.Common;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common;
using LMLocal.Infrastructure.VisualStudio.DebuggerContext;
using Microsoft.VisualStudio.Shell;

namespace LMLocal.Infrastructure.VisualStudio
{
    /// <summary>
    /// Package-side view of <see cref="DebuggerContextService"/>: the package owns the moment the
    /// debugger events are subscribed, the DI container owns the disposal.
    /// </summary>
    internal interface IDebuggerContextTracker : IDebuggerContextService
    {
        /// <summary>
        /// Subscribes to the debugger events.
        /// </summary>
        void Initialize();
    }

    /// <summary>Coordinates one stop: decides whether the banner is shown, correlates the engine exception data and delegates the collection.</summary>
    internal sealed class DebuggerContextService : IDebuggerContextTracker, IDisposable
    {
        private readonly ISettingsManager _settingsManager;
        private readonly IVsDependencies _vsDependencies;
        private readonly IDebuggerSessionReader _sessionReader;
        private readonly IDebuggerExceptionEventSource _exceptionEventSource;
        private readonly DebugStopCorrelation _correlation;
        private readonly DebuggerStopCollector _collector;
        private readonly DebuggerThreading _threading;

        // Strong references on purpose: a COM event object that no field points at can be collected
        // by the GC, and the subscription then dies silently.
        private DTE _dte;
        private DebuggerEvents _debuggerEvents;

        private volatile DebugStopInfo _current;
        private long _stopGeneration;
        private bool _initialized;
        private bool _disposed;

        public DebuggerContextService(
            ISettingsManager settingsManager,
            IVsDependencies vsDependencies,
            IDebuggerSessionReader sessionReader,
            IDebuggerExceptionEventSource exceptionEventSource,
            DebugStopCorrelation correlation,
            DebuggerStopCollector collector,
            DebuggerThreading threading)
        {
            _settingsManager = settingsManager ?? throw new ArgumentNullException(nameof(settingsManager));
            _vsDependencies = vsDependencies ?? throw new ArgumentNullException(nameof(vsDependencies));
            _sessionReader = sessionReader ?? throw new ArgumentNullException(nameof(sessionReader));
            _exceptionEventSource = exceptionEventSource ?? throw new ArgumentNullException(nameof(exceptionEventSource));
            _correlation = correlation ?? throw new ArgumentNullException(nameof(correlation));
            _collector = collector ?? throw new ArgumentNullException(nameof(collector));
            _threading = threading ?? throw new ArgumentNullException(nameof(threading));
        }

        /// <inheritdoc />
        public event Action StopChanged;

        /// <inheritdoc />
        public DebugStopInfo Current => _current;

        /// <inheritdoc />
        public void Initialize()
        {
            if (_initialized || _disposed)
                return;

            try
            {
                ThreadHelper.ThrowIfNotOnUIThread();

                _dte = _vsDependencies.GetDTE();
                if (_dte == null)
                {
                    InternalLogger.Warn("DebuggerContextService: the DTE automation model is not available; the debugger banner is disabled.");
                    return;
                }

                _debuggerEvents = _dte.Events?.DebuggerEvents;
                if (_debuggerEvents == null)
                {
                    InternalLogger.Warn("DebuggerContextService: the debugger events object is not available; the debugger banner is disabled.");
                    return;
                }

                _debuggerEvents.OnEnterBreakMode += OnEnterBreakMode;
                _debuggerEvents.OnEnterRunMode += OnEnterRunMode;
                _debuggerEvents.OnEnterDesignMode += OnEnterDesignMode;

                _exceptionEventSource.ExceptionEvent += OnExceptionEvent;
                _exceptionEventSource.Subscribe();

                _settingsManager.SettingsChanged += OnSettingsChanged;

                _initialized = true;

                InternalLogger.Info("DebuggerContextService: subscribed to the debugger events.");
            }
            catch (Exception ex)
            {
                InternalLogger.Error("DebuggerContextService: cannot subscribe to the debugger events.", ex);
            }
        }

        /// <inheritdoc />
        public async Task<DebugStopContext> CollectContextAsync(CancellationToken cancellationToken = default)
        {
            if (_current == null || _disposed)
                return null;

            try
            {
                return await _threading.RunOnMainThreadAsync(CollectOnMainThread, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                return null;
            }
        }

        /// <summary>The whole collection; every DTE read in it requires the UI thread.</summary>
        private DebugStopContext CollectOnMainThread()
        {
            DebugStopInfo info = _current;
            if (info == null || _disposed)
            {
                InternalLogger.Info("ExplainDebugStop: the stop is gone; nothing is collected.");
                return null;
            }

            return _collector.Collect(info, _correlation.GetSnapshot(_stopGeneration));
        }

        #region Debugger events

        /// <summary>
        /// The single place that decides whether the banner is shown. Only the cheap part is read here: no
        /// stack and no variables, because evaluating them at the moment of the stop can fight with the
        /// Exception Helper.
        /// </summary>
        private void OnEnterBreakMode(dbgEventReason reason, ref dbgExecutionAction executionAction)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            // The action is deliberately left untouched: overriding it would change what the debugger does.
            try
            {
                DebugStopReason stopReason = DebugStopPolicy.FromEventReasonName(reason.ToString());

                if (!IsFeatureEnabled() || !DebugStopPolicy.ShouldShow(stopReason))
                {
                    InvalidateCorrelation();
                    PublishStop(null);
                    return;
                }

                int threadId = _sessionReader.ReadCurrentThreadId();
                long generation = _correlation.BeginStop(stopReason, threadId);
                _stopGeneration = generation;

                var info = new DebugStopInfo
                {
                    Reason = stopReason,
                    Kind = DebugStopPolicy.GetKind(stopReason)
                };

                DebugFrameLocation location = _sessionReader.ReadLocation();
                info.File = location.File;
                info.Line = location.Line;

                InternalLogger.Info(
                    $"DebuggerContextService: stop '{stopReason}' at '{info.File}' line {info.Line} (generation {generation}).");

                PublishStop(info);
            }
            catch (Exception ex)
            {
                InternalLogger.Error("DebuggerContextService: OnEnterBreakMode failed.", ex);
            }
        }

        private void OnEnterRunMode(dbgEventReason reason)
        {
            InvalidateCorrelation();
            PublishStop(null);
        }

        private void OnEnterDesignMode(dbgEventReason reason)
        {
            InvalidateCorrelation();
            PublishStop(null);
        }

        /// <summary>
        /// Called on the debugger thread. It only records the snapshot; the stop itself is read later, on the click.
        /// Nothing is recorded while the feature is off.
        /// </summary>
        private void OnExceptionEvent(DebugExceptionEventSnapshot snapshot)
        {
            if (_disposed || !IsFeatureEnabled())
                return;

            try
            {
                _correlation.OnExceptionEvent(snapshot);
            }
            catch (Exception ex)
            {
                InternalLogger.Warn("DebuggerContextService: correlating a debug engine exception event failed", ex);
            }
        }

        private void OnSettingsChanged(AppSettings settings)
        {
            try
            {
                if (settings?.EnableDebuggerContext == false)
                {
                    InvalidateCorrelation();
                    PublishStop(null);
                }
            }
            catch (Exception ex)
            {
                InternalLogger.Warn("DebuggerContextService: reacting to the settings change failed", ex);
            }
        }

        #endregion

        private bool IsFeatureEnabled()
        {
            try
            {
                return _settingsManager.Current?.EnableDebuggerContext ?? false;
            }
            catch (InvalidOperationException)
            {
                // Settings are not loaded yet: behave as if the feature is off.
                return false;
            }
            catch (Exception ex)
            {
                InternalLogger.Warn("DebuggerContextService: cannot read the settings", ex);
                return false;
            }
        }

        #region Publishing

        /// <summary>
        /// Raises <see cref="StopChanged"/> on the UI thread. A repeated stop and a repeated hide are dropped.
        /// </summary>
        private void PublishStop(DebugStopInfo info)
        {
            if (_disposed)
                return;

            try
            {
                _threading.RunOnMainThread(() => ApplyStop(info));
            }
            catch (Exception ex)
            {
                InternalLogger.Warn("DebuggerContextService: cannot marshal the stop to the UI thread", ex);
            }
        }

        private void ApplyStop(DebugStopInfo info)
        {
            if (_disposed)
                return;

            DebugStopInfo previous = _current;

            if (info == null && previous == null)
                return;

            if (info != null && info.Equals(previous))
                return;

            _current = info;

            try
            {
                StopChanged?.Invoke();
            }
            catch (Exception ex)
            {
                InternalLogger.Error("DebuggerContextService: a StopChanged subscriber failed.", ex);
            }
        }

        /// <summary>
        /// Drops everything correlated with the stop episode that is ending. A later stop never inherits it.
        /// </summary>
        private void InvalidateCorrelation()
        {
            _stopGeneration = 0;
            _correlation.Invalidate();
        }

        #endregion

        private void UnsubscribeDebuggerEvents(DebuggerEvents debuggerEvents)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            if (debuggerEvents == null)
                return;

            debuggerEvents.OnEnterBreakMode -= OnEnterBreakMode;
            debuggerEvents.OnEnterRunMode -= OnEnterRunMode;
            debuggerEvents.OnEnterDesignMode -= OnEnterDesignMode;
        }

        public void Dispose()
        {
            // The DI container may dispose the same instance twice, because it is registered under two interfaces.
            if (_disposed)
                return;

            _disposed = true;

            try
            {
                _settingsManager.SettingsChanged -= OnSettingsChanged;
                _exceptionEventSource.ExceptionEvent -= OnExceptionEvent;

                // Captured: off the UI thread the unsubscription runs later, after the field is cleared below.
                DebuggerEvents debuggerEvents = _debuggerEvents;

                _threading.RunOnMainThread(() =>
                {
                    ThreadHelper.ThrowIfNotOnUIThread();
                    UnsubscribeDebuggerEvents(debuggerEvents);
                    _exceptionEventSource.Unsubscribe();
                });
            }
            catch (Exception ex)
            {
                InternalLogger.Warn("DebuggerContextService: cannot unsubscribe from the debugger events", ex);
            }
            finally
            {
                InvalidateCorrelation();
                _debuggerEvents = null;
                _dte = null;
                _current = null;
                StopChanged = null;
            }
        }
    }
}
