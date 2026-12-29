using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json.Linq;

namespace LMLocal.Tests.E2E.VSIX
{
    //There tests might be a bit flaky due to the nature of launching VS and IPC, but we will try to make them as robust as possible with retries and timeouts.
    [TestClass]
    public class IpcCommandTest
    {
        private const string PipeName = "LMLocal.Ipc";

        [TestMethod]
        public async Task Ping_WorksAsync()
        {

            using (var cts = new CancellationTokenSource(TimeSpan.FromMinutes(2)))
            {
                System.Diagnostics.Process vsProcess = await VsLauncher.StartExperimentalInstanceAsync(cts.Token);

                try
                {
                    var client = await IpcClient.ConnectAsync(PipeName, TimeSpan.FromMinutes(1), cts.Token);
                    using (client)
                    {
                        string response = await client.SendCommandAsync("Ping", cts.Token);
                        Assert.AreEqual("Pong", response);
                    }
                }
                finally
                {
                    TryKill(vsProcess);
                }
            }
        }

        [TestMethod]
        public async Task RunTool_GetActiveDocument_ReturnsJsonAsync()
        {
            using (var cts = new CancellationTokenSource(TimeSpan.FromMinutes(2)))
            {
                System.Diagnostics.Process vs = await VsLauncher.StartExperimentalInstanceAsync(cts.Token);
                try
                {
                    var solutionPath = GetSolutionPath();
                    var client = await IpcClient.ConnectAsync(PipeName, TimeSpan.FromMinutes(1), cts.Token);
                    using (client)
                    {
                        string response = await client.SendCommandAsync($"OpenSolution|{solutionPath}", cts.Token);
                        Assert.AreEqual("OK", response);

                        response = await client.SendCommandAsync("RunTool|GetActiveDocument", cts.Token);
                        Assert.IsFalse(string.IsNullOrEmpty(response), "Response should not be empty");
                        Assert.StartsWith("{", response, $"Response should be JSON, but got: {response}");

                        var obj = JObject.Parse(response);
                        Assert.IsTrue(obj.ContainsKey("file_path"), "Response should contain 'file_path' key");
                        Assert.IsTrue(obj.ContainsKey("content"), "Response should contain 'content' key");
                    }
                }
                finally
                {
                    TryKill(vs);
                }
            }
        }

        [TestMethod]
        public async Task RunTool_SearchInFiles_FindsMatchesAsync()
        {
            using (var cts = new CancellationTokenSource(TimeSpan.FromMinutes(2)))
            {
                System.Diagnostics.Process vs = await VsLauncher.StartExperimentalInstanceAsync(cts.Token);
                try
                {
                    var solutionPath = GetSolutionPath();
                    var client = await IpcClient.ConnectAsync(PipeName, TimeSpan.FromMinutes(1), cts.Token);
                    using (client)
                    {
                        string response = await client.SendCommandAsync($"OpenSolution|{solutionPath}", cts.Token);
                        Assert.AreEqual("OK", response);

                        // search for project root name which should exist in solution files
                        response = await client.SendCommandAsync("RunTool|SearchInFiles|LMLocal", cts.Token);
                        var obj = JObject.Parse(response);
                        Assert.IsTrue(obj.ContainsKey("results"), "Response should contain 'results' key");
                        var results = obj["results"] as JArray;
                        Assert.IsNotNull(results, "'results' should be an array");
                        Assert.IsGreaterThan(0, results.Count, "Expected at least one search result for 'LMLocal'.");
                    }
                }
                finally
                {
                    TryKill(vs);
                }
            }
        }

        [TestMethod]
        public async Task RunTool_ReadFileLines_ReturnsLinesAsync()
        {
            using (var cts = new CancellationTokenSource(TimeSpan.FromMinutes(2)))
            {
                System.Diagnostics.Process vs = await VsLauncher.StartExperimentalInstanceAsync(cts.Token);
                try
                {
                    var solutionPath = GetSolutionPath();
                    var client = await IpcClient.ConnectAsync(PipeName, TimeSpan.FromMinutes(1), cts.Token);
                    using (client)
                    {
                        string response = await client.SendCommandAsync($"OpenSolution|{solutionPath}", cts.Token);
                        Assert.AreEqual("OK", response);

                        // Wait a bit for solution to fully load
                        await Task.Delay(2000, TestContext.CancellationToken);

                        // Read first 5 lines of a known file inside the solution
                        response = await client.SendCommandAsync("RunTool|ReadFileLines|LMLocal\\LMLocalPackage.cs|1|5", cts.Token);
                        Assert.IsFalse(string.IsNullOrEmpty(response), "Response should not be empty");
                        Assert.StartsWith("{", response, $"Response should be JSON, but got: {response}");

                        var obj = JObject.Parse(response);
                        Assert.IsTrue(obj.ContainsKey("file_path"), "Response should contain 'file_path' key");
                        Assert.IsTrue(obj.ContainsKey("content"), "Response should contain 'content' key");
                        Assert.IsFalse(obj.ContainsKey("start_line"), "Response should no longer contain 'start_line' key");
                        Assert.IsFalse(obj.ContainsKey("end_line"), "Response should no longer contain 'end_line' key");
                        Assert.IsTrue(obj.ContainsKey("has_more_results"), "Response should contain 'has_more_results' key");
                        Assert.IsTrue(obj.ContainsKey("success"), "Response should contain 'success' key");
                        var content = obj["content"] as JArray;
                        Assert.IsNotNull(content, "'content' should be an array of lines");
                        Assert.IsGreaterThan(0, content.Count, "Expected at least one line of content");
                        // Each returned line is a ["line_number","text"] pair of strings.
                        var firstEntry = content[0] as JArray;
                        Assert.IsNotNull(firstEntry, "First returned line should be a [line_number, text] pair");
                        Assert.HasCount(2, firstEntry, "A line pair should have two elements");
                        Assert.AreEqual("1", firstEntry[0].Value<string>(), "First returned line should have line number \"1\"");
                        var firstText = firstEntry[1]?.Value<string>();
                        Assert.IsFalse(string.IsNullOrEmpty(firstText), "First returned line should have non-empty text");
                        Assert.IsFalse(firstText.StartsWith("1: ", StringComparison.Ordinal), "line text should not contain the line-number prefix");
                    }
                }
                finally
                {
                    TryKill(vs);
                }
            }
        }

        [TestMethod]
        public async Task RunTool_GetSolutionOverview_ReturnsMetadataAsync()
        {
            using (var cts = new CancellationTokenSource(TimeSpan.FromMinutes(2)))
            {
                System.Diagnostics.Process vs = await VsLauncher.StartExperimentalInstanceAsync(cts.Token);
                try
                {
                    var solutionPath = GetSolutionPath();
                    var client = await IpcClient.ConnectAsync(PipeName, TimeSpan.FromMinutes(1), cts.Token);
                    using (client)
                    {
                        string response = await client.SendCommandAsync($"OpenSolution|{solutionPath}", cts.Token);
                        Assert.AreEqual("OK", response);

                        // Wait a bit for solution to fully load
                        await Task.Delay(2000, TestContext.CancellationToken);

                        response = await client.SendCommandAsync("RunTool|GetSolutionOverview", cts.Token);
                        Assert.IsFalse(string.IsNullOrEmpty(response), "Response should not be empty");
                        Assert.StartsWith("{", response, $"Response should be JSON, but got: {response}");

                        var obj = JObject.Parse(response);
                        Assert.IsTrue(obj.ContainsKey("name"), "Response should contain 'name' key");
                        Assert.IsTrue(obj.ContainsKey("total_projects"), "Response should contain 'total_projects' key");
                        Assert.IsTrue(obj.ContainsKey("total_files"), "Response should contain 'total_files' key");
                        Assert.IsGreaterThan(0, (int)obj["total_projects"], "Should have at least one project");
                        Assert.IsGreaterThan(0, (int)obj["total_files"], "Should have at least one file");

                        var projects = obj["projects"] as JArray;
                        Assert.IsNotNull(projects, "Response should contain 'projects' array");
                        Assert.IsGreaterThan(0, projects.Count, "Should list at least one project");
                        foreach (var project in projects)
                        {
                            string projectPath = (string)project["path"];
                            Assert.IsFalse(string.IsNullOrEmpty(projectPath), "Each project should have a 'path'");
                            Assert.IsFalse(Path.IsPathRooted(projectPath), "Project path should be relative to the solution folder: " + projectPath);
                        }
                    }
                }
                finally
                {
                    TryKill(vs);
                }
            }
        }

        [TestMethod]
        public async Task RunTool_FindFilesByName_ReturnsMatchesAsync()
        {
            using (var cts = new CancellationTokenSource(TimeSpan.FromMinutes(2)))
            {
                System.Diagnostics.Process vs = await VsLauncher.StartExperimentalInstanceAsync(cts.Token);
                try
                {
                    var solutionPath = GetSolutionPath();
                    var client = await IpcClient.ConnectAsync(PipeName, TimeSpan.FromMinutes(1), cts.Token);
                    using (client)
                    {
                        string response = await client.SendCommandAsync($"OpenSolution|{solutionPath}", cts.Token);
                        Assert.AreEqual("OK", response);

                        // Wait a bit for solution to fully load
                        await Task.Delay(2000, TestContext.CancellationToken);

                        // Search for a file that should exist in the solution
                        response = await client.SendCommandAsync("RunTool|FindFilesByName|Package|.cs", cts.Token);
                        Assert.IsFalse(string.IsNullOrEmpty(response), "Response should not be empty");
                        Assert.StartsWith("{", response, $"Response should be JSON object, but got: {response}");

                        var obj = JObject.Parse(response);
                        Assert.IsTrue(obj.ContainsKey("results"), "Response should contain 'results' key");
                        var results = obj["results"] as JArray;
                        Assert.IsNotNull(results, "'results' should be an array");
                        Assert.IsGreaterThan(0, results.Count, "Expected at least one file matching 'Package'");
                        Assert.IsNotNull(results[0]["file_path"], "Each result should have 'file_path' key");
                    }
                }
                finally
                {
                    TryKill(vs);
                }
            }
        }

        [TestMethod]
        public async Task RunTool_FindSymbolReferences_ReturnsMatchesAsync()
        {
            using (var cts = new CancellationTokenSource(TimeSpan.FromMinutes(2)))
            {
                System.Diagnostics.Process vs = await VsLauncher.StartExperimentalInstanceAsync(cts.Token);
                try
                {
                    var solutionPath = GetSolutionPath();
                    var client = await IpcClient.ConnectAsync(PipeName, TimeSpan.FromMinutes(1), cts.Token);
                    using (client)
                    {
                        string response = await client.SendCommandAsync($"OpenSolution|{solutionPath}", cts.Token);
                        Assert.AreEqual("OK", response);

                        await Task.Delay(2000, TestContext.CancellationToken);

                        response = await client.SendCommandAsync("RunTool|find_symbol_references|Dispose", cts.Token);
                        Assert.IsFalse(string.IsNullOrEmpty(response), "Response should not be empty");
                        Assert.StartsWith("{", response, $"Response should be JSON object, but got: {response}");

                        var obj = JObject.Parse(response);
                        Assert.IsTrue(obj.ContainsKey("symbol_name"), "Response should contain 'symbol_name' key");
                        Assert.IsTrue(obj.ContainsKey("total_references"), "Response should contain 'total_references' key");
                        Assert.IsTrue(obj.ContainsKey("results"), "Response should contain 'results' key");


                        Assert.AreEqual("Dispose", (string)obj["symbol_name"], "Symbol name should match");

                        var results = obj["results"] as JArray;
                        Assert.IsNotNull(results, "'results' should be an array");
                        Assert.IsGreaterThan(0, results.Count, "Expected at least one reference for 'Dispose'");
                        Assert.IsNotNull(results[0]["file_path"], "Each result should have 'file_path' key");
                        Assert.IsNotNull(results[0]["matches"], "Each result should have 'matches' key");
                    }
                }
                finally
                {
                    TryKill(vs);
                }
            }
        }

        [TestMethod]
        public async Task RunTool_ListDirectoryContents_ReturnsDirEntriesAsync()
        {
            using (var cts = new CancellationTokenSource(TimeSpan.FromMinutes(2)))
            {
                System.Diagnostics.Process vs = await VsLauncher.StartExperimentalInstanceAsync(cts.Token);
                try
                {
                    var solutionPath = GetSolutionPath();
                    var client = await IpcClient.ConnectAsync(PipeName, TimeSpan.FromMinutes(1), cts.Token);
                    using (client)
                    {
                        string response = await client.SendCommandAsync($"OpenSolution|{solutionPath}", cts.Token);
                        Assert.AreEqual("OK", response);

                        // Wait a bit for solution to fully load
                        await Task.Delay(2000, TestContext.CancellationToken);

                        // List the root directory of the solution
                        response = await client.SendCommandAsync("RunTool|ListDirectoryContents|.", cts.Token);
                        Assert.IsFalse(string.IsNullOrEmpty(response), "Response should not be empty");
                        Assert.StartsWith("{", response, $"Response should be JSON object, but got: {response}");

                        var obj = JObject.Parse(response);
                        Assert.IsTrue(obj.ContainsKey("directory"), "Response should contain 'directory' key");
                        Assert.IsTrue(obj.ContainsKey("entries"), "Response should contain 'entries' key");
                        Assert.IsTrue(obj.ContainsKey("has_more_results"), "Response should contain 'has_more_results' key");

                        var entries = obj["entries"] as JArray;
                        Assert.IsNotNull(entries, "'entries' should be an array");
                        Assert.IsGreaterThan(0, entries.Count, "Expected at least one entry in root directory");
                        Assert.IsNotNull(entries[0]["name"], "Each entry should have 'name' key");
                        Assert.IsNotNull(entries[0]["path"], "Each entry should have 'path' key");
                        Assert.IsNotNull(entries[0]["type"], "Each entry should have 'type' key");
                    }
                }
                finally
                {
                    TryKill(vs);
                }
            }
        }

        [TestMethod]
        public async Task OpenFolder_ToolsFollowTheOpenWorkspaceAsync()
        {
            string root = Path.Combine(Path.GetTempPath(), "lmlocal-e2e-folder-" + Guid.NewGuid().ToString("N"));
            string first = CreateFolderFixture(root, "First", "first_only.js");
            string second = CreateFolderFixture(root, "Second", "second_only.js");

            using (var cts = new CancellationTokenSource(TimeSpan.FromMinutes(6)))
            {
                System.Diagnostics.Process vs = await VsLauncher.StartExperimentalInstanceAsync(cts.Token);
                try
                {
                    var client = await IpcClient.ConnectAsync(PipeName, TimeSpan.FromMinutes(1), cts.Token);
                    using (client)
                    {
                        await OpenAndWaitAsync(client, "OpenFolder|" + first, "folder", first, cts.Token);
                        Assert.AreEqual(1, await CountFilesAsync(client, "first_only.js", cts.Token), "The file of the open folder should be found");

                        string search = await client.SendCommandAsync("RunTool|search_file_content|marker_First", cts.Token);
                        Assert.Contains("first_only.js", search, "Search should read the files of the open folder: " + search);

                        string symbol = await client.SendCommandAsync("RunTool|get_symbol_info|Anything", cts.Token);
                        Assert.Contains("open solution", symbol, "get_symbol_info should ask for a solution: " + symbol);

                        string build = await client.SendCommandAsync("RunTool|build_solution", cts.Token);
                        Assert.Contains("a CMake project (CMakeLists.txt) or a Python project can be built", build, "build_solution should name what it can build: " + build);

                        string tests = await client.SendCommandAsync("RunTool|run_tests|App.csproj", cts.Token);
                        Assert.Contains("Only Python tests can run in an open folder", tests, "run_tests should name its limit: " + tests);

                        await OpenAndWaitAsync(client, "OpenFolder|" + second, "folder", second, cts.Token);
                        Assert.AreEqual(0, await CountFilesAsync(client, "first_only.js", cts.Token), "Files of the previous folder should be gone");
                        Assert.AreEqual(1, await CountFilesAsync(client, "second_only.js", cts.Token));

                        string solutionPath = GetSolutionPath();
                        await OpenAndWaitAsync(client, "OpenSolution|" + solutionPath, "solution", solutionPath, cts.Token);

                        await OpenAndWaitAsync(client, "OpenFolder|" + first, "folder", first, cts.Token);
                        Assert.AreEqual(1, await CountFilesAsync(client, "first_only.js", cts.Token), "The folder should be used again after the solution");
                    }
                }
                finally
                {
                    TryKill(vs);
                    try { Directory.Delete(root, recursive: true); } catch { /* Best effort cleanup. */ }
                }
            }
        }

        private static string CreateFolderFixture(string root, string name, string fileName)
        {
            string folder = Path.Combine(root, name);
            Directory.CreateDirectory(Path.Combine(folder, "src"));
            File.WriteAllText(Path.Combine(folder, "src", fileName), "const marker_" + name + " = 1;\n");
            return folder;
        }

        /// <summary>Opens a folder or a solution and waits until the overview reports it.</summary>
        private static async Task OpenAndWaitAsync(IpcClient client, string command, string kind, string path, CancellationToken token)
        {
            Assert.AreEqual("OK", await client.SendCommandAsync(command, token));

            string response = null;
            for (int i = 0; i < 60; i++)
            {
                response = await client.SendCommandAsync("RunTool|get_workspace_overview", token);
                if (response != null && response.StartsWith("{"))
                {
                    var overview = JObject.Parse(response);
                    if ((string)overview["kind"] == kind && string.Equals((string)overview["path"], path, StringComparison.OrdinalIgnoreCase))
                        return;
                }

                await Task.Delay(1000, token);
            }

            Assert.Fail($"'{path}' was not reported as the open {kind}: {response}");
        }

        private static async Task<int> CountFilesAsync(IpcClient client, string fileName, CancellationToken token)
        {
            string response = await client.SendCommandAsync("RunTool|find_files|" + fileName, token);
            Assert.StartsWith("{", response, "Response should be JSON object, but got: " + response);
            return ((JArray)JObject.Parse(response)["results"]).Count;
        }

        private string GetSolutionPath()
        {
            var solutionPath = Path.GetFullPath(
                Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", "..", "..", "LMLocal.sln")
            );

            if (!System.IO.File.Exists(solutionPath))
                throw new InvalidOperationException($"Test solution not found at '{solutionPath}'");
            return solutionPath;
        }

        private static void TryKill(System.Diagnostics.Process process)
        {
            try
            {
                if (process?.HasExited == false)
                    process.Kill();

                process?.Dispose();
            }
            catch
            {
                // Best effort cleanup.
            }
        }

        public TestContext TestContext { get; set; }
    }
}
