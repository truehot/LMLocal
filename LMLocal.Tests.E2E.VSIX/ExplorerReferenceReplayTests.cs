using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace LMLocal.Tests.E2E.VSIX
{
    [TestClass]
    public class ExplorerReferenceReplayTests
    {
        public TestContext TestContext { get; set; }

        [TestMethod, TestCategory("Gemma4E4B")]
        public void A129_CompareRecordedAndCurrentExplorerPrompts()
        {
            if (Environment.GetEnvironmentVariable("LMLOCAL_TEST_GEMMA4_E4B") != "1")
                Assert.Inconclusive("Set LMLOCAL_TEST_GEMMA4_E4B=1 to replay against local LM Studio.");

            var root = Path.GetDirectoryName(SubAgentBenchmarkTests.GetSolutionPath());
            // Final request of the failed 2026-12-01 23:47 run, ending after both tool pages.
            var request = JObject.Parse(File.ReadAllText(Path.Combine(root, "LMLocal.Tests.E2E.VSIX", "Fixtures", "Replay", "a1-29.json")));
            var messages = (JArray)request["messages"];
            var baseline = (string)messages[0]["content"];
            var config = JObject.Parse(File.ReadAllText(Path.Combine(root, "LMLocal", "Resources", "json", "subagents.json")));
            var current = (string)config["agents"].Single(a => (string)a["id"] == "code_explorer_subagent")["system"];
            var pages = messages.Where(m => (string)m["role"] == "tool").Select(m => JObject.Parse((string)m["content"])).ToList();
            var expected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var group in pages.SelectMany(p => p["references"]))
                foreach (var line in group["lines"])
                    expected.Add(Location((string)group["file_path"], (int)line));

            var definition = pages.First()["definitions"].Single();
            var declaration = Location((string)definition["file_path"], (int)definition["line"]);
            int total = (int)pages.Last()["total_references"];
            Assert.AreEqual(2, pages.Count);
            Assert.IsFalse((bool)pages.Last()["has_more_results"]);
            Assert.AreEqual(96, expected.Count, "Recorded distinct path:line pairs; total_references counts occurrences.");

            var failures = new List<string>();
            for (int pair = 1; pair <= 3; pair++)
            {
                foreach (var variant in pair % 2 == 1 ? new[] { "baseline", "current" } : new[] { "current", "baseline" })
                {
                    messages[0]["content"] = variant == "baseline" ? baseline : current;
                    var answer = Replay(request);
                    var cited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    var lines = answer.Replace("\r", "").Trim().Split('\n');
                    var header = lines[0].Replace('/', '\\');
                    bool hasDeclaration = Regex.IsMatch(header, Regex.Escape(declaration) + @"(?!\d)", RegexOptions.IgnoreCase);
                    bool hasTotal = Regex.IsMatch(header, @"\b" + total + @"\b");
                    var invalid = new List<string>();
                    foreach (var line in lines.Where(l => l.TrimStart().StartsWith("@", StringComparison.Ordinal)))
                    {
                        var match = Regex.Match(line.Trim(), @"^@(?<path>[^@:\r\n]+):(?<lines>\d+(?:,\d+)*)$");
                        if (!match.Success)
                        {
                            invalid.Add(line);
                            continue;
                        }
                        foreach (var number in match.Groups["lines"].Value.Split(','))
                            cited.Add(Location(match.Groups["path"].Value, int.Parse(number)));
                    }

                    var missing = expected.Except(cited, expected.Comparer).ToList();
                    var extra = cited.Except(expected, expected.Comparer).ToList();
                    string score = $"{variant} {pair}: declaration={hasDeclaration}, total={hasTotal}, "
                        + $"missing={missing.Count}, extra={extra.Count}, malformed={invalid.Count}";
                    TestContext.WriteLine(score + "\n" + lines[0] + "\n" + string.Join("\n", missing.Concat(extra).Concat(invalid)));
                    if (variant == "current" && (!hasDeclaration || !hasTotal || missing.Count + extra.Count + invalid.Count > 0))
                        failures.Add(score);
                }
            }
            Assert.AreEqual(0, failures.Count, string.Join("\n", failures));
        }

        private static string Location(string path, int line) => path.Replace('/', '\\') + ":" + line;

        private static string Replay(JObject body)
        {
            var request = WebRequest.CreateHttp("http://127.0.0.1:1234/v1/chat/completions");
            request.Proxy = null;
            request.Method = "POST";
            request.ContentType = "application/json";
            request.Timeout = 120000;
            request.ReadWriteTimeout = 120000;
            using (var stream = request.GetRequestStream())
            {
                var bytes = Encoding.UTF8.GetBytes(body.ToString(Formatting.None));
                stream.Write(bytes, 0, bytes.Length);
            }
            using (var response = request.GetResponse())
            using (var reader = new StreamReader(response.GetResponseStream()))
            {
                var text = new StringBuilder();
                string line;
                string finish = null;
                while ((line = reader.ReadLine()) != null)
                {
                    if (!line.StartsWith("data: ", StringComparison.Ordinal)) continue;
                    if (line == "data: [DONE]") break;
                    var chunk = JObject.Parse(line.Substring(6));
                    Assert.AreEqual((string)body["model"], (string)chunk["model"], "Unexpected replay model");
                    var choice = chunk["choices"].FirstOrDefault();
                    if (choice == null) continue;
                    text.Append((string)choice["delta"]["content"]);
                    finish = (string)choice["finish_reason"] ?? finish;
                }
                Assert.AreEqual("stop", finish, "Expected the final answer after both tool pages");
                return text.ToString();
            }
        }
    }
}
