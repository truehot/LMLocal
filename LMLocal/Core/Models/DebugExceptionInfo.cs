namespace LMLocal.Core.Models
{
    /// <summary>
    /// One level of the exception chain of a debugger stop: type, message and the optional engine code.
    /// </summary>
    public sealed class DebugExceptionInfo
    {
        /// <summary>Full type name, for example <c>System.NullReferenceException</c>. Null when unknown.</summary>
        public string Type { get; set; }

        /// <summary>Message of the exception. Null when the debugger did not expose one.</summary>
        public string Message { get; set; }

        /// <summary>Exception code reported by the debug engine; for native code it is usually the Win32 or SEH code, not the C++ type.</summary>
        public uint? Code { get; set; }
    }
}
