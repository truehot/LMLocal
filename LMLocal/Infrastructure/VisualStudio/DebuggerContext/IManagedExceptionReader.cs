using System.Collections.Generic;
using LMLocal.Core.Models;

namespace LMLocal.Infrastructure.VisualStudio.DebuggerContext
{
    /// <summary>Reads the .NET exception chain through explicit debugger expressions; used only for a confirmed managed frame.</summary>
    internal interface IManagedExceptionReader
    {
        /// <summary>Reads the chain outermost first, at most three levels; never throws.</summary>
        IReadOnlyList<DebugExceptionInfo> ReadExceptionChain(DebuggerCollectBudget budget);
    }
}
