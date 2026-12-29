using System;
using System.Collections.Generic;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Core.Models;

namespace LMLocal.Application.Chat
{
    /// <summary>Picks the last completed exchange of a chat for a new session: as it is, or merged into one user message and the final answer.</summary>
    internal static class LastExchangeCarryOver
    {
        private const int LookbackLimit = 800;

        /// <summary>Returns the last completed step of <paramref name="history"/> as it is; null when there is none. The caller holds the lock of the history, and the returned messages are the same objects.</summary>
        public static List<ChatMessage> TakeAsIs(List<ChatMessage> history)
        {
            if (history == null || !TryFindLastTextAnswerStep(history, LookbackLimit, out int start, out int end))
                return null;

            return history.GetRange(start, end - start + 1);
        }

        /// <summary>Returns the last completed step as one user message, its text plus the tool results of the step, and the final assistant message; null when there is none.</summary>
        public static List<ChatMessage> Consolidate(List<ChatMessage> history, IToolResultMarkdownFormatter formatter)
        {
            if (history == null || !TryFindLastTextAnswerStep(history, LookbackLimit, out int start, out int end))
                return null;

            var fragment = history.GetRange(start, end - start + 1);

            var userMessage = fragment[0];
            var finalAssistant = fragment[fragment.Count - 1];

            var toolCallFuncMap = new Dictionary<string, string>();
            var toolResults = new List<(string FunctionName, string Json)>();

            for (int i = 1; i < fragment.Count - 1; i++)
            {
                var msg = fragment[i];

                if (msg.Role == "assistant" && msg.ToolCalls != null)
                {
                    foreach (var call in msg.ToolCalls)
                    {
                        if (call != null && call.Id != null)
                            toolCallFuncMap[call.Id] = call.Name;
                    }
                }
                else if (msg.Role == "tool"
                         && msg.Content is string content
                         && !string.IsNullOrEmpty(content)
                         && msg.ToolCallId != null
                         && toolCallFuncMap.TryGetValue(msg.ToolCallId, out var funcName))
                {
                    toolResults.Add((funcName, content));
                }
            }

            var originalContent = ContentTextExtractor.ExtractTextContent(userMessage.Content);

            string formattedTools = toolResults.Count > 0 && formatter != null
                ? formatter.FormatToolResults(toolResults)
                : null;

            string consolidatedUserContent = string.IsNullOrEmpty(formattedTools)
                ? originalContent
                : originalContent + "\n\n---\n\n" + formattedTools;

            return new List<ChatMessage>
            {
                userMessage.CopyWith(consolidatedUserContent, null),
                finalAssistant
            };
        }

        /// <summary>Finds the last completed step in the trailing messages: the last answer that carries text and the user message it answers.</summary>
        private static bool TryFindLastTextAnswerStep(List<ChatMessage> history, int lookbackLimit, out int start, out int end)
        {
            start = -1;
            end = -1;

            int from = Math.Max(0, history.Count - lookbackLimit);
            for (int i = history.Count - 1; i >= from; i--)
            {
                var msg = history[i];

                if (end == -1 && msg.Role == "assistant" && HasText(msg))
                {
                    end = i;
                    continue;
                }

                if (msg.Role == "user" && end != -1)
                {
                    start = i;
                    break;
                }
            }

            return start != -1 && end != -1;
        }

        /// <summary>Returns true when the message carries visible text (plain string or text content parts).</summary>
        private static bool HasText(ChatMessage m) => !string.IsNullOrWhiteSpace(ContentTextExtractor.ExtractTextContent(m.Content));
    }
}
