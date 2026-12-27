using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Abstractions;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Tooling.BuiltInVs
{
    /// <summary>
    /// Workspace table of the built-in tools: each tool declares where it works, and a new tool must be added here.
    /// </summary>
    [TestFixture]
    public class WorkspaceSupportTests
    {
        private static readonly Dictionary<string, WorkspaceSupport> Expected = new Dictionary<string, WorkspaceSupport>(StringComparer.Ordinal)
        {
            { "get_workspace_overview", WorkspaceSupport.SolutionOrFolder },
            { "read_file_lines", WorkspaceSupport.SolutionOrFolder },
            { "list_directory", WorkspaceSupport.SolutionOrFolder },
            { "find_files", WorkspaceSupport.SolutionOrFolder },
            { "search_file_content", WorkspaceSupport.SolutionOrFolder },
            { "search_solution_knowledge", WorkspaceSupport.SolutionOrFolder },
            { "get_symbol_info_js", WorkspaceSupport.SolutionOrFolder },
            { "get_active_document", WorkspaceSupport.SolutionOrFolder },
            { "create_file", WorkspaceSupport.SolutionOrFolder },
            { "delete_file", WorkspaceSupport.SolutionOrFolder },
            { "insert_file_lines", WorkspaceSupport.SolutionOrFolder },
            { "replace_file_lines", WorkspaceSupport.SolutionOrFolder },
            { "replace_file_content", WorkspaceSupport.SolutionOrFolder },
            { "format_document", WorkspaceSupport.SolutionOrFolder },
            { "get_changes_diff", WorkspaceSupport.SolutionOrFolder },
            { "git_read", WorkspaceSupport.SolutionOrFolder },
            { "build_solution", WorkspaceSupport.SolutionOrFolder },
            { "run_tests", WorkspaceSupport.SolutionOrFolder },
            { "get_symbol_info", WorkspaceSupport.Solution },
            { "inspect_type", WorkspaceSupport.Solution },
            { "set_file_project_status", WorkspaceSupport.Solution },
            { "todo_write", WorkspaceSupport.All },
            { "search_chat_history", WorkspaceSupport.All },
            { "csharp_script", WorkspaceSupport.All },
            { "script_files", WorkspaceSupport.All },
            { "run_command", WorkspaceSupport.SolutionOrFolder }
        };

        [Test]
        public void EveryBuiltInTool_DeclaresItsWorkspaces()
        {
            var actual = new Dictionary<string, WorkspaceSupport>(StringComparer.Ordinal);
            foreach (Type type in ToolTypes())
            {
                IBuiltInTool tool = Tool(type);
                actual[tool.ToolName] = tool.SupportedWorkspaces;
            }

            Assert.That(actual, Is.EquivalentTo(Expected));
        }

        [Test]
        public void NoTool_DeclaresNoWorkspace()
        {
            foreach (Type type in ToolTypes())
                Assert.That((int)Tool(type).SupportedWorkspaces, Is.Not.Zero, type.Name);
        }

        [TestCase((int)WorkspaceSupport.All, (int)WorkspaceKind.None, true)]
        [TestCase((int)WorkspaceSupport.All, (int)WorkspaceKind.Solution, true)]
        [TestCase((int)WorkspaceSupport.All, (int)WorkspaceKind.Folder, true)]
        [TestCase((int)WorkspaceSupport.SolutionOrFolder, (int)WorkspaceKind.None, false)]
        [TestCase((int)WorkspaceSupport.SolutionOrFolder, (int)WorkspaceKind.Solution, true)]
        [TestCase((int)WorkspaceSupport.SolutionOrFolder, (int)WorkspaceKind.Folder, true)]
        [TestCase((int)WorkspaceSupport.Solution, (int)WorkspaceKind.None, false)]
        [TestCase((int)WorkspaceSupport.Solution, (int)WorkspaceKind.Solution, true)]
        [TestCase((int)WorkspaceSupport.Solution, (int)WorkspaceKind.Folder, false)]
        [TestCase((int)WorkspaceSupport.Folder, (int)WorkspaceKind.None, false)]
        [TestCase((int)WorkspaceSupport.Folder, (int)WorkspaceKind.Solution, false)]
        [TestCase((int)WorkspaceSupport.Folder, (int)WorkspaceKind.Folder, true)]
        [TestCase((int)WorkspaceSupport.NothingOpen, (int)WorkspaceKind.None, true)]
        [TestCase((int)WorkspaceSupport.NothingOpen, (int)WorkspaceKind.Solution, false)]
        [TestCase((int)WorkspaceSupport.NothingOpen, (int)WorkspaceKind.Folder, false)]
        public void Supports_MatchesTheTable(int support, int kind, bool expected)
        {
            Assert.That(((WorkspaceSupport)support).Supports((WorkspaceKind)kind), Is.EqualTo(expected));
        }

        private static IEnumerable<Type> ToolTypes()
        {
            Type[] types;
            try
            {
                types = typeof(IBuiltInTool).Assembly.GetTypes();
            }
            catch (ReflectionTypeLoadException ex)
            {
                // Types that cannot be loaded outside Visual Studio are skipped; the rest are enough to check the table.
                types = ex.Types.Where(type => type != null).ToArray();
            }

            return types
                .Where(type => typeof(IBuiltInTool).IsAssignableFrom(type) && !type.IsAbstract && !type.IsInterface)
                .OrderBy(type => type.FullName, StringComparer.Ordinal)
                .ToList();
        }

        /// <summary>The tool name and the workspace declaration are constants, so an uninitialized instance reads them without dependencies.</summary>
        private static IBuiltInTool Tool(Type type)
        {
            return (IBuiltInTool)FormatterServices.GetUninitializedObject(type);
        }
    }
}
