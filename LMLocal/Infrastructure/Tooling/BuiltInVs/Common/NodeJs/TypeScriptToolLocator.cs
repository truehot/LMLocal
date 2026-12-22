using System;
using System.Collections.Generic;
using System.IO;
using LMLocal.Core.Common;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Cpp;

namespace LMLocal.Infrastructure.Tooling.BuiltInVs.Common.NodeJs
{
    /// <summary>Finds the Node executable and the TypeScript parser that ship with Visual Studio.</summary>
    internal interface ITypeScriptToolLocator
    {
        /// <summary>Returns true when both files were found; the answer, including a negative one, is kept until Visual Studio restarts.</summary>
        bool TryLocate(out string nodePath, out string tsServerPath);
    }

    /// <summary>Locates <c>node.exe</c> and <c>tsserver.js</c> next to the running IDE; nothing is downloaded or installed.</summary>
    internal sealed class TypeScriptToolLocator : ITypeScriptToolLocator
    {
        private const string TsServerRelativePath = @"CommonExtensions\Microsoft\TSServer\tsserver.js";
        private const string NodeRelativePath = @"..\..\MSBuild\Microsoft\VisualStudio\NodeJs\node.exe";

        private static readonly Lazy<TypeScriptToolLocator> LazyShared =
            new Lazy<TypeScriptToolLocator>(() => new TypeScriptToolLocator());

        private readonly Func<IReadOnlyList<string>> _visualStudioDirectories;
        private readonly object _gate = new object();

        private bool _resolved;
        private string _nodePath;
        private string _tsServerPath;

        /// <summary>Process-wide instance for callers without dependency injection.</summary>
        public static TypeScriptToolLocator Shared => LazyShared.Value;

        /// <param name="visualStudioDirectories">Folders that may hold the IDE tools; the running IDE's own folders by default.</param>
        internal TypeScriptToolLocator(Func<IReadOnlyList<string>> visualStudioDirectories = null)
        {
            _visualStudioDirectories = visualStudioDirectories ?? CppToolchainLocator.FindVisualStudioDirectories;
        }

        public bool TryLocate(out string nodePath, out string tsServerPath)
        {
            lock (_gate)
            {
                if (!_resolved)
                {
                    _resolved = true;
                    Locate(out _nodePath, out _tsServerPath);
                }

                nodePath = _nodePath;
                tsServerPath = _tsServerPath;
                return nodePath != null && tsServerPath != null;
            }
        }

        private void Locate(out string nodePath, out string tsServerPath)
        {
            nodePath = null;
            tsServerPath = null;

            foreach (string directory in _visualStudioDirectories() ?? new string[0])
            {
                if (string.IsNullOrWhiteSpace(directory))
                    continue;

                string tsServer = CombineQuietly(directory, TsServerRelativePath);
                if (!IsUsableFile(tsServer))
                    continue;

                string node = CombineQuietly(directory, NodeRelativePath);
                if (!IsUsableFile(node))
                    continue;

                tsServerPath = tsServer;
                nodePath = node;
                return;
            }
        }

        private static bool IsUsableFile(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return false;

            try
            {
                return File.Exists(path);
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static string CombineQuietly(string directory, string relativePath)
        {
            try
            {
                return Path.GetFullPath(Path.Combine(directory, relativePath));
            }
            catch (Exception ex)
            {
                InternalLogger.Debug($"TypeScriptToolLocator: cannot resolve a path under '{directory}': {ex.Message}");
                return null;
            }
        }
    }
}
