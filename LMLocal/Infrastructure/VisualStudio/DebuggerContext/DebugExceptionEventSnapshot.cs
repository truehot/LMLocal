namespace LMLocal.Infrastructure.VisualStudio.DebuggerContext
{
    /// <summary>Exception data copied out of a debug engine event, so no COM object outlives the callback.</summary>
    internal sealed class DebugExceptionEventSnapshot
    {
        /// <summary>Exception name reported by the engine, for example <c>std::runtime_error</c>. Null when unknown.</summary>
        public string Name { get; set; }

        /// <summary>Description reported by the engine; it may be localized and must not be parsed. Null when unknown.</summary>
        public string Description { get; set; }

        /// <summary>Exception code reported by the engine: the native code, not a C++ type. Null when unknown.</summary>
        public uint? Code { get; set; }

        /// <summary>Debugger thread id the event belongs to, 0 when unknown.</summary>
        public int ThreadId { get; set; }

        /// <summary>EVENTATTRIBUTES sent with the event; kept for the diagnostic log only.</summary>
        public uint Attributes { get; set; }
    }
}
