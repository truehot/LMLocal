using System;
using System.IO;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Core.Models;

namespace LMLocal.Tests.Unit.Internal.TestHelpers
{
    /// <summary>Stand-in workspace for tests that need an open solution, an open folder or nothing open.</summary>
    internal sealed class TestWorkspaceContext : IWorkspaceContext
    {
        private TestWorkspaceContext(WorkspaceInfo current)
        {
            Current = current ?? WorkspaceInfo.None;
        }

        /// <summary>An open solution rooted at <paramref name="rootDirectory"/>.</summary>
        public static TestWorkspaceContext ForSolution(string rootDirectory)
        {
            return new TestWorkspaceContext(WorkspaceInfo.Solution(rootDirectory, Path.Combine(rootDirectory ?? string.Empty, "Test.sln")));
        }

        /// <summary>An open folder.</summary>
        public static TestWorkspaceContext ForFolder(string rootDirectory)
        {
            return new TestWorkspaceContext(WorkspaceInfo.Folder(rootDirectory));
        }

        /// <summary>Nothing is open.</summary>
        public static TestWorkspaceContext Closed => new TestWorkspaceContext(WorkspaceInfo.None);

        public WorkspaceInfo Current { get; private set; }

        public event Action<WorkspaceInfo> Changed;

        /// <summary>Moves the workspace to another state, as a transition would.</summary>
        public void Set(WorkspaceInfo current)
        {
            Current = current ?? WorkspaceInfo.None;
            Changed?.Invoke(Current);
        }
    }
}
