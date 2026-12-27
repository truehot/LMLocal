using LMLocal.Infrastructure.VisualStudio;
using System.Collections.Generic;
using System.Linq;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.Persistence;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.FileListing;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Scripting;
using LMLocal.Infrastructure.Tooling.Scripts;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Implementations;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Snapshot;
using LMLocal.Tests.Unit.Internal.TestHelpers;
using Moq;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Tooling.BuiltInVs.Implementations
{
    /// <summary>
    /// The IPC RunTool command (E2E tests) maps positional arguments to parameters: Required first, then the rest in
    /// declaration order. A new optional parameter declared in the middle shifts every later positional argument
    /// (format_document "file|false" once sent "false" as a file path), so new optional parameters must come last.
    /// </summary>
    [TestFixture]
    public class ToolParameterOrderTests
    {
        /// <summary>
        /// Same ordering rule as IpcCommandHandler: Required in declared order, then the remaining properties in declaration order.
        /// </summary>
        private static List<string> PositionalOrder(ToolDefinition definition)
        {
            var props = definition.Parameters.Properties;
            var required = definition.Parameters.Required ?? new List<string>();
            var ordered = required.Where(props.ContainsKey).ToList();
            ordered.AddRange(props.Keys.Where(k => !ordered.Contains(k)));
            return ordered;
        }

        [Test]
        public void FormatDocument_PositionalOrderIsUnchanged()
        {
            var tool = new FormatDocument(
                Mock.Of<IVsDependencies>(), TestWorkspaceContext.ForSolution(@"C:\sol"), Mock.Of<IPathResolver>(), Mock.Of<ISnapshotManager>(), Mock.Of<IFileSystem>());

            Assert.That(PositionalOrder(tool.GetToolInfo()), Is.EqualTo(new[] { "file_path", "organize_usings", "file_paths" }));
        }

        [Test]
        public void FindFiles_PositionalOrderIsUnchanged()
        {
            var tool = new FindFiles(TestWorkspaceContext.ForSolution(@"C:\sol"), Mock.Of<IVsSolutionFilesScanner>(), Mock.Of<ISearchResultCache>());

            Assert.That(PositionalOrder(tool.GetToolInfo()),
                Is.EqualTo(new[] { "file_name", "extension_filter", "project_filter", "page_token", "max_results", "file_names" }));
        }

        [Test]
        public void GetSymbolInfo_PositionalOrderIsUnchanged()
        {
            var tool = new GetSymbolInfo(Mock.Of<IPathResolver>(), Mock.Of<ISearchResultCache>(), Mock.Of<IFileSystem>());

            Assert.That(PositionalOrder(tool.GetToolInfo()),
                Is.EqualTo(new[] { "symbol_name", "file_path", "include_references", "max_references", "page_token", "symbol_names" }));
        }

        [Test]
        public void ReadFileLines_PositionalOrderIsUnchanged()
        {
            var tool = new ReadFileLines(TestWorkspaceContext.ForSolution(@"C:\sol"), Mock.Of<IPathResolver>(), Mock.Of<IFileSystem>());

            Assert.That(PositionalOrder(tool.GetToolInfo()), Is.EqualTo(new[] { "file_path", "start_line", "end_line", "files" }));
        }

        [Test]
        public void ScriptFiles_PositionalOrderIsUnchanged()
        {
            var tool = new ScriptFiles(
                Mock.Of<IScriptsConfigManager>(), Mock.Of<IScriptSandbox>(), TestWorkspaceContext.ForSolution(@"C:\sol"), Mock.Of<IChatPersistenceService>());

            Assert.That(PositionalOrder(tool.GetToolInfo()),
                Is.EqualTo(new[] { "action", "name", "start_line", "end_line", "filter", "limit", "offset", "section" }));
        }

        [Test]
        public void ReplaceFileLines_PositionalOrderIsUnchanged()
        {
            var tool = new ReplaceFileLines(
                TestWorkspaceContext.ForSolution(@"C:\sol"), Mock.Of<IPathResolver>(), Mock.Of<ISnapshotManager>(),
                Mock.Of<IFileSystem>(), Mock.Of<LMLocal.Infrastructure.Syntax.ISyntaxCheckerFactory>());

            Assert.That(PositionalOrder(tool.GetToolInfo()),
                Is.EqualTo(new[] { "file_path", "start_line", "old_lines", "new_lines", "edits" }));
        }

        [Test]
        public void SearchFileContent_PositionalOrderIsUnchanged()
        {
            var tool = new SearchFileContent(
                TestWorkspaceContext.ForSolution(@"C:\sol"), Mock.Of<LMLocal.Infrastructure.Tooling.BuiltInVs.Common.FileListing.IWorkspaceSourceFactory>(), Mock.Of<IPathResolver>(), Mock.Of<IVsSolutionFilesScanner>(), Mock.Of<ISearchResultCache>(), Mock.Of<IFileSystem>());

            Assert.That(PositionalOrder(tool.GetToolInfo()),
                Is.EqualTo(new[] { "text", "group_by", "extension_filter", "path", "page_token", "max_results", "texts", "context_lines" }));
        }

        [Test]
        public void SetFileProjectStatus_PositionalOrderIsUnchanged()
        {
            var tool = new SetFileProjectStatus(
                Mock.Of<IVsDependencies>(), TestWorkspaceContext.ForSolution(@"C:\sol"), Mock.Of<IPathResolver>(), Mock.Of<ISnapshotManager>(), Mock.Of<IFileSystem>());

            // The first four positions are unchanged; the file settings were appended after them.
            Assert.That(PositionalOrder(tool.GetToolInfo()),
                Is.EqualTo(new[] { "file_path", "project_path", "include", "file_paths", "build_action", "copy_to_output", "include_in_vsix" }));
        }

        [Test]
        public void InsertFileLines_PositionalOrderIsUnchanged()
        {
            var tool = new InsertFileLines(
                TestWorkspaceContext.ForSolution(@"C:\sol"), Mock.Of<IPathResolver>(), Mock.Of<ISnapshotManager>(),
                Mock.Of<IFileSystem>(), Mock.Of<LMLocal.Infrastructure.Syntax.ISyntaxCheckerFactory>());

            // 'inserts' is declared last: the IPC RunTool mapping of the single form is not shifted.
            Assert.That(PositionalOrder(tool.GetToolInfo()),
                Is.EqualTo(new[] { "file_path", "position", "new_lines", "expected_line", "inserts" }));
        }
    }
}
