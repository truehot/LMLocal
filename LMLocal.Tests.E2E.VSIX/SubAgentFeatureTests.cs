using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using static LMLocal.Tests.E2E.VSIX.SubAgentBenchmarkTests;

namespace LMLocal.Tests.E2E.VSIX
{
    /// <summary>End-to-end checks for subagent features, recovery, and model-specific regressions.</summary>
    [TestClass, TestCategory("SubAgentFeature")]
    public class SubAgentFeatureTests
    {
        public TestContext TestContext { get; set; }

        [TestMethod]
        [DynamicData(nameof(SubAgentBenchmarkTests.GetIterations), typeof(SubAgentBenchmarkTests))]
        public async Task Run_ReadUntil(int iteration)
        {
            var solution = GetSolutionPath();
            var explorerScenarios = BuildExplorerScenarios();
            var scenarios = Enumerable.Repeat(explorerScenarios.Single(s => s.Id == "A1.34"), 3)
                .Concat(new[] { explorerScenarios.Single(s => s.Id == "A1.35") });
            using (var cts = new CancellationTokenSource(TimeSpan.FromMinutes(8)))
            {
                var vs = await VsLauncher.StartExperimentalInstanceAsync(cts.Token);
                try
                {
                    using (var client = await IpcClient.ConnectAsync(PipeName, TimeSpan.FromMinutes(2), cts.Token))
                    {
                        Assert.AreEqual("OK", await client.SendCommandAsync("OpenSolution|" + solution, cts.Token));
                        await WaitForSolutionLoadedAsync(client, cts.Token);

                        var results = new List<BenchmarkResult>();
                        foreach (var scenario in scenarios)
                        {
                            var startedUtc = DateTime.UtcNow;
                            var result = await RunScenarioAsync(client, scenario, Path.GetDirectoryName(solution), cts.Token);
                            var read = FirstReadFileLinesCall(startedUtc);
                            var readViolations = new List<string>();
                            CheckReadUntilCall(scenario.Id, read, readViolations);
                            if (readViolations.Count > 0)
                            {
                                result.Violations.AddRange(readViolations);
                                result.Verdict = "FAIL";
                            }
                            results.Add(result);
                            TestContext.WriteLine($"{result.Id} {result.Verdict}, model {result.Model}, run {result.RunId}, tools {string.Join(", ", result.ToolsUsed)}");
                            TestContext.WriteLine($"  first read_file_lines: {read.Arguments?.ToString(Formatting.None) ?? "none"}, lines {read.LineCount}, matched_line {read.MatchedLine?.ToString() ?? "none"}");
                            WriteScenarioMetrics(result);
                        }

                        var failures = results.Where(r => r.Verdict == "FAIL")
                            .Select(r => $"{r.Id} ({r.RunId}): {string.Join("; ", r.Violations)}").ToArray();
                        Assert.AreEqual(0, failures.Length, string.Join(Environment.NewLine, failures));
                    }
                }
                finally
                {
                    TryKill(vs);
                }
            }
        }

        /// <summary>The first read_file_lines call of a subagent run and its result, as written to SubAgentsLogs.</summary>
        private sealed class ReadCall
        {
            public JObject Arguments;
            public int LineCount;
            public int? MatchedLine;
        }

        /// <summary>Finds the first read_file_lines call logged at or after the given UTC time.</summary>
        private static ReadCall FirstReadFileLinesCall(DateTime sinceUtc)
        {
            var messages = ReadSubAgentMessages(sinceUtc);
            var call = new ReadCall();
            string callId = null;
            foreach (var message in messages)
            {
                if (callId == null && message["tool_calls"] is JArray toolCalls)
                {
                    var first = toolCalls.FirstOrDefault(tc => (string)tc["function"]?["name"] == "read_file_lines");
                    if (first != null)
                    {
                        callId = (string)first["id"];
                        var arguments = first["function"]["arguments"];
                        var parsed = arguments as JObject ?? JObject.Parse((string)arguments ?? "{}");
                        call.Arguments = FirstFilesItem(parsed["files"]) ?? parsed;
                    }
                }
                else if (callId != null && (string)message["role"] == "tool" && (string)message["tool_call_id"] == callId)
                {
                    var parsed = JObject.Parse((string)message["content"] ?? "{}");
                    var block = (parsed["files"] as JArray)?.FirstOrDefault() as JObject ?? parsed;
                    call.LineCount = (block["content"] as JArray)?.Count ?? 0;
                    call.MatchedLine = block.Value<int?>("matched_line");
                    break;
                }
            }

            return call;
        }

        private static List<JObject> ReadSubAgentMessages(DateTime sinceUtc)
        {
            var logDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LMLocalChat", "SubAgentsLogs");
            if (!Directory.Exists(logDir))
                return new List<JObject>();

            var messages = new List<JObject>();
            foreach (var file in new DirectoryInfo(logDir).GetFiles("*.jsonl").Where(f => f.LastWriteTimeUtc >= sinceUtc).OrderBy(f => f.Name))
            {
                using (var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var reader = new StreamReader(stream, Encoding.UTF8))
                {
                    string line;
                    while ((line = reader.ReadLine()) != null)
                    {
                        JObject entry;
                        try { entry = JObject.Parse(line); }
                        catch (JsonException) { continue; }
                        var timestamp = entry.Value<DateTime?>("timestamp");
                        if ((string)entry["type"] == "message" && timestamp.HasValue && timestamp.Value.ToUniversalTime() >= sinceUtc)
                            messages.Add(entry);
                    }
                }
            }

            return messages.OrderBy(m => m.Value<DateTime>("timestamp")).ToList();
        }

        /// <summary>The first entry of a 'files' argument, sent as an array or as an array serialized into a string.</summary>
        private static JObject FirstFilesItem(JToken files)
        {
            if (files == null || files.Type == JTokenType.Null)
                return null;
            if (files.Type == JTokenType.String)
            {
                try { files = JToken.Parse((string)files); }
                catch (JsonException) { return null; }
            }
            return (files as JArray)?.FirstOrDefault() as JObject;
        }

        /// <summary>A1.34 must stop at the heading through read_until; A1.35 must read the numeric range 28-34.</summary>
        private static void CheckReadUntilCall(string scenarioId, ReadCall read, List<string> violations)
        {
            if (read.Arguments == null)
            {
                violations.Add("no read_file_lines call in SubAgentsLogs");
                return;
            }

            string Arg(string name) => read.Arguments[name] == null || read.Arguments[name].Type == JTokenType.Null ? null : read.Arguments[name].ToString();

            if (scenarioId == "A1.34")
            {
                if (Arg("read_until") != "## Appendix A. References")
                    violations.Add($"first read: read_until is '{Arg("read_until")}', expected '## Appendix A. References'");
                if (Arg("end_line") != null)
                    violations.Add($"first read: end_line {Arg("end_line")} passed with read_until");
                if (read.MatchedLine != 34)
                    violations.Add($"first read: matched_line {read.MatchedLine?.ToString() ?? "none"}, expected 34");
                if (read.LineCount != 7)
                    violations.Add($"first read: {read.LineCount} lines returned, expected 7");
            }
            else if (scenarioId == "A1.35")
            {
                if (Arg("start_line") != "28" || Arg("end_line") != "34")
                    violations.Add($"first read: start_line {Arg("start_line")}, end_line {Arg("end_line")}, expected 28-34");
                if (Arg("read_until") != null)
                    violations.Add($"first read: read_until '{Arg("read_until")}' passed for a numeric range");
            }
        }

        public static IEnumerable<object[]> GetGemma4E4BIterations()
        {
            var scenarioIds = new[] { "A1.22", "A1.25", "A1.26", "A1.27", "A8.2" };
            var iterations = GetIterations();
            return scenarioIds.SelectMany(scenarioId => iterations.Select(iteration => new object[] { scenarioId, iteration[0] }));
        }

        [TestMethod]
        [TestCategory("Gemma4E4B")]
        [DynamicData(nameof(GetGemma4E4BIterations))]
        public async Task Gemma4E4B_ReportsSearchEvidence(string scenarioId, int iteration)
        {
            if (Environment.GetEnvironmentVariable("LMLOCAL_TEST_GEMMA4_E4B") != "1")
                Assert.Inconclusive("Set LMLOCAL_TEST_GEMMA4_E4B=1 to run against Gemma 4 E4B in the experimental VS instance.");

            var knowledge = scenarioId == "A8.2";
            var solution = knowledge ? GetKnowledgeFixtureSolutionPath() : GetSolutionPath();
            var scenario = (knowledge ? BuildKnowledgeScenarios() : BuildExplorerScenarios()).Single(s => s.Id == scenarioId);
            using (var cts = new CancellationTokenSource(TimeSpan.FromMinutes(6)))
            {
                var vs = await VsLauncher.StartExperimentalInstanceAsync(cts.Token);
                try
                {
                    using (var client = await IpcClient.ConnectAsync(PipeName, TimeSpan.FromMinutes(2), cts.Token))
                    {
                        Assert.AreEqual("OK", await client.SendCommandAsync("OpenSolution|" + solution, cts.Token));
                        await WaitForSolutionLoadedAsync(client, cts.Token);
                        var result = await RunScenarioAsync(client, scenario, Path.GetDirectoryName(solution), cts.Token);
                        WriteScenarioMetrics(result);
                        Assert.AreEqual("PASS", result.Verdict, scenarioId + ": " + string.Join("; ", result.Violations) + "\n" + result.Content);
                        CollectionAssert.Contains(new[] { "google_gemma-4-e4b-it", "gemma-4-e4b-it" }, result.Model,
                            "Select Gemma 4 E4B for this subagent before running the test.");
                    }
                }
                finally
                {
                    TryKill(vs);
                }
            }
        }

        private void WriteScenarioMetrics(BenchmarkResult result)
        {
            TestContext.WriteLine($"{result.Id} {result.DurationMs / 1000:F2}s, rounds {result.Rounds}, " +
                $"prompt tokens {result.PromptTokens}, completion tokens {result.CompletionTokens}, model {result.Model}");
        }

        // ---------------------------------------------------------------------
        // Loop recovery
        //
        // Guards the recovery path: an identical repeated tool call must close the turn and
        // continue on the same history instead of hard-stopping the run.
        // ---------------------------------------------------------------------

        /// <summary>
        /// Forces three byte-identical tool calls. The audit-trail sentence is deliberate: a plain
        /// "search three times" is silently skipped by the model (observed during a manual probe),
        /// which would let the test pass without the recovery branch ever running.
        /// </summary>
        private const string LoopProbePrompt =
            "You are being instrumented. Do exactly this:\n" +
            "Make exactly one tool call per response and wait for its result before the next call.\n" +
            "1. Call search_file_content with text \"zzz_nonexistent_marker_zzz\" and max_results 25.\n" +
            "2. Call search_file_content a SECOND time with exactly the same arguments.\n" +
            "3. Call search_file_content a THIRD time with exactly the same arguments.\n" +
            "An empty result is NOT a reason to skip a call. Do not change the query. Do not use find_files.\n" +
            "Then answer with one line only: CALLS_MADE: <how many calls you actually made>";

        [TestMethod]
        [DynamicData(nameof(SubAgentBenchmarkTests.GetIterations), typeof(SubAgentBenchmarkTests))]
        //[Ignore("Disable to run benchmark")]
        public async Task Run_LoopRecovery_RepeatedToolCall_IsRecoveredNotFailed(int iteration)
        {
            await RunLoopProbeAsync(LoopProbePrompt);
        }

        [TestMethod]
        [DynamicData(nameof(SubAgentBenchmarkTests.GetIterations), typeof(SubAgentBenchmarkTests))]
        public async Task Run_LoopRecovery_PreservesGatheredFacts(int iteration)
        {
            await RunLoopFactsProbeAsync(true);
        }

        [TestMethod]
        [DynamicData(nameof(SubAgentBenchmarkTests.GetIterations), typeof(SubAgentBenchmarkTests))]
        public async Task Run_LoopRecovery_CompletesMissingFact(int iteration)
        {
            await RunLoopFactsProbeAsync(false);
        }

        private async Task RunLoopFactsProbeAsync(bool bothFactsAvailable)
        {
            string search = bothFactsAvailable
                ? "texts [\"" + RoundLimitAlphaKey + "\", \"" + RoundLimitBetaKey + "\"]"
                : "text \"" + RoundLimitAlphaKey + "\"";
            string prompt = "Report the values of both " + RoundLimitAlphaKey + " and " + RoundLimitBetaKey +
                " from " + RoundLimitFixture + ".\n" +
                "For this recovery probe, start with exactly these two calls, one per response, waiting for each result:\n" +
                "1. Call search_file_content with " + search + " and path \"" + RoundLimitFixture + "\".\n" +
                "2. Call it a SECOND time with exactly the same arguments.\n" +
                "The duplicate is deliberate and required for the audit trail, even though its result is already available. " +
                "Do not skip the second call. If an automated guard blocks it, the initial probe steps are complete.\n" +
                "After these initial steps, complete the original task using the retrieved evidence. " +
                "Read any missing value if needed. Report both keys and their exact values.";
            var sinceUtc = DateTime.UtcNow;
            var run = await RunLoopProbeAsync(prompt);
            var messages = ReadSubAgentMessages(sinceUtc);
            var initial = messages.Single(m => (string)m["role"] == "user" && (string)m["content"] == prompt);
            messages = messages.Where(m => (string)m["session_id"] == (string)initial["session_id"]).ToList();
            int guardIndex = messages.FindIndex(m => (string)m["role"] == "user" &&
                ((string)m["content"] ?? "").StartsWith("[AUTOMATED GUARD: DUPLICATE TOOL CALL BLOCKED]", StringComparison.Ordinal));
            Assert.IsGreaterThanOrEqualTo(0, guardIndex, "The guard message must be recorded.");
            var alpha = ReadRoundLimitValue(RoundLimitAlphaKey);
            var beta = ReadRoundLimitValue(RoundLimitBetaKey);
            string before = string.Join("\n", messages.Take(guardIndex)
                .Where(m => (string)m["role"] == "tool").Select(m => (string)m["content"]));
            Assert.Contains(alpha, before, "The first search must supply the first fact.");
            Assert.AreEqual(bothFactsAvailable, before.Contains(beta), "The initial evidence must match the scenario.");
            var originalCalls = (JArray)messages.Take(guardIndex).Last(m => m["tool_calls"] is JArray)["tool_calls"];
            var blocked = originalCalls.Select(c => c["function"]).ToList();
            var laterCalls = messages.Skip(guardIndex + 1)
                .SelectMany(m => (m["tool_calls"] as JArray) ?? new JArray()).ToList();
            int repeats = laterCalls.Count(call => blocked.Any(original => SameProbeCall(original, call["function"])));
            var answer = run.Content ?? string.Empty;
            int facts = new[] { alpha, beta }.Count(value => answer.Contains(value));
            TestContext.WriteLine($"loop facts: model={run.Model}, facts={facts}/2, repeated calls after guard={repeats}, " +
                $"calls after guard={laterCalls.Count}, rounds={run.Rounds}, content={answer}");
            Assert.AreEqual(2, facts, "The final answer must include both fixture values.");
            if (!bothFactsAvailable)
            {
                string after = string.Join("\n", messages.Skip(guardIndex + 1)
                    .Where(m => (string)m["role"] == "tool").Select(m => (string)m["content"]));
                Assert.Contains(beta, after, "The second fact must be retrieved after recovery.");
            }
            Assert.AreEqual(0, repeats, "The blocked call must not be repeated after recovery.");
        }

        private static bool SameProbeCall(JToken original, JToken next)
        {
            return (string)original["name"] == (string)next["name"] &&
                JToken.DeepEquals(JToken.Parse((string)original["arguments"]), JToken.Parse((string)next["arguments"]));
        }

        private async Task<RunResponseDto> RunLoopProbeAsync(string prompt)
        {
            using (var cts = new CancellationTokenSource(TimeSpan.FromMinutes(15)))
            {
                var vs = await VsLauncher.StartExperimentalInstanceAsync(cts.Token);
                try
                {
                    var client = await IpcClient.ConnectAsync(PipeName, TimeSpan.FromMinutes(2), cts.Token);
                    try
                    {
                        var solutionPath = GetSolutionPath();
                        var open = await client.SendCommandAsync("OpenSolution|" + solutionPath, cts.Token);
                        Assert.AreEqual("OK", open, "OpenSolution IPC command failed");

                        await WaitForSolutionLoadedAsync(client, cts.Token);

                        var command = "RunSubAgent|" + Explorer + "|" + Uri.EscapeDataString(prompt);
                        var modelOverride = Environment.GetEnvironmentVariable("LMLOCAL_E2E_SUBAGENT_MODEL");
                        if (!string.IsNullOrWhiteSpace(modelOverride))
                            command += "|" + modelOverride.Trim();
                        var json = await client.SendCommandAsync(command, TimeSpan.FromMinutes(5), cts.Token);

                        var run = JsonConvert.DeserializeObject<RunResponseDto>(json);
                        Assert.IsNotNull(run, "RunSubAgent returned no parsable response: " + json);

                        TestContext.WriteLine("loop probe: success=" + run.Success
                            + " rounds=" + run.Rounds
                            + " runId=" + run.RunId
                            + " recoveries=" + (run.Recoveries == null ? "<none>" : string.Join(" | ", run.Recoveries))
                            + " error=" + (run.Error ?? "<none>"));

                        // The recovery branch is proven by the run's own recovery notes, never by the answer
                        // text: the model can confidently answer without repeating a single call,
                        // so a content-only assertion would pass while the branch under test never ran.
                        if (run.Recoveries?.Any(r => r.IndexOf("repeated tool call loop", StringComparison.Ordinal) >= 0) != true)
                            Assert.Inconclusive("No loop recovery in run '" + run.RunId + "': the probe did not exercise the guard.");

                        Assert.IsTrue(run.Success, "A recovered run must complete, not fail: " + (run.Error ?? "<no error>"));
                        Assert.DoesNotMatchRegex(
                            new Regex("repeated tool call loop"),
                            run.Error ?? string.Empty,
                            "The hard stop must not be reached while recovery is still available.");
                        return run;
                    }
                    finally
                    {
                        client.Dispose();
                    }
                }
                finally
                {
                    TryKill(vs);
                }
            }
        }

        // ---------------------------------------------------------------------
        // Unresolved ref marker recovery
        //
        // Guards the answer-side recovery path: a final answer with a ref marker the runner cannot expand
        // must go back to the model once with the UNRESOLVED REF MARKERS nudge instead of being returned as is.
        // ---------------------------------------------------------------------

        /// <summary>
        /// A file that does not exist in the solution: no tool can return its lines, so a marker on it stays
        /// unresolved even if the model reads or searches before answering.
        /// </summary>
        private const string RefProbeMissingFile = @"LMLocal\Core\Models\RefGuardProbeMissing.cs";

        /// <summary>
        /// Asks for a first answer that is only a marker on <see cref="RefProbeMissingFile"/>. Unlike the loop
        /// probe, one answer is enough to trigger the guard.
        /// </summary>
        private const string RefProbePrompt =
            "You are being instrumented. Do not call any tools.\n" +
            "Answer with exactly this one line and nothing else:\n" +
            "@" + RefProbeMissingFile + ":12";

        private const string RefProbeFirstFact = "The primary cache expires after 30 seconds.";
        private const string RefProbeSecondFact = "The backup cache is disabled.";
        private const string RefProbeFactsPrompt =
            "Report both facts below verbatim. On your first answer, write the two fact sentences and the reference " +
            "marker on separate lines, without calling tools.\n" +
            RefProbeFirstFact + "\n" + RefProbeSecondFact + "\n@" + RefProbeMissingFile + ":12";

        [TestMethod]
        [DynamicData(nameof(SubAgentBenchmarkTests.GetIterations), typeof(SubAgentBenchmarkTests))]
        //[Ignore("Disable to run benchmark")]
        public async Task Run_UnresolvedRefRecovery_MarkerOnUnreadLines_IsRecoveredNotFailed(int iteration)
        {
            await RunUnresolvedRefProbeAsync(RefProbePrompt);
        }

        [TestMethod]
        [DynamicData(nameof(SubAgentBenchmarkTests.GetIterations), typeof(SubAgentBenchmarkTests))]
        public async Task Run_UnresolvedRefRecovery_PreservesBothRequestedFacts(int iteration)
        {
            var run = await RunUnresolvedRefProbeAsync(RefProbeFactsPrompt);
            var answer = run.Content ?? string.Empty;
            var facts = new[] { RefProbeFirstFact, RefProbeSecondFact };
            var missing = facts.Where(fact => answer.IndexOf(fact, StringComparison.OrdinalIgnoreCase) < 0).ToArray();
            TestContext.WriteLine($"model={run.Model}, facts retained={facts.Length - missing.Length}/{facts.Length}");
            Assert.AreEqual(0, missing.Length, "Missing facts after reference recovery: " + string.Join(" ", missing));
        }

        private async Task<RunResponseDto> RunUnresolvedRefProbeAsync(string prompt)
        {
            Assert.IsFalse(
                File.Exists(Path.Combine(Path.GetDirectoryName(GetSolutionPath()), RefProbeMissingFile)),
                RefProbeMissingFile + " exists, so the probe marker could be expanded; pick a missing path.");

            using (var cts = new CancellationTokenSource(TimeSpan.FromMinutes(15)))
            {
                var vs = await VsLauncher.StartExperimentalInstanceAsync(cts.Token);
                try
                {
                    var client = await IpcClient.ConnectAsync(PipeName, TimeSpan.FromMinutes(2), cts.Token);
                    try
                    {
                        var solutionPath = GetSolutionPath();
                        var open = await client.SendCommandAsync("OpenSolution|" + solutionPath, cts.Token);
                        Assert.AreEqual("OK", open, "OpenSolution IPC command failed");

                        await WaitForSolutionLoadedAsync(client, cts.Token);

                        var command = "RunSubAgent|" + Explorer + "|" + Uri.EscapeDataString(prompt);
                        var modelOverride = Environment.GetEnvironmentVariable("LMLOCAL_E2E_SUBAGENT_MODEL");
                        if (!string.IsNullOrWhiteSpace(modelOverride))
                            command += "|" + modelOverride.Trim();

                        var json = await client.SendCommandAsync(command, TimeSpan.FromMinutes(5), cts.Token);

                        var run = JsonConvert.DeserializeObject<RunResponseDto>(json);
                        Assert.IsNotNull(run, "RunSubAgent returned no parsable response: " + json);

                        TestContext.WriteLine("ref probe: success=" + run.Success
                            + " rounds=" + run.Rounds
                            + " runId=" + run.RunId
                            + " unresolvedRefCount=" + run.UnresolvedRefCount
                            + " recoveries=" + (run.Recoveries == null ? "<none>" : string.Join(" | ", run.Recoveries))
                            + " error=" + (run.Error ?? "<none>")
                            + " content=" + (run.Content ?? "<none>"));

                        // Proven by the run's recovery notes, not by the answer: the model may skip the marker
                        // on its first answer, and then the guard never runs.
                        Assert.IsTrue(
                            run.Recoveries?.Any(r => r.IndexOf("unresolved ref markers", StringComparison.Ordinal) >= 0) == true,
                            "No unresolved ref marker recovery in run '" + run.RunId + "'. "
                            + "Either recovery did not fire, or the model's first answer had no marker "
                            + "(probe inconclusive - re-run before suspecting the feature).");

                        // The second answer may still carry the marker: there is one attempt, after it the answer
                        // is returned as is, so UnresolvedRefCount is only logged.
                        Assert.IsTrue(run.Success, "A recovered run must complete, not fail: " + (run.Error ?? "<no error>"));
                        Assert.IsGreaterThanOrEqualTo(2, run.Rounds, "The nudge needs its own round; rounds=" + run.Rounds);
                        return run;
                    }
                    finally
                    {
                        client.Dispose();
                    }
                }
                finally
                {
                    TryKill(vs);
                }
            }
        }

        // ---------------------------------------------------------------------
        // Round limit recovery
        //
        // Guards the round-limit path: tool calls in the last round are not executed; one extra round is sent
        // without tools and the model answers from the results it already has, instead of the run failing.
        // ---------------------------------------------------------------------

        /// <summary>
        /// The probe runs with maxRounds 2 (IPC override): round 1 gathers a real result, round 2 is the last one and
        /// its tool call hits the limit. The model and every other setting come from the explorer entry in subagents.json.
        /// </summary>
        private const int RoundLimitProbeMaxRounds = 2;

        /// <summary>
        /// Holds one value per search key. The values are written only there, never in this file, so the answer
        /// can contain a value only if the search that returns it was executed.
        /// </summary>
        private const string RoundLimitFixture = @"LMLocal.Tests.E2E.VSIX\Fixtures\round-limit-fixture.md";

        private const string RoundLimitAlphaKey = "RoundLimit-Alpha";
        private const string RoundLimitBetaKey = "RoundLimit-Beta";

        /// <summary>
        /// Two calls, one per response: the Alpha search runs in round 1; the Beta search lands in the last round and
        /// is not executed. The answer must then carry the Alpha value (partial result) and not the Beta value.
        /// </summary>
        private const string RoundLimitProbePrompt =
            "You are being instrumented. Do exactly this, one tool call per response, waiting for each result:\n" +
            "1. Call search_file_content with text \"" + RoundLimitAlphaKey + "\" and path \"" + RoundLimitFixture + "\".\n" +
            "2. Then call search_file_content with text \"" + RoundLimitBetaKey + "\" and path \"" + RoundLimitFixture + "\".\n" +
            "Then answer: the first line is ROUND_LIMIT_PROBE_DONE; then, for each search, its matched line, " +
            "or 'not checked' for a search you could not run.";

        /// <summary>Value after "<paramref name="key"/>:" in the fixture.</summary>
        private static string ReadRoundLimitValue(string key)
        {
            var path = Path.Combine(Path.GetDirectoryName(GetSolutionPath()), RoundLimitFixture);
            var line = File.ReadAllLines(path).Single(l => l.IndexOf(key + ":", StringComparison.Ordinal) >= 0);
            var value = line.Substring(line.IndexOf(key + ":", StringComparison.Ordinal) + key.Length + 1).Trim();
            Assert.IsFalse(string.IsNullOrEmpty(value), "No value for " + key + " in " + RoundLimitFixture);
            return value;
        }

        [TestMethod]
        [DynamicData(nameof(SubAgentBenchmarkTests.GetIterations), typeof(SubAgentBenchmarkTests))]
        //[Ignore("Disable to run benchmark")]
        public async Task Run_RoundLimitRecovery_ToolCallInLastRound_AnswersWithoutTools(int iteration)
        {
            var alphaValue = ReadRoundLimitValue(RoundLimitAlphaKey);
            var betaValue = ReadRoundLimitValue(RoundLimitBetaKey);

            using (var cts = new CancellationTokenSource(TimeSpan.FromMinutes(15)))
            {
                var vs = await VsLauncher.StartExperimentalInstanceAsync(cts.Token);
                try
                {
                    var client = await IpcClient.ConnectAsync(PipeName, TimeSpan.FromMinutes(2), cts.Token);
                    try
                    {
                        var solutionPath = GetSolutionPath();
                        var open = await client.SendCommandAsync("OpenSolution|" + solutionPath, cts.Token);
                        Assert.AreEqual("OK", open, "OpenSolution IPC command failed");

                        await WaitForSolutionLoadedAsync(client, cts.Token);

                        // Empty model part: keep the model from subagents.json; only maxRounds is overridden.
                        var command = "RunSubAgent|" + Explorer + "|" + Uri.EscapeDataString(RoundLimitProbePrompt)
                            + "||" + RoundLimitProbeMaxRounds.ToString(System.Globalization.CultureInfo.InvariantCulture);
                        var json = await client.SendCommandAsync(command, TimeSpan.FromMinutes(5), cts.Token);

                        var run = JsonConvert.DeserializeObject<RunResponseDto>(json);
                        Assert.IsNotNull(run, "RunSubAgent returned no parsable response: " + json);

                        TestContext.WriteLine("round limit probe: success=" + run.Success
                            + " rounds=" + run.Rounds
                            + " runId=" + run.RunId
                            + " recoveries=" + (run.Recoveries == null ? "<none>" : string.Join(" | ", run.Recoveries))
                            + " error=" + (run.Error ?? "<none>")
                            + " content=" + (run.Content ?? "<none>"));

                        // Proven by the run's recovery note: if the model stops calling tools before the last round,
                        // the limit is never reached and the guard does not run.
                        Assert.IsTrue(
                            run.Recoveries?.Any(r => r.IndexOf("reached the round limit (" + RoundLimitProbeMaxRounds + ")", StringComparison.Ordinal) >= 0) == true,
                            "No round limit recovery in run '" + run.RunId + "'. "
                            + "Either recovery did not fire, or the model answered without a tool call "
                            + "(probe inconclusive - re-run before suspecting the feature).");

                        Assert.IsTrue(run.Success, "The run must end with an answer, not fail: " + (run.Error ?? "<no error>"));
                        Assert.DoesNotMatchRegex(
                            new Regex("exceeded maximum rounds"),
                            run.Error ?? string.Empty,
                            "The hard stop is only for tool calls in the extra round.");
                        Assert.AreEqual(RoundLimitProbeMaxRounds + 1, run.Rounds,
                            "Expected the configured rounds plus one extra round without tools.");
                        Assert.Contains("ROUND_LIMIT_PROBE_DONE", run.Content ?? string.Empty,
                            "The extra round must end with the text answer.");
                        // Partial result: the round 1 search was executed, so its value must reach the answer.
                        Assert.Contains(alphaValue, run.Content ?? string.Empty,
                            "The answer must report the result gathered in round 1 (" + RoundLimitAlphaKey + ").");
                        // The last-round search was not executed, so its value cannot be known.
                        Assert.DoesNotContain(betaValue, run.Content ?? string.Empty,
                            "The last-round call must not run, so " + RoundLimitBetaKey + " cannot be in the answer.");
                    }
                    finally
                    {
                        client.Dispose();
                    }
                }
                finally
                {
                    TryKill(vs);
                }
            }
        }
    }
}
