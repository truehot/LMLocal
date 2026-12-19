using System;
using System.Collections.Generic;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Core.Models;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace LMLocal.Infrastructure.LlmApi.Protocols.OpenAiResponses
{
    /// <summary>Parser of the OpenAI Responses API event stream: text, reasoning summary, function calls, the terminal response and the original items for the provider state.</summary>
    internal sealed class ResponsesSseParser : ISseParser
    {
        /// <summary>Blank line between the messages and between the reasoning parts of one answer.</summary>
        private const string PartSeparator = "\n\n";

        private readonly string _stateSource;
        private readonly SortedDictionary<int, JObject> _doneItems = new SortedDictionary<int, JObject>();
        private readonly HashSet<int> _unfinishedCalls = new HashSet<int>();
        private bool _hasToolCalls;
        private int? _textOutputIndex;
        private int? _reasoningOutputIndex;
        private int? _reasoningSummaryIndex;

        /// <summary>Creates a parser that stamps <paramref name="stateSource"/> into the provider state of a completed answer.</summary>
        public ResponsesSseParser(string stateSource)
        {
            _stateSource = stateSource;
        }

        /// <summary>True: a stream that ends without a terminal event is an error, not a finished answer.</summary>
        public bool RequiresCompletion => true;

        /// <summary>Extracts the chunks of one event line; lines of other event types, non-data lines and broken JSON give none.</summary>
        public List<StreamChunk> ExtractDeltas(string line)
        {
            var chunks = new List<StreamChunk>();

            if (!SseJson.TryRead(line, out JObject json))
                return chunks;

            string type = json["type"]?.ToString();

            switch (type)
            {
                case "response.output_text.delta":
                case "response.refusal.delta":
                    AddTextDelta(chunks, json);
                    break;
                case "response.reasoning_summary_text.delta":
                    AddReasoningDelta(chunks, json);
                    break;
                case "response.output_item.added":
                    AddOutputItemAdded(chunks, json);
                    break;
                case "response.function_call_arguments.delta":
                    AddArgumentsDelta(chunks, json);
                    break;
                case "response.output_item.done":
                    AddDoneItem(chunks, json);
                    break;
                case "response.completed":
                    AddTerminal(chunks, json, ResponsesResultMapper.CompletedStatus);
                    break;
                case "response.incomplete":
                    AddTerminal(chunks, json, ResponsesResultMapper.IncompleteStatus);
                    break;
                case "response.failed":
                    AddTerminal(chunks, json, ResponsesResultMapper.FailedStatus);
                    break;
                case "error":
                    AddError(chunks, json);
                    break;
            }

            return chunks;
        }

        /// <summary>Adds the answer text; a blank line separates the messages of one answer.</summary>
        private void AddTextDelta(List<StreamChunk> chunks, JObject json)
        {
            string delta = json["delta"]?.ToString();
            if (string.IsNullOrEmpty(delta))
                return;

            int? outputIndex = ReadIndex(json, "output_index");

            if (Differs(_textOutputIndex, outputIndex))
                chunks.Add(new TextStreamChunk(PartSeparator, ChunkKind.Content));

            _textOutputIndex = outputIndex ?? _textOutputIndex;

            chunks.Add(new TextStreamChunk(delta, ChunkKind.Content));
        }

        /// <summary>Adds the error of an "error" event, whose fields come either inside an "error" object or in the event itself.</summary>
        private static void AddError(List<StreamChunk> chunks, JObject json)
        {
            var nested = json["error"] as JObject;
            var error = nested ?? json;

            chunks.Add(new ErrorStreamChunk(
                error["message"]?.ToString(),
                nested?["type"]?.ToString(),
                error["code"]?.ToString()));
        }

        /// <summary>Adds the reasoning summary; a blank line separates its parts, whose index starts over in every reasoning item.</summary>
        private void AddReasoningDelta(List<StreamChunk> chunks, JObject json)
        {
            string delta = json["delta"]?.ToString();
            if (string.IsNullOrEmpty(delta))
                return;

            int? outputIndex = ReadIndex(json, "output_index");
            int? summaryIndex = ReadIndex(json, "summary_index");

            if (Differs(_reasoningOutputIndex, outputIndex) || Differs(_reasoningSummaryIndex, summaryIndex))
                chunks.Add(new TextStreamChunk(PartSeparator, ChunkKind.Reasoning));

            _reasoningOutputIndex = outputIndex ?? _reasoningOutputIndex;
            _reasoningSummaryIndex = summaryIndex ?? _reasoningSummaryIndex;

            chunks.Add(new TextStreamChunk(delta, ChunkKind.Reasoning));
        }

        private void AddOutputItemAdded(List<StreamChunk> chunks, JObject json)
        {
            var item = json["item"] as JObject;
            if (!IsFunctionCall(item))
                return;

            _hasToolCalls = true;

            int index = OutputIndex(json, 0);
            _unfinishedCalls.Add(index);

            string initialArguments = item["arguments"]?.ToString();

            chunks.Add(new ToolCallMetadataChunk(
                index,
                item["call_id"]?.ToString(),
                item["name"]?.ToString(),
                initialArguments: string.IsNullOrEmpty(initialArguments) ? null : initialArguments));
        }

        private static void AddArgumentsDelta(List<StreamChunk> chunks, JObject json)
        {
            string delta = json["delta"]?.ToString();
            if (!string.IsNullOrEmpty(delta))
                chunks.Add(new TextStreamChunk(delta, ChunkKind.ToolCallArguments, OutputIndex(json, 0)));
        }

        /// <summary>Keeps a finished item for the provider state; the arguments of a finished call replace the streamed ones, so the executed call is the saved one.</summary>
        private void AddDoneItem(List<StreamChunk> chunks, JObject json)
        {
            var item = json["item"] as JObject;
            if (item == null)
                return;

            int index = OutputIndex(json, _doneItems.Count);
            _doneItems[index] = (JObject)item.DeepClone();

            if (!IsFunctionCall(item))
                return;

            _hasToolCalls = true;
            _unfinishedCalls.Remove(index);

            chunks.Add(new ToolCallMetadataChunk(
                index,
                item["call_id"]?.ToString(),
                item["name"]?.ToString(),
                finalArguments: item["arguments"]?.ToString()));
        }

        /// <summary>Adds the end of the answer; <paramref name="status"/> comes from the event type, so the answer does not have to repeat it.</summary>
        private void AddTerminal(List<StreamChunk> chunks, JObject json, string status)
        {
            var response = json["response"] as JObject;
            var outcome = ResponsesResultMapper.Map(response, status, _hasToolCalls);

            if (outcome.IsError)
            {
                chunks.Add(new ErrorStreamChunk(outcome.ErrorMessage, outcome.ErrorType, outcome.ErrorCode));
                return;
            }

            if (status == ResponsesResultMapper.CompletedStatus && _unfinishedCalls.Count > 0)
            {
                chunks.Add(new ErrorStreamChunk("The response ended before a tool call was finished.", null, null));
                return;
            }

            chunks.Add(new CompletionStreamChunk(
                finishReason: outcome.FinishReason,
                totalTokens: outcome.Usage?.TotalTokens,
                promptTokens: outcome.Usage?.PromptTokens,
                completionTokens: outcome.Usage?.CompletionTokens,
                reasoningTokens: outcome.Usage?.ReasoningTokens,
                cachedTokens: outcome.Usage?.CachedTokens,
                providerState: status == ResponsesResultMapper.CompletedStatus ? BuildProviderState() : null));
        }

        /// <summary>The items the answer produced, in output order; null when the stream sent no finished item.</summary>
        private ProviderState BuildProviderState()
        {
            if (_doneItems.Count == 0)
                return null;

            var items = new JArray();
            foreach (var item in _doneItems.Values)
                items.Add(item);

            return new ProviderState(_stateSource, items.ToString(Formatting.None));
        }

        private static bool IsFunctionCall(JObject item)
        {
            return item != null && string.Equals(item["type"]?.ToString(), "function_call", StringComparison.Ordinal);
        }

        private static int OutputIndex(JObject json, int fallback)
        {
            return ReadIndex(json, "output_index") ?? fallback;
        }

        private static int? ReadIndex(JObject json, string name)
        {
            return json[name]?.Value<int?>();
        }

        private static bool Differs(int? previous, int? current)
        {
            return previous.HasValue && current.HasValue && previous.Value != current.Value;
        }
    }
}
