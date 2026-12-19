using System;
using System.Collections.Generic;
using System.Text;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Core.Common;
using LMLocal.Core.Models;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace LMLocal.Infrastructure.LlmApi.Protocols.AnthropicMessages
{
    /// <summary>Parser of the Anthropic Messages API event stream: text, thinking, tool calls, the terminal message_stop and the original content blocks for the provider state.</summary>
    internal sealed class MessagesSseParser : ISseParser
    {
        /// <summary>Blank line between different text blocks and between different thinking blocks of one answer.</summary>
        private const string PartSeparator = "\n\n";

        private const string TextType = "text";
        private const string ThinkingType = "thinking";
        private const string ToolUseType = "tool_use";

        private readonly string _stateSource;
        private readonly SortedDictionary<int, JObject> _blocks = new SortedDictionary<int, JObject>();
        private readonly Dictionary<int, StringBuilder> _streamed = new Dictionary<int, StringBuilder>();
        private readonly HashSet<int> _unfinishedToolUse = new HashSet<int>();
        private readonly JObject _usage = new JObject();
        private int? _lastTextDeltaIndex;
        private int? _lastThinkingDeltaIndex;
        private bool _finished;
        private string _stopReason;
        private JObject _stopDetails;

        /// <summary>Creates a parser that stamps <paramref name="stateSource"/> into the provider state of a completed answer.</summary>
        public MessagesSseParser(string stateSource)
        {
            _stateSource = stateSource;
        }

        /// <summary>True: a stream that ends without message_stop is an error, not a finished answer.</summary>
        public bool RequiresCompletion => true;

        /// <summary>Extracts the chunks of one event line; lines of other events, non-data lines and broken JSON give none.</summary>
        public List<StreamChunk> ExtractDeltas(string line)
        {
            var chunks = new List<StreamChunk>();

            if (!SseJson.TryRead(line, out JObject json))
                return chunks;

            string type = json["type"]?.ToString();

            switch (type)
            {
                case "message_start":
                    MergeUsage(json["message"]?["usage"] as JObject);
                    break;
                case "content_block_start":
                    AddBlockStart(chunks, json);
                    break;
                case "content_block_delta":
                    AddBlockDelta(chunks, json);
                    break;
                case "content_block_stop":
                    AddBlockStop(chunks, json);
                    break;
                case "message_delta":
                    AddMessageDelta(json);
                    break;
                case "message_stop":
                    AddTerminal(chunks);
                    break;
                case "error":
                    AddError(chunks, json);
                    break;
            }

            return chunks;
        }

        private void AddBlockStart(List<StreamChunk> chunks, JObject json)
        {
            int index = BlockIndex(json, _blocks.Count);
            var block = (json["content_block"] as JObject)?.DeepClone() as JObject ?? new JObject();
            _blocks[index] = block;

            if (!string.Equals(block["type"]?.ToString(), ToolUseType, StringComparison.Ordinal))
                return;

            _unfinishedToolUse.Add(index);

            chunks.Add(new ToolCallMetadataChunk(index, block["id"]?.ToString(), block["name"]?.ToString()));
        }

        private void AddBlockDelta(List<StreamChunk> chunks, JObject json)
        {
            var delta = json["delta"] as JObject;
            int index = BlockIndex(json, 0);

            switch (delta?["type"]?.ToString())
            {
                case "text_delta":
                    AddTextDelta(chunks, delta, index);
                    break;
                case "thinking_delta":
                    AddThinkingDelta(chunks, delta, index);
                    break;
                case "signature_delta":
                    AddSignatureDelta(delta, index);
                    break;
                case "input_json_delta":
                    AddInputJsonDelta(chunks, delta, index);
                    break;
            }
        }

        private void AddTextDelta(List<StreamChunk> chunks, JObject delta, int index)
        {
            string text = delta["text"]?.ToString();
            if (string.IsNullOrEmpty(text))
                return;

            if (_lastTextDeltaIndex.HasValue && _lastTextDeltaIndex.Value != index)
                chunks.Add(new TextStreamChunk(PartSeparator, ChunkKind.Content));

            _lastTextDeltaIndex = index;
            AppendStreamed(index, TextType, text);

            chunks.Add(new TextStreamChunk(text, ChunkKind.Content));
        }

        private void AddThinkingDelta(List<StreamChunk> chunks, JObject delta, int index)
        {
            string thinking = delta["thinking"]?.ToString();
            if (string.IsNullOrEmpty(thinking))
                return;

            if (_lastThinkingDeltaIndex.HasValue && _lastThinkingDeltaIndex.Value != index)
                chunks.Add(new TextStreamChunk(PartSeparator, ChunkKind.Reasoning));

            _lastThinkingDeltaIndex = index;
            AppendStreamed(index, ThinkingType, thinking);

            chunks.Add(new TextStreamChunk(thinking, ChunkKind.Reasoning));
        }

        private void AddSignatureDelta(JObject delta, int index)
        {
            string signature = delta["signature"]?.ToString();
            if (string.IsNullOrEmpty(signature))
                return;

            var block = EnsureBlock(index, ThinkingType);
            block["signature"] = (block["signature"]?.ToString() ?? string.Empty) + signature;
        }

        private void AddInputJsonDelta(List<StreamChunk> chunks, JObject delta, int index)
        {
            string partialJson = delta["partial_json"]?.ToString();
            if (string.IsNullOrEmpty(partialJson))
                return;

            AppendStreamed(index, ToolUseType, partialJson);

            chunks.Add(new TextStreamChunk(partialJson, ChunkKind.ToolCallArguments, index));
        }

        private void AddBlockStop(List<StreamChunk> chunks, JObject json)
        {
            int index = BlockIndex(json, 0);
            if (!_unfinishedToolUse.Remove(index))
                return;

            string streamed = ReadStreamed(index);
            string finalArguments = string.IsNullOrWhiteSpace(streamed) ? "{}" : streamed;

            var block = _blocks[index];
            block["input"] = ParseInputObject(finalArguments);

            chunks.Add(new ToolCallMetadataChunk(
                index,
                block["id"]?.ToString(),
                block["name"]?.ToString(),
                finalArguments: finalArguments));
        }

        private void AddMessageDelta(JObject json)
        {
            var delta = json["delta"] as JObject;

            string stopReason = delta?["stop_reason"]?.ToString();
            if (!string.IsNullOrWhiteSpace(stopReason))
                _stopReason = stopReason;

            var stopDetails = json["stop_details"] as JObject ?? delta?["stop_details"] as JObject;
            if (stopDetails != null)
                _stopDetails = stopDetails;

            MergeUsage(json["usage"] as JObject);
        }

        /// <summary>Adds the end of the answer: one completion with the stop reason, the usage and the saved blocks.</summary>
        private void AddTerminal(List<StreamChunk> chunks)
        {
            if (_finished)
                return;

            _finished = true;

            var outcome = MessagesResultMapper.Map(_stopReason, _stopDetails, _usage);

            if (outcome.IsError)
            {
                chunks.Add(new ErrorStreamChunk(outcome.ErrorMessage, outcome.ErrorType, outcome.ErrorCode));
                return;
            }

            bool successfulStop = string.Equals(outcome.FinishReason, "tool_calls", StringComparison.Ordinal)
                || string.Equals(outcome.FinishReason, "stop", StringComparison.Ordinal);

            if (successfulStop && _unfinishedToolUse.Count > 0)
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
                providerState: BuildProviderState()));
        }

        /// <summary>All blocks of the answer in index order, including redacted_thinking and thinking with empty text; null when the stream sent no block.</summary>
        private ProviderState BuildProviderState()
        {
            if (_blocks.Count == 0)
                return null;

            var items = new JArray();
            foreach (var pair in _blocks)
            {
                var block = pair.Value;
                string type = block["type"]?.ToString();

                // The text of both block types lives in a field named like the type.
                if (type == TextType || type == ThinkingType)
                    block[type] = (block[type]?.ToString() ?? string.Empty) + ReadStreamed(pair.Key);

                items.Add(block);
            }

            return new ProviderState(_stateSource, items.ToString(Formatting.None));
        }

        private static void AddError(List<StreamChunk> chunks, JObject json)
        {
            var nested = json["error"] as JObject;
            var error = nested ?? json;

            chunks.Add(new ErrorStreamChunk(
                error["message"]?.ToString(),
                error["type"]?.ToString(),
                error["code"]?.ToString()));
        }

        /// <summary>Keeps the latest value of every count: the counts are cumulative, and an event may carry only some of them.</summary>
        private void MergeUsage(JObject usage)
        {
            if (usage != null)
                _usage.Merge(usage);
        }

        private void AppendStreamed(int index, string type, string text)
        {
            EnsureBlock(index, type);

            if (!_streamed.TryGetValue(index, out var builder))
            {
                builder = new StringBuilder();
                _streamed[index] = builder;
            }

            builder.Append(text);
        }

        private string ReadStreamed(int index)
        {
            return _streamed.TryGetValue(index, out var builder) ? builder.ToString() : string.Empty;
        }

        private JObject EnsureBlock(int index, string type)
        {
            if (!_blocks.TryGetValue(index, out var block))
            {
                block = new JObject { ["type"] = type };
                _blocks[index] = block;
            }

            return block;
        }

        private static JObject ParseInputObject(string json)
        {
            try
            {
                return json.ParseJson() as JObject ?? new JObject();
            }
            catch (JsonException)
            {
                return new JObject();
            }
        }

        private static int BlockIndex(JObject json, int fallback)
        {
            return json["index"]?.Value<int?>() ?? fallback;
        }
    }
}
