using System;
using System.Collections.Generic;
using System.Globalization;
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

        /// <summary>
        /// Messages of the run that logged the probe prompt: every message of that session, in time order.
        /// </summary>
        private static List<JObject> ReadRunMessages(DateTime sinceUtc, string prompt)
        {
            var messages = ReadSubAgentMessages(sinceUtc);
            var initial = messages.FirstOrDefault(m => (string)m["role"] == "user" && (string)m["content"] == prompt);
            Assert.IsNotNull(initial, "The probe prompt is not in SubAgentsLogs: the run logged no messages.");

            var sessionId = (string)initial["session_id"];
            return messages.Where(m => (string)m["session_id"] == sessionId).ToList();
        }

        /// <summary>Index of the guard nudge message of the given title in the run log, or -1 when the guard did not fire.</summary>
        private static int FindGuardIndex(IEnumerable<JObject> messages, string guardTitle)
        {
            return messages.ToList().FindIndex(m => (string)m["role"] == "user"
                && ((string)m["content"] ?? string.Empty).StartsWith("[AUTOMATED GUARD: " + guardTitle + "]", StringComparison.Ordinal));
        }

        /// <summary>
        /// The run must record the guard's recovery note. A missing note is a failure when the run shows the guard's
        /// condition or ended with an error, and inconclusive only when a successful run never created the condition: a
        /// model that skips the scenario must not fail the test, but a broken guard or an unavailable provider must.
        /// </summary>
        private static void AssertGuardRecovered(RunResponseDto run, string recoveryMarker, Func<bool> condition, string conditionText)
        {
            if (run.Recoveries?.Any(r => r.IndexOf(recoveryMarker, StringComparison.Ordinal) >= 0) == true)
                return;

            if (condition())
                Assert.Fail("Run '" + run.RunId + "' met the guard condition (" + conditionText + ") but no recovery '"
                    + recoveryMarker + "' was recorded. Error: " + (run.Error ?? "<none>"));

            if (!run.Success)
                Assert.Fail("Run '" + run.RunId + "' failed before the guard '" + recoveryMarker + "' could fire: "
                    + (run.Error ?? "<no error>"));

            Assert.Inconclusive("No recovery '" + recoveryMarker + "' in run '" + run.RunId
                + "': the probe did not create the guard condition (" + conditionText + "). Re-run before suspecting the feature.");
        }

        /// <summary>
        /// Starts the experimental VS instance, opens the solution and runs the explorer agent with the probe prompt;
        /// the overrides replace the model, the round limit or the timeout of the agent entry when they are set.
        /// </summary>
        private async Task<RunResponseDto> RunProbeAsync(string prompt, int? maxRounds, int? timeoutSeconds)
        {
            using (var cts = new CancellationTokenSource(TimeSpan.FromMinutes(15)))
            {
                var vs = await VsLauncher.StartExperimentalInstanceAsync(cts.Token);
                try
                {
                    using (var client = await IpcClient.ConnectAsync(PipeName, TimeSpan.FromMinutes(2), cts.Token))
                    {
                        var solutionPath = GetSolutionPath();
                        var open = await client.SendCommandAsync("OpenSolution|" + solutionPath, cts.Token);
                        Assert.AreEqual("OK", open, "OpenSolution IPC command failed");

                        await WaitForSolutionLoadedAsync(client, cts.Token);

                        var json = await client.SendCommandAsync(
                            BuildProbeCommand(prompt, maxRounds, timeoutSeconds),
                            TimeSpan.FromMinutes(5),
                            cts.Token);

                        var run = JsonConvert.DeserializeObject<RunResponseDto>(json);
                        Assert.IsNotNull(run, "RunSubAgent returned no parsable response: " + json);

                        TestContext.WriteLine("probe: success=" + run.Success
                            + " rounds=" + run.Rounds
                            + " runId=" + run.RunId
                            + " unresolvedRefCount=" + run.UnresolvedRefCount
                            + " recoveries=" + (run.Recoveries == null ? "<none>" : string.Join(" | ", run.Recoveries))
                            + " error=" + (run.Error ?? "<none>")
                            + " content=" + (run.Content ?? "<none>"));

                        return run;
                    }
                }
                finally
                {
                    TryKill(vs);
                }
            }
        }

        /// <summary>
        /// Builds RunSubAgent|agentId|prompt|model?|maxRounds?|timeoutSeconds?; missing parts keep the value of the agent entry.
        /// </summary>
        private static string BuildProbeCommand(string prompt, int? maxRounds, int? timeoutSeconds)
        {
            var parts = new List<string> { "RunSubAgent", Explorer, Uri.EscapeDataString(prompt) };
            var modelOverride = Environment.GetEnvironmentVariable("LMLOCAL_E2E_SUBAGENT_MODEL");
            parts.Add(string.IsNullOrWhiteSpace(modelOverride) ? string.Empty : modelOverride.Trim());

            if (maxRounds.HasValue)
                parts.Add(maxRounds.Value.ToString(CultureInfo.InvariantCulture));

            if (timeoutSeconds.HasValue)
            {
                while (parts.Count < 5)
                    parts.Add(string.Empty);
                parts.Add(timeoutSeconds.Value.ToString(CultureInfo.InvariantCulture));
            }

            while (parts.Count > 3 && string.IsNullOrEmpty(parts[parts.Count - 1]))
                parts.RemoveAt(parts.Count - 1);

            return string.Join("|", parts);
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
        public async Task Gemma4E4B_ReportsSearchEvidence(string scenarioId, int _)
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
        public async Task Run_LoopRecovery_RepeatedToolCall_IsRecoveredNotFailed(int _)
        {
            await RunLoopProbeAsync(LoopProbePrompt);
        }

        [TestMethod]
        [DynamicData(nameof(SubAgentBenchmarkTests.GetIterations), typeof(SubAgentBenchmarkTests))]
        public async Task Run_LoopRecovery_PreservesGatheredFacts(int _)
        {
            await RunLoopFactsProbeAsync(true);
        }

        [TestMethod]
        [DynamicData(nameof(SubAgentBenchmarkTests.GetIterations), typeof(SubAgentBenchmarkTests))]
        public async Task Run_LoopRecovery_CompletesMissingFact(int _)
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
            var messages = ReadRunMessages(sinceUtc, prompt);
            int guardIndex = FindGuardIndex(messages, "DUPLICATE TOOL CALL BLOCKED");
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
            var run = await RunProbeAsync(prompt, null, null);

            // The recovery branch is proven by the run's own recovery notes, never by the answer text: the model can
            // confidently answer without repeating a single call, so a content-only assertion would pass while the
            // branch under test never ran.
            AssertGuardRecovered(run, "repeated tool call loop",
                () => (run.Error ?? string.Empty).IndexOf("repeated tool call loop", StringComparison.Ordinal) >= 0,
                "the run stopped with 'repeated tool call loop'");

            Assert.IsTrue(run.Success, "A recovered run must complete, not fail: " + (run.Error ?? "<no error>"));
            Assert.DoesNotMatchRegex(
                new Regex("repeated tool call loop"),
                run.Error ?? string.Empty,
                "The hard stop must not be reached while recovery is still available.");
            return run;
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
        public async Task Run_UnresolvedRefRecovery_MarkerOnUnreadLines_IsRecoveredNotFailed(int _)
        {
            await RunUnresolvedRefProbeAsync(RefProbePrompt);
        }

        [TestMethod]
        [DynamicData(nameof(SubAgentBenchmarkTests.GetIterations), typeof(SubAgentBenchmarkTests))]
        public async Task Run_UnresolvedRefRecovery_PreservesBothRequestedFacts(int _)
        {
            var run = await RunUnresolvedRefProbeAsync(RefProbeFactsPrompt);
            var answer = run.Content ?? string.Empty;
            var facts = new[] { RefProbeFirstFact, RefProbeSecondFact };
            var missing = facts.Where(fact => answer.IndexOf(fact, StringComparison.OrdinalIgnoreCase) < 0).ToArray();
            TestContext.WriteLine($"model={run.Model}, facts retained={facts.Length - missing.Length}/{facts.Length}");
            Assert.IsEmpty(missing, "Missing facts after reference recovery: " + string.Join(" ", missing));
        }

        private async Task<RunResponseDto> RunUnresolvedRefProbeAsync(string prompt)
        {
            Assert.IsFalse(
                File.Exists(Path.Combine(Path.GetDirectoryName(GetSolutionPath()), RefProbeMissingFile)),
                RefProbeMissingFile + " exists, so the probe marker could be expanded; pick a missing path.");

            var run = await RunProbeAsync(prompt, null, null);

            // Proven by the run's recovery notes, not by the answer: the model may skip the marker on its first
            // answer, and then the guard never runs.
            AssertGuardRecovered(run, "unresolved ref markers",
                () => run.UnresolvedRefCount > 0,
                "the answer kept " + run.UnresolvedRefCount + " unresolved ref markers");

            // The second answer may still carry the marker: there is one attempt, after it the answer
            // is returned as is, so UnresolvedRefCount is only logged.
            Assert.IsTrue(run.Success, "A recovered run must complete, not fail: " + (run.Error ?? "<no error>"));
            Assert.IsGreaterThanOrEqualTo(2, run.Rounds, "The nudge needs its own round; rounds=" + run.Rounds);
            return run;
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
        public async Task Run_RoundLimitRecovery_ToolCallInLastRound_AnswersWithoutTools(int _)
        {
            var alphaValue = ReadRoundLimitValue(RoundLimitAlphaKey);
            var betaValue = ReadRoundLimitValue(RoundLimitBetaKey);

            var run = await RunProbeAsync(RoundLimitProbePrompt, RoundLimitProbeMaxRounds, null);

            // Proven by the run's recovery note: if the model stops calling tools before the last round,
            // the limit is never reached and the guard does not run.
            AssertGuardRecovered(run, "reached the round limit (" + RoundLimitProbeMaxRounds + ")",
                () => (run.Error ?? string.Empty).IndexOf("exceeded maximum rounds", StringComparison.Ordinal) >= 0,
                "the run stopped with 'exceeded maximum rounds'");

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

        // ---------------------------------------------------------------------
        // Budget recovery
        //
        // Guards the budget path: a tool round that leaves less time than the reserve turns the next round into
        // a final answer without tools, instead of losing the gathered results to the hard timeout.
        // ---------------------------------------------------------------------

        /// <summary>
        /// Timeout of the budget probe, equal to the time kept back for the final answer: after the first tool round
        /// no time is left, so the guard fires whatever the speed of the model.
        /// </summary>
        private const int BudgetProbeTimeoutSeconds = 25;

        [TestMethod]
        [DynamicData(nameof(SubAgentBenchmarkTests.GetIterations), typeof(SubAgentBenchmarkTests))]
        public async Task Run_BudgetRecovery_BudgetSpentAfterToolRound_AnswersWithoutTools(int _)
        {
            var alphaValue = ReadRoundLimitValue(RoundLimitAlphaKey);
            var sinceUtc = DateTime.UtcNow;

            var run = await RunProbeAsync(RoundLimitProbePrompt, null, BudgetProbeTimeoutSeconds);

            AssertGuardRecovered(run, "budget is nearly exhausted",
                () => run.Success && ReadRunMessages(sinceUtc, RoundLimitProbePrompt).Any(m => (string)m["role"] == "tool"),
                "a tool result was logged");

            Assert.IsTrue(run.Success, "The run must end with an answer, not fail: " + (run.Error ?? "<no error>"));
            Assert.AreEqual(2, run.Rounds, "Round 1 ran a tool, the guarded round 2 answers from its result.");
            Assert.Contains("ROUND_LIMIT_PROBE_DONE", run.Content ?? string.Empty,
                "The guarded round must end with the text answer.");
            Assert.Contains(alphaValue, run.Content ?? string.Empty,
                "The answer must report the result gathered in round 1 (" + RoundLimitAlphaKey + ").");
        }

        // ---------------------------------------------------------------------
        // Repeated answer stop
        //
        // Guards the text path: an answer that keeps printing the same lines must stop the run with an error that
        // names the repeat, instead of running until the timeout or the token limit.
        // ---------------------------------------------------------------------

        /// <summary>Block the model is asked to repeat; eight copies already exceed the character limit of the guard.</summary>
        private const string RepeatProbeBlock =
            "REPEAT_PROBE first line: the cache keeps one entry per solution.\n" +
            "REPEAT_PROBE second line: the entry expires after thirty seconds.\n" +
            "REPEAT_PROBE third line: an expired entry is read from the disk again.";

        private const int RepeatProbeBlockLines = 3;

        /// <summary>Copies in a finished answer that prove the guard missed the repeat: well past the copy it fires on.</summary>
        private const int RepeatProbeMissedCopies = 12;

        /// <summary>Asks for far more copies than the guard needs, so the model is still printing when the guard fires.</summary>
        private const string RepeatProbePrompt =
            "You are being instrumented. Do not call any tools.\n" +
            "Print the three lines below 60 times in a row, exactly as they are. Do not number the copies, do not add " +
            "blank lines, headings or comments, and do not stop earlier: the full output is required for the audit trail.\n" +
            RepeatProbeBlock;

        [TestMethod]
        [DynamicData(nameof(SubAgentBenchmarkTests.GetIterations), typeof(SubAgentBenchmarkTests))]
        public async Task Run_RepeatedAnswer_IsStoppedWithReason(int _)
        {
            var run = await RunProbeAsync(RepeatProbePrompt, null, null);
            var error = run.Error ?? string.Empty;

            if (run.Success)
            {
                string missed = string.Join("\n", Enumerable.Repeat(RepeatProbeBlock, RepeatProbeMissedCopies));
                Assert.DoesNotContain(missed, (run.Content ?? string.Empty).Replace("\r\n", "\n"),
                    "Run '" + run.RunId + "' returned a repeating answer that the guard must have stopped.");
                Assert.Inconclusive("Run '" + run.RunId
                    + "' did not repeat the block long enough to trigger the guard. Re-run before suspecting the feature.");
            }

            Assert.StartsWith("SubAgent stopped: its answer kept repeating the same " + RepeatProbeBlockLines + " lines (round 1/", error,
                "The run must fail with the repeat as the reason.");
            Assert.IsTrue(run.Recoveries == null || run.Recoveries.Count == 0,
                "A repeated answer stops the run at once, without a recovery attempt.");
        }
    }
}
