namespace LMLocal.Infrastructure.VisualStudio.DebuggerContext
{
    /// <summary>Source position of the stopping frame; file and line are independent and either may be missing.</summary>
    internal sealed class DebugFrameLocation
    {
        /// <summary>Full path of the source file. Null when the frame has no source information.</summary>
        public string File { get; set; }

        /// <summary>One-based line, 0 when unknown.</summary>
        public int Line { get; set; }
    }
}
