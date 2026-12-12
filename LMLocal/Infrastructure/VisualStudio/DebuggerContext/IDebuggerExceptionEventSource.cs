using System;

namespace LMLocal.Infrastructure.VisualStudio.DebuggerContext
{
    /// <summary>Optional source of exception data reported by the debug engines; a failed subscription never disables the rest of the stop.</summary>
    internal interface IDebuggerExceptionEventSource
    {
        /// <summary>True once the debug engine events are subscribed.</summary>
        bool IsAvailable { get; }

        /// <summary>Raised on a debugger thread for every exception event; the snapshot holds no COM object.</summary>
        event Action<DebugExceptionEventSnapshot> ExceptionEvent;

        /// <summary>Subscribes; never throws.</summary>
        void Subscribe();

        /// <summary>Unsubscribes; safe to call more than once.</summary>
        void Unsubscribe();
    }
}
