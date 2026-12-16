using System.Collections.Generic;

namespace LMLocal.Infrastructure.Tooling.BuiltInVs.Common
{
    /// <summary>
    /// Typed contract between a tool result that writes several files and <see cref="ToolFileOpener"/>: the multi-file
    /// counterpart of <see cref="IToolFileOpenResult"/>.
    /// </summary>
    internal interface IToolFilesOpenResult
    {
        /// <summary>
        /// Paths of the files the call actually wrote, in write order; empty when nothing was written.
        /// </summary>
        IReadOnlyList<string> FilesToOpen { get; }
    }
}
