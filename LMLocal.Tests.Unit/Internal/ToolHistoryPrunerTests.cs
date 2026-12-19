using System.Collections.Generic;
using System.Linq;
using System.Threading;
using LMLocal.Application.Chat;
using LMLocal.Core.Models;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace LMLocal.Tests.Unit
{
    /// <summary>
    /// Covers the prune ladder: what is compressed, in which order, and that running it twice changes nothing.
    /// </summary>
    [TestFixture]
    public class ToolHistoryPrunerTests
    {
        /// <summary>
        /// Charge that never improves, so every eligible message is compressed and the result never fits.
        /// Used to observe the whole ladder in one pass.
        /// </summary>
        private static int FlatCost(ChatMessage message) => 1000;

        /// <summary>
        /// Rough text-only cost, so the budget really drops as bodies shrink.
        /// </summary>
        private static int TextCost(ChatMessage message)
        {
            int total = ((message.Content as string)?.Length ?? 0) / 4 + 1;

            if (message.ToolCalls != null)
            {
                foreach (var call in message.ToolCalls)
                    total += (call?.Arguments?.Length ?? 0) / 4;
            }

            return total;
        }

        private static string Body(int lines)
        {
            return string.Join("\n", Enumerable.Range(0, lines).Select(i => "line " + i));
        }

        private static ChatMessage ReadCall(int index, string filePath)
        {
            return new ChatMessage("assistant", null)
            {
                ToolCalls = new List<ChatToolCall>
                {
                    new ChatToolCall
                    {
                        Id = "c" + index,
                        Name = "read_file_lines",
                        Arguments = "{\"file_path\":\"" + filePath + "\"}"
                    }
                }
            };
        }

        private static ChatMessage WriteCall(int index, string filePath, int contentLines)
        {
            var arguments = new JObject
            {
                { "file_path", filePath },
                { "content", Body(contentLines) }
            };

            return new ChatMessage("assistant", null)
            {
                ToolCalls = new List<ChatToolCall>
                {
                    new ChatToolCall
                    {
                        Id = "w" + index,
                        Name = "create_file",
                        Arguments = arguments.ToString(Newtonsoft.Json.Formatting.None)
                    }
                }
            };
        }

        /// <summary>
        /// One prompt followed by <paramref name="rounds"/> tool rounds; the newest round is the last one.
        /// </summary>
        private static List<ChatMessage> History(int rounds, int bodyLines)
        {
            var messages = new List<ChatMessage> { new ChatMessage("user", "do the work") };

            for (int i = 1; i <= rounds; i++)
            {
                messages.Add(ReadCall(i, "src/A" + i + ".cs"));
                messages.Add(new ChatMessage("tool", Body(bodyLines), "c" + i));
            }

            return messages;
        }

        private static PruneOptions Options()
        {
            return new PruneOptions();
        }

        [Test]
        public void Prune_StageAMarker_ReportsOmittedLines()
        {
            // 62 lines with the default 20 + 20 kept means 22 were dropped, and the marker has to say so.
            var history = History(1, 62);
            var result = ToolHistoryPruner.Prune(history, Options(), FlatCost, 0);

            Assert.That((string)result.Messages[2].Content, Does.Contain(ToolHistoryPruner.Marker + ": 22 lines"));
        }

        [Test]
        public void Prune_AlreadyWithinBudget_ChangesNothing()
        {
            var history = History(4, 30);

            var result = ToolHistoryPruner.Prune(history, Options(), FlatCost, 10_000_000);

            Assert.That(result.Fits, Is.True);
            Assert.That(result.PrunedCount, Is.EqualTo(0));
            Assert.That(result.Messages.Count, Is.EqualTo(history.Count));
        }

        [Test]
        public void Prune_CompressesWriteArgumentsInEveryRound_IncludingTheNewest()
        {
            var messages = new List<ChatMessage>
            {
                new ChatMessage("user", "do the work"),
                WriteCall(1, "src/Old.cs", 50),
                new ChatMessage("tool", "{\"success\":true}", "w1"),
                WriteCall(2, "src/New.cs", 400),
                new ChatMessage("tool", "{\"success\":true}", "w2")
            };

            var result = ToolHistoryPruner.Prune(messages, Options(), FlatCost, 0);

            foreach (var assistant in result.Messages.Where(m => m.Role == "assistant"))
            {
                var call = assistant.ToolCalls.Single();
                var arguments = JObject.Parse(call.Arguments);

                Assert.That(arguments.Property("content"), Is.Null, "content must be removed: {0}", call.Arguments);
                Assert.That(arguments.Value<bool>(ToolHistoryPruner.PrunedKey), Is.True);
                Assert.That(arguments.Value<int>(ToolHistoryPruner.LinesKey), Is.GreaterThan(0));
                Assert.That(arguments.Value<string>("file_path"), Is.Not.Null, "file_path must survive");
                Assert.That(call.Id, Is.Not.Null);
            }
        }

        [Test]
        public void Prune_ShortWriteArguments_AreNotReplacedByALongerMarker()
        {
            var messages = new List<ChatMessage>
            {
                new ChatMessage("user", "do the work"),
                WriteCall(1, "a.cs", 1),
                new ChatMessage("tool", "{\"success\":true}", "w1")
            };

            var result = ToolHistoryPruner.Prune(messages, Options(), FlatCost, 0);

            Assert.That(result.Messages[1].ToolCalls.Single().Arguments, Is.EqualTo(messages[1].ToolCalls.Single().Arguments));
            Assert.That(result.PrunedCount, Is.EqualTo(0));
        }

        [Test]
        public void Prune_ReplaceFileLinesEdits_RemovesContentOfEveryItemAndKeepsLineNumbers()
        {
            var arguments = new JObject
            {
                { "file_path", "src/A.cs" },
                { "edits", new JArray
                    {
                        new JObject { { "start_line", 40 }, { "old_lines", Body(3) }, { "new_lines", Body(4) } },
                        new JObject { { "start_line", 10 }, { "old_lines", Body(2) }, { "new_lines", "" } }
                    }
                }
            };
            var messages = new List<ChatMessage>
            {
                new ChatMessage("user", "do the work"),
                new ChatMessage("assistant", null)
                {
                    ToolCalls = new List<ChatToolCall>
                    {
                        new ChatToolCall
                        {
                            Id = "e1",
                            Name = "replace_file_lines",
                            Arguments = arguments.ToString(Newtonsoft.Json.Formatting.None)
                        }
                    }
                },
                new ChatMessage("tool", "{\"success\":true}", "e1")
            };

            var result = ToolHistoryPruner.Prune(messages, Options(), FlatCost, 0);

            var call = result.Messages[1].ToolCalls.Single();
            var pruned = JObject.Parse(call.Arguments);
            var items = (JArray)pruned["edits"];

            Assert.That(items.Count, Is.EqualTo(2));
            foreach (JObject item in items.Cast<JObject>())
            {
                Assert.That(item.Property("old_lines"), Is.Null, call.Arguments);
                Assert.That(item.Property("new_lines"), Is.Null, call.Arguments);
            }
            Assert.That(items.Select(i => i.Value<int>("start_line")), Is.EqualTo(new[] { 40, 10 }));
            Assert.That(pruned.Value<string>("file_path"), Is.EqualTo("src/A.cs"));
            Assert.That(pruned.Value<bool>(ToolHistoryPruner.PrunedKey), Is.True);
            // 3 + 4 + 2 lines, plus the empty new_lines of the deletion (counted as in a single call).
            Assert.That(pruned.Value<int>(ToolHistoryPruner.LinesKey), Is.GreaterThanOrEqualTo(9));
        }

        [Test]
        public void Prune_NewestRoundGetsStageA_OlderRoundsReachStageB()
        {
            var history = History(4, 200);

            var result = ToolHistoryPruner.Prune(history, Options(), FlatCost, 0);

            var toolMessages = result.Messages.Where(m => m.Role == "tool").ToList();
            Assert.That(toolMessages.Count, Is.EqualTo(4));

            var newest = (string)toolMessages[3].Content;
            Assert.That(newest.StartsWith(ToolHistoryPruner.Marker + "\u27E7"), Is.False,
                "the newest round is never reduced to a one-line trace");
            Assert.That(newest.Contains(ToolHistoryPruner.Marker), Is.True, "the newest round still gets stage A");

            foreach (var older in toolMessages.Take(3))
            {
                var text = (string)older.Content;
                Assert.That(text.StartsWith(ToolHistoryPruner.Marker + "\u27E7"), Is.True,
                    "older rounds must reach the one-line trace");
                Assert.That(text, Does.Contain("read_file_lines"));
            }
        }

        [Test]
        public void Prune_PreservesMessageCountAndToolCallIds()
        {
            var history = History(4, 200);

            var result = ToolHistoryPruner.Prune(history, Options(), FlatCost, 0);

            Assert.That(result.Messages.Count, Is.EqualTo(history.Count));

            for (int i = 0; i < history.Count; i++)
            {
                Assert.That(result.Messages[i].Role, Is.EqualTo(history[i].Role));
                Assert.That(result.Messages[i].ToolCallId, Is.EqualTo(history[i].ToolCallId));

                var after = result.Messages[i].ToolCalls;
                var before = history[i].ToolCalls;
                if (before == null)
                {
                    Assert.That(after, Is.Null);
                    continue;
                }

                Assert.That(after.Select(c => c.Id), Is.EqualTo(before.Select(c => c.Id)));
            }
        }

        [Test]
        public void Prune_IsIdempotent()
        {
            var history = History(4, 200);

            var first = ToolHistoryPruner.Prune(history, Options(), FlatCost, 0);
            Assert.That(first.PrunedCount, Is.GreaterThan(0));

            var second = ToolHistoryPruner.Prune(first.Messages, Options(), FlatCost, 0);

            Assert.That(second.PrunedCount, Is.EqualTo(0), "already compressed content must not be compressed again");

            var firstTexts = first.Messages.Select(m => m.Content as string).ToList();
            var secondTexts = second.Messages.Select(m => m.Content as string).ToList();
            Assert.That(secondTexts, Is.EqualTo(firstTexts));
        }

        [Test]
        public void Prune_DoesNotMutateTheInputMessages()
        {
            var history = History(2, 200);
            var originalBody = (string)history[2].Content;
            var originalArguments = history[1].ToolCalls[0].Arguments;

            var result = ToolHistoryPruner.Prune(history, Options(), FlatCost, 0);

            Assert.That((string)history[2].Content, Is.EqualTo(originalBody));
            Assert.That(history[1].ToolCalls[0].Arguments, Is.EqualTo(originalArguments));
            Assert.That(result.Messages[2], Is.Not.SameAs(history[2]));
        }

        [Test]
        public void Prune_StopsAsSoonAsTheBudgetIsMet()
        {
            var history = History(4, 200);
            int before = history.Sum(TextCost);

            var result = ToolHistoryPruner.Prune(history, Options(), TextCost, before / 2);

            Assert.That(result.Fits, Is.True);
            Assert.That(result.Messages.Sum(TextCost), Is.LessThanOrEqualTo(before / 2), "the running total must match the real size of the result");
            Assert.That(result.PrunedCount, Is.GreaterThan(0));

            var everything = ToolHistoryPruner.Prune(history, Options(), FlatCost, 0);
            Assert.That(result.PrunedCount, Is.LessThan(everything.PrunedCount),
                "pruning must stop once the history fits instead of compressing everything");
        }

        [Test]
        public void Prune_EstimatesOnlyTheReplacedMessagesAgain()
        {
            var history = History(40, 200);
            int estimates = 0;

            var result = ToolHistoryPruner.Prune(history, Options(), message => { estimates++; return TextCost(message); }, 0);

            Assert.That(result.PrunedCount, Is.GreaterThan(0));
            Assert.That(estimates, Is.EqualTo(history.Count + result.PrunedCount),
                "estimating the whole history after every edit makes pruning quadratic");
        }

        [Test]
        public void Prune_ComparesTheConvertedSizeWithTheLimit()
        {
            var history = History(4, 200);
            int size = history.Sum(TextCost);

            Assert.That(ToolHistoryPruner.Prune(history, Options(), TextCost, size).PrunedCount, Is.EqualTo(0));
            Assert.That(ToolHistoryPruner.Prune(history, Options(), TextCost, size, tokens => tokens * 2).PrunedCount, Is.GreaterThan(0));
        }

        [Test]
        public void Prune_RebuiltAssistantMessage_PreservesModelId()
        {
            var write = WriteCall(1, "src/A.cs", 60);
            write.ModelId = "qwen-7b";

            var messages = new List<ChatMessage>
            {
                new ChatMessage("user", "do the work"),
                write,
                new ChatMessage("tool", "{\"success\":true}", "w1")
            };

            var result = ToolHistoryPruner.Prune(messages, Options(), FlatCost, 0);

            var assistant = result.Messages.Single(m => m.Role == "assistant");
            Assert.That(assistant.ModelId, Is.EqualTo("qwen-7b"),
                "pruning tool-call arguments must not drop the assistant message's model id");
        }

        [Test]
        public void Prune_RebuiltMessages_PreserveSolutionDir()
        {
            var messages = new List<ChatMessage>
            {
                new ChatMessage("user", "do the work"),
                ReadCall(1, "src/A.cs"),
                new ChatMessage("tool", Body(200), "c1"),
                WriteCall(2, "src/B.cs", 60),
                new ChatMessage("tool", "{\"success\":true}", "w2")
            };

            foreach (var message in messages)
                message.ModelId = "qwen3-coder";

            var result = ToolHistoryPruner.Prune(messages, Options(), FlatCost, 0);

            Assert.That(result.Messages[2], Is.Not.SameAs(messages[2]), "the tool result must have been rebuilt");
            Assert.That(result.Messages[3], Is.Not.SameAs(messages[3]), "the write call must have been rebuilt");
            Assert.That(result.Messages.Select(m => m.ModelId), Is.All.EqualTo("qwen3-coder"),
                "a rebuilt message keeps the fields the pruner does not change");
        }

        [Test]
        public void Prune_InsertFileLinesInserts_RemovesContentOfEveryItemAndKeepsPaths()
        {
            var arguments = new JObject
            {
                { "inserts", new JArray
                    {
                        new JObject { { "file_path", "src/A.cs" }, { "position", 40 }, { "new_lines", Body(3) } },
                        new JObject { { "file_path", "src/B.cs" }, { "position", 10 }, { "new_lines", Body(2) } }
                    }
                }
            };
            var messages = new List<ChatMessage>
            {
                new ChatMessage("user", "do the work"),
                new ChatMessage("assistant", null)
                {
                    ToolCalls = new List<ChatToolCall>
                    {
                        new ChatToolCall
                        {
                            Id = "i1",
                            Name = "insert_file_lines",
                            Arguments = arguments.ToString(Newtonsoft.Json.Formatting.None)
                        }
                    }
                },
                new ChatMessage("tool", "{\"success\":true}", "i1")
            };

            var result = ToolHistoryPruner.Prune(messages, Options(), FlatCost, 0);

            var pruned = JObject.Parse(result.Messages[1].ToolCalls.Single().Arguments);
            var items = (JArray)pruned["inserts"];

            Assert.That(items.Count, Is.EqualTo(2));
            foreach (JObject item in items.Cast<JObject>())
            {
                Assert.That(item.Property("new_lines"), Is.Null, pruned.ToString());
                Assert.That(item.Property("file_path"), Is.Not.Null);
                Assert.That(item.Property("position"), Is.Not.Null);
            }
            Assert.That(items.Select(i => i.Value<string>("file_path")), Is.EqualTo(new[] { "src/A.cs", "src/B.cs" }));
        }

        [Test]
        public void DescribeTrace_BulkWriteAllWritten_NamesTheFiles()
        {
            string body = "{\"success\":true,\"files\":[" +
                          "{\"file_path\":\"a.cs\",\"success\":true,\"status\":\"written\"}," +
                          "{\"file_path\":\"b.cs\",\"success\":true,\"status\":\"written\"}]}";

            string trace = ToolHistoryPruner.DescribeTrace("insert_file_lines", "{\"inserts\":[]}", body);

            Assert.That(trace, Does.EndWith("insert_file_lines → ok: written a.cs, b.cs"));
        }

        [Test]
        public void DescribeTrace_PartialBulkWrite_KeepsTheWrittenFiles()
        {
            string body = "{\"success\":false,\"partial_success\":true,\"error_message\":\"'b.cs': Writing failed: locked.\",\"files\":[" +
                          "{\"file_path\":\"a.cs\",\"success\":true,\"status\":\"written\"}," +
                          "{\"file_path\":\"b.cs\",\"success\":false,\"status\":\"failed\",\"error_message\":\"Writing failed: locked.\"}," +
                          "{\"file_path\":\"c.cs\",\"success\":false,\"status\":\"not_attempted\"}]}";

            string trace = ToolHistoryPruner.DescribeTrace("insert_file_lines", "{\"inserts\":[]}", body);

            Assert.That(trace, Does.EndWith(
                "→ PARTIAL: written a.cs; failed b.cs: Writing failed: locked.; not attempted c.cs"));
        }

        [Test]
        public void DescribeTrace_BulkWriteNothingWritten_StaysAFailure()
        {
            string body = "{\"success\":false,\"error_message\":\"inserts[1]: expected_line not found.\",\"files\":[" +
                          "{\"file_path\":\"a.cs\",\"success\":false,\"status\":\"not_attempted\"}]}";

            string trace = ToolHistoryPruner.DescribeTrace("insert_file_lines", "{\"inserts\":[]}", body);

            Assert.That(trace, Does.EndWith("→ FAILED: inserts[1]: expected_line not found."));
        }

        [Test]
        public void Prune_ShortResult_IsNotReplacedAndNotCounted()
        {
            var messages = new List<ChatMessage>
            {
                new ChatMessage("user", "do the work"),
                ReadCall(1, "src/A.cs"),
                new ChatMessage("tool", "{\"success\":true}", "c1")
            };

            var result = ToolHistoryPruner.Prune(messages, Options(), FlatCost, 0);

            Assert.That(result.Messages[2].Content, Is.EqualTo("{\"success\":true}"),
                "a trace longer than the result must not replace it");
            Assert.That(result.PrunedCount, Is.EqualTo(0));
        }

        [TestCase("{\"file_path\":\"src/A.cs\",\"start_line\":\"bad\"}", "{\"success\":\"maybe\",\"content\":[{\"type\":\"text\"}]}")]
        [TestCase("{\"path\":[\"src/A.cs\"]}", "{\"content\":[1,2,3],\"success\":true}")]
        [TestCase("{\"file_path\":\"src/A.cs\"}", "{\"files\":[{\"file_path\":[\"x\"],\"status\":\"written\"}]}")]
        public void DescribeTrace_UnexpectedFieldTypes_DoesNotThrow(string arguments, string body)
        {
            string trace = null;

            Assert.DoesNotThrow(() => trace = ToolHistoryPruner.DescribeTrace("read_file_lines", arguments, body));
            Assert.That(trace, Is.Not.Null);
        }

        [Test]
        public void Prune_UnexpectedFieldTypes_DoesNotThrow()
        {
            var messages = new List<ChatMessage>
            {
                new ChatMessage("user", "do the work"),
                new ChatMessage("assistant", null)
                {
                    ToolCalls = new List<ChatToolCall>
                    {
                        new ChatToolCall { Id = "c1", Name = "read_file_lines", Arguments = "{\"file_path\":\"src/A.cs\",\"start_line\":\"bad\"}" }
                    }
                },
                new ChatMessage("tool", Body(200), "c1"),
                new ChatMessage("assistant", null)
                {
                    ToolCalls = new List<ChatToolCall>
                    {
                        new ChatToolCall { Id = "c2", Name = "read_file_lines", Arguments = "{\"path\":[\"src/A.cs\"]}" }
                    }
                },
                new ChatMessage("tool", "{\"success\":\"maybe\",\"content\":[{\"type\":\"text\"}]}", "c2")
            };

            PruneResult result = null;

            Assert.DoesNotThrow(() => result = ToolHistoryPruner.Prune(messages, Options(), FlatCost, 0));
            Assert.That(result, Is.Not.Null);
        }
    }
}
