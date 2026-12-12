using System.Collections.Generic;
using LMLocal.Core.Models;

namespace LMLocal.Infrastructure.VisualStudio.DebuggerContext
{
    /// <summary>Reads the current debugger stop through the automation model on the UI thread; every property may fail on its own.</summary>
    internal interface IDebuggerSessionReader
    {
        /// <summary>True while the debugger is in Break Mode.</summary>
        bool IsBreakMode();

        /// <summary>The source position of the current frame, independent of the stack and the exception.</summary>
        DebugFrameLocation ReadLocation();

        /// <summary>The runtime family of the current frame only; unknown when the debugger does not say.</summary>
        DebugRuntimeFamily ReadCurrentRuntimeFamily();

        /// <summary>The id of the current debugger thread, 0 when it is not available.</summary>
        int ReadCurrentThreadId();

        /// <summary>Reads the stack, stops at the frame limit, the budget or the first error, and reports which of them happened.</summary>
        DebugStackReadResult ReadFrames(DebuggerCollectBudget budget, int maxFrames);

        /// <summary>Reads the locals of the current frame; values only for the simple types of the frame language.</summary>
        IReadOnlyList<DebugLocalVariable> ReadLocals(DebugRuntimeFamily language, DebuggerCollectBudget budget);
    }
}
