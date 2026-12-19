using System.Linq;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.LlmApi.Protocols.ChatCompletions;
using NUnit.Framework;

namespace LMLocal.Tests.Unit
{
    [TestFixture]
    public class ChatCompletionsSseParserExtendedTests
    {
        private ChatCompletionsSseParser _parser;

        [SetUp]
        public void SetUp()
        {
            _parser = new ChatCompletionsSseParser();
        }

        [Test]
        public void ExtractDeltas_ReturnsCompletion_OnDoneMarker()
        {
            var results = _parser.ExtractDeltas("data: [DONE]");
            Assert.That(results, Is.Not.Empty);
            var result = results[0];
            Assert.That(result is CompletionStreamChunk, Is.True);
            var completion = (CompletionStreamChunk)result;
            Assert.That(completion.FinishReason, Is.EqualTo("stop"));
        }

        [Test]
        public void ExtractDeltas_ReturnsEmpty_OnNonDataLine()
        {
            var results = _parser.ExtractDeltas("event: ping");
            Assert.That(results, Is.Empty);
        }

        [Test]
        public void ExtractDeltas_ReturnsEmpty_OnMalformedJson()
        {
            var results = _parser.ExtractDeltas("data: {not a json}");
            Assert.That(results, Is.Empty);
        }

        [Test]
        public void ExtractDeltas_ReturnsEmpty_WhenChoicesEmpty()
        {
            var json = "data: {\"choices\":[]}";
            var results = _parser.ExtractDeltas(json);
            Assert.That(results, Is.Empty);
        }

        [Test]
        public void ExtractDeltas_ReturnsTextChunk_ForContentDelta()
        {
            var json = "data: {\"choices\":[{\"delta\":{\"content\":\"hello\"}}]}";
            var results = _parser.ExtractDeltas(json);
            Assert.That(results, Is.Not.Empty);
            var result = results[0];
            Assert.That(result is TextStreamChunk, Is.True);
            var chunk = (TextStreamChunk)result;
            Assert.That(chunk.Kind, Is.EqualTo(ChunkKind.Content));
            Assert.That(chunk.Text, Is.EqualTo("hello"));
        }

        [Test]
        public void ExtractDeltas_ReturnsReasoningChunk_ForReasoningContent()
        {
            var json = "data: {\"choices\":[{\"delta\":{\"reasoning_content\":\"thinking\"}}]}";
            var results = _parser.ExtractDeltas(json);
            Assert.That(results, Is.Not.Empty);
            var result = results[0];
            Assert.That(result is TextStreamChunk, Is.True);
            var chunk = (TextStreamChunk)result;
            Assert.That(chunk.Kind, Is.EqualTo(ChunkKind.Reasoning));
            Assert.That(chunk.Text, Is.EqualTo("thinking"));
        }

        // Issue #34: Ollama /v1/chat/completions streams thinking in "reasoning" (openai.go Delta.Reasoning), not "reasoning_content".
        [Test]
        public void ExtractDeltas_ReturnsReasoningChunk_ForOllamaReasoningField()
        {
            var line = "data: {\"id\":\"chatcmpl-883\",\"object\":\"chat.completion.chunk\",\"created\":1762934400,\"model\":\"ripple-preview:65b\",\"system_fingerprint\":\"fp_ollama\",\"choices\":[{\"index\":0,\"delta\":{\"role\":\"assistant\",\"content\":\"\",\"reasoning\":\"Name\"},\"finish_reason\":null}]}";

            var text = _parser.ExtractDeltas(line).OfType<TextStreamChunk>().ToList();

            Assert.That(text, Has.Count.EqualTo(1));
            Assert.That(text[0].Kind, Is.EqualTo(ChunkKind.Reasoning));
            Assert.That(text[0].Text, Is.EqualTo("Name"));
        }

        [Test]
        public void ExtractDeltas_IgnoresNonStringReasoningField()
        {
            var line = "data: {\"choices\":[{\"delta\":{\"reasoning\":{\"effort\":\"high\"},\"content\":\"answer\"}}]}";

            var text = _parser.ExtractDeltas(line).OfType<TextStreamChunk>().ToList();

            Assert.That(text.Any(c => c.Kind == ChunkKind.Reasoning), Is.False);
            Assert.That(text.Single(c => c.Kind == ChunkKind.Content).Text, Is.EqualTo("answer"));
        }

        [Test]
        public void ExtractDeltas_BothReasoningFields_PrefersReasoningContentWithoutDuplication()
        {
            var line = "data: {\"choices\":[{\"delta\":{\"reasoning_content\":\"primary\",\"reasoning\":\"primary\"}}]}";

            var reasoning = _parser.ExtractDeltas(line).OfType<TextStreamChunk>()
                .Where(c => c.Kind == ChunkKind.Reasoning).Select(c => c.Text).ToList();

            Assert.That(reasoning, Is.EqualTo(new[] { "primary" }));
        }

        // Real lines captured from GMI / deepseek-v4-flash (2026-11-07): the reasoning tail and the answer
        // arrive in ONE delta. The content used to be dropped, so SubAgent answers came back empty or cut.

        [Test]
        public void ExtractDeltas_ReasoningAndContentInSameDelta_ReturnsBoth()
        {
            var line = "data: {\"choices\":[{\"index\":0,\"delta\":{\"content\":\"@LMLocal.Tests.E2E.VSIX\\\\IpcRunToolTests.cs:1-878\",\"reasoning_content\":\" file has been fully read. I need to emit the marker for the entire file.\"},\"finish_reason\":\"stop\",\"logprobs\":null}],\"model\":\"deepseek-v4-flash\",\"object\":\"chat.completion.chunk\"}";

            var results = _parser.ExtractDeltas(line);
            var text = results.OfType<TextStreamChunk>().ToList();

            Assert.That(text.Where(c => c.Kind == ChunkKind.Reasoning).Select(c => c.Text),
                Is.EqualTo(new[] { " file has been fully read. I need to emit the marker for the entire file." }));
            Assert.That(text.Where(c => c.Kind == ChunkKind.Content).Select(c => c.Text),
                Is.EqualTo(new[] { "@LMLocal.Tests.E2E.VSIX\\IpcRunToolTests.cs:1-878" }));
            Assert.That(results.OfType<CompletionStreamChunk>().Single().FinishReason, Is.EqualTo("stop"));
        }

        [Test]
        public void ExtractDeltas_AnswerSplitAcrossMixedAndPlainDeltas_IsReassembledInOrder()
        {
            var lines = new[]
            {
                "data: {\"choices\":[{\"index\":0,\"delta\":{\"role\":\"assistant\",\"reasoning_content\":\"The\"},\"finish_reason\":null}]}",
                "data: {\"choices\":[{\"index\":0,\"delta\":{\"content\":\"@LML\",\"reasoning_content\":\". I need to emit the marker for the entire file.\"},\"finish_reason\":null}]}",
                "data: {\"choices\":[{\"index\":0,\"delta\":{\"content\":\"ocal.Tests.E2E.VSIX\\\\IpcRunToolTests.cs:1-878\"},\"finish_reason\":\"stop\"}]}",
            };

            var content = string.Concat(lines
                .SelectMany(l => _parser.ExtractDeltas(l))
                .OfType<TextStreamChunk>()
                .Where(c => c.Kind == ChunkKind.Content)
                .Select(c => c.Text));

            Assert.That(content, Is.EqualTo("@LMLocal.Tests.E2E.VSIX\\IpcRunToolTests.cs:1-878"));
        }

        [Test]
        public void ExtractDeltas_ToolCallAndContentInSameDelta_ReturnsBoth()
        {
            var line = "data: {\"choices\":[{\"delta\":{\"content\":\"Reading the file.\",\"tool_calls\":[{\"index\":0,\"id\":\"call_1\",\"function\":{\"name\":\"read_file_lines\",\"arguments\":\"{}\"}}]}}]}";

            var results = _parser.ExtractDeltas(line);

            Assert.That(results.OfType<ToolCallMetadataChunk>().Single().FunctionName, Is.EqualTo("read_file_lines"));
            Assert.That(results.OfType<TextStreamChunk>().Where(c => c.Kind == ChunkKind.Content).Select(c => c.Text),
                Is.EqualTo(new[] { "Reading the file." }));
        }

        [Test]
        public void ExtractDeltas_ToolCallOnly_StillReturnsNoContent()
        {
            var line = "data: {\"choices\":[{\"delta\":{\"content\":null,\"tool_calls\":[{\"index\":0,\"id\":\"call_1\",\"function\":{\"name\":\"read_file_lines\"}}]}}]}";

            var results = _parser.ExtractDeltas(line);

            Assert.That(results.Count, Is.EqualTo(1));
            Assert.That(results[0], Is.InstanceOf<ToolCallMetadataChunk>());
        }

        [Test]
        public void ExtractDeltas_HandlesOpenAiToolCall()
        {
            var meta = "data: {\"choices\":[{\"delta\":{\"tool_calls\":[{\"index\":0,\"id\":\"call_123\",\"function\":{\"name\":\"get_weather\"}}]}}]}";
            var args = "data: {\"choices\":[{\"delta\":{\"tool_calls\":[{\"index\":0,\"function\":{\"arguments\":\"{\\\"city\\\":\\\"London\\\"}\"}}]}}]}";

            var chunks1 = _parser.ExtractDeltas(meta);
            var chunks2 = _parser.ExtractDeltas(args);

            Assert.That(chunks1, Is.Not.Empty);
            Assert.That(chunks1[0] is ToolCallMetadataChunk);
            var toolMeta = (ToolCallMetadataChunk)chunks1[0];
            Assert.That(toolMeta.FunctionName, Is.EqualTo("get_weather"));
            Assert.That(toolMeta.CallId, Is.EqualTo("call_123"));

            Assert.That(chunks2, Is.Not.Empty);
            Assert.That(chunks2[0] is TextStreamChunk);
            var argsChunk = (TextStreamChunk)chunks2[0];
            Assert.That(argsChunk.Kind, Is.EqualTo(ChunkKind.ToolCallArguments));
            Assert.That(argsChunk.Text, Does.Contain("\"city\""));
        }

        [Test]
        public void ExtractDeltas_HandlesParallelToolCalls_IndicesPreserved()
        {
            var meta0 = "data: {\"choices\":[{\"delta\":{\"tool_calls\":[{\"index\":0,\"id\":\"c0\",\"function\":{\"name\":\"f0\"}}]}}]}";
            var meta1 = "data: {\"choices\":[{\"delta\":{\"tool_calls\":[{\"index\":1,\"id\":\"c1\",\"function\":{\"name\":\"f1\"}}]}}]}";
            var args1 = "data: {\"choices\":[{\"delta\":{\"tool_calls\":[{\"index\":1,\"function\":{\"arguments\":\"{\\\"a\\\":1}\"}}]}}]}";
            var args0 = "data: {\"choices\":[{\"delta\":{\"tool_calls\":[{\"index\":0,\"function\":{\"arguments\":\"{\\\"b\\\":2}\"}}]}}]}";

            var r0 = _parser.ExtractDeltas(meta0)[0];
            var r1 = _parser.ExtractDeltas(meta1)[0];
            var r2 = _parser.ExtractDeltas(args1)[0];
            var r3 = _parser.ExtractDeltas(args0)[0];

            Assert.That(r0 is ToolCallMetadataChunk);
            Assert.That(r1 is ToolCallMetadataChunk);
            Assert.That(r2 is TextStreamChunk);
            Assert.That(r3 is TextStreamChunk);

            var ta1 = (TextStreamChunk)r2;
            var ta0 = (TextStreamChunk)r3;
            Assert.That(ta1.ToolCallIndex, Is.EqualTo(1));
            Assert.That(ta0.ToolCallIndex, Is.EqualTo(0));
        }

        [Test]
        public void ExtractDeltas_ReturnsCompletion_OnFinishReason()
        {
            var json = "data: {\"choices\":[{\"finish_reason\":\"tool_calls\",\"delta\":{}}]}";
            var results = _parser.ExtractDeltas(json);
            Assert.That(results, Is.Not.Empty);
            var result = results[0];
            Assert.That(result is CompletionStreamChunk, Is.True);
            var c = (CompletionStreamChunk)result;
            Assert.That(c.FinishReason, Is.EqualTo("tool_calls"));
        }

        [Test]
        public void ExtractDeltas_ReturnsCompletion_WithUsageAndFingerprint()
        {
            var json = "data: {\"choices\":[],\"usage\":{\"prompt_tokens\":10,\"completion_tokens\":2,\"total_tokens\":12},\"system_fingerprint\":\"abc\"}";
            var results = _parser.ExtractDeltas(json);
            Assert.That(results, Is.Not.Empty);
            var result = results[0];
            Assert.That(result is CompletionStreamChunk, Is.True);
            var c = (CompletionStreamChunk)result;
            Assert.That(c.TotalTokens, Is.EqualTo(12));
            Assert.That(c.PromptTokens, Is.EqualTo(10));
            Assert.That(c.CompletionTokens, Is.EqualTo(2));
            Assert.That(c.SystemFingerprint, Is.EqualTo("abc"));
        }

        [Test]
        public void ExtractDeltas_ReturnsContentChunk_ForRefusalFromDelta()
        {
            var json = "data: {\"choices\":[{\"delta\":{\"refusal\":\"I refuse\"}}]}";
            var results = _parser.ExtractDeltas(json);
            Assert.That(results, Is.Not.Empty);
            var result = results[0];
            Assert.That(result is TextStreamChunk, Is.True);
            var chunk = (TextStreamChunk)result;
            Assert.That(chunk.Kind, Is.EqualTo(ChunkKind.Content));
            Assert.That(chunk.Text, Is.EqualTo("I refuse"));
        }

        [Test]
        public void ExtractDeltas_PreservesContentWhenUsageInSameChunk()
        {
            var json = "data: {\"choices\":[{\"delta\":{\"content\":\"x\"}}],\"usage\":{\"total_tokens\":5}}";
            var results = _parser.ExtractDeltas(json);
            Assert.That(results, Is.Not.Empty);
            var result = results[0];
            Assert.That(result is TextStreamChunk, Is.True);
            var chunk = (TextStreamChunk)result;
            Assert.That(chunk.Kind, Is.EqualTo(ChunkKind.Content));
            Assert.That(chunk.Text, Is.EqualTo("x"));
        }

        [Test]
        public void ExtractDeltas_ReturnsCompletion_WithUsageWhenFinishReasonPresent()
        {
            // DeepSeek format: finish_reason + usage in the same chunk
            var json = "data: {\"choices\":[{\"finish_reason\":\"stop\",\"delta\":{\"content\":\"\"}}],\"usage\":{\"prompt_tokens\":72313,\"completion_tokens\":13,\"total_tokens\":72326,\"completion_tokens_details\":{\"reasoning_tokens\":8},\"prompt_tokens_details\":{\"cached_tokens\":72192},\"prompt_cache_hit_tokens\":72192,\"prompt_cache_miss_tokens\":121},\"system_fingerprint\":\"fp_test\"}";
            var results = _parser.ExtractDeltas(json);
            Assert.That(results, Is.Not.Empty);
            var result = results[0];
            Assert.That(result is CompletionStreamChunk, Is.True);
            var c = (CompletionStreamChunk)result;
            Assert.That(c.FinishReason, Is.EqualTo("stop"));
            Assert.That(c.TotalTokens, Is.EqualTo(72326));
            Assert.That(c.PromptTokens, Is.EqualTo(72313));
            Assert.That(c.CompletionTokens, Is.EqualTo(13));
            Assert.That(c.ReasoningTokens, Is.EqualTo(8));
            Assert.That(c.SystemFingerprint, Is.EqualTo("fp_test"));
        }

        [Test]
        public void ExtractDeltas_ReturnsContentChunk_ForRefusalAndUsageInSameChunk()
        {
            var json = "data: {\"choices\":[{\"delta\":{\"refusal\":\"I cannot do that\"}}],\"usage\":{\"prompt_tokens\":10,\"completion_tokens\":1,\"total_tokens\":11}}";
            var results = _parser.ExtractDeltas(json);
            Assert.That(results, Is.Not.Empty);
            var result = results[0];
            Assert.That(result is TextStreamChunk, Is.True);
            var chunk = (TextStreamChunk)result;
            Assert.That(chunk.Kind, Is.EqualTo(ChunkKind.Content));
            Assert.That(chunk.Text, Is.EqualTo("I cannot do that"));
        }

        [Test]
        public void ExtractDeltas_AccumulatesMultiChunkRefusal_AsContent()
        {
            // Multi-token refusal: each fragment is a separate TextStreamChunk(Content),
            // which StreamProcessor accumulates into fullResponse.
            var r1 = _parser.ExtractDeltas(@"data: {""choices"":[{""delta"":{""refusal"":""I'm sorry,""}}]}");
            var r2 = _parser.ExtractDeltas(@"data: {""choices"":[{""delta"":{""refusal"":"" I can't""}}]}");
            var r3 = _parser.ExtractDeltas(@"data: {""choices"":[{""delta"":{""refusal"":"" help.""}}]}");

            Assert.That(r1.Count, Is.EqualTo(1));
            Assert.That(r2.Count, Is.EqualTo(1));
            Assert.That(r3.Count, Is.EqualTo(1));

            Assert.That(r1[0], Is.TypeOf<TextStreamChunk>());
            Assert.That(r2[0], Is.TypeOf<TextStreamChunk>());
            Assert.That(r3[0], Is.TypeOf<TextStreamChunk>());

            var text = string.Concat(
                ((TextStreamChunk)r1[0]).Text,
                ((TextStreamChunk)r2[0]).Text,
                ((TextStreamChunk)r3[0]).Text);

            Assert.That(text, Is.EqualTo("I'm sorry, I can't help."));
        }

        [Test]
        public void ExtractStreamContent_HandlesMissingDeltaSafely()
        {
            var json = "data: {\"choices\":[{}]}";
            var results = _parser.ExtractDeltas(json);
            Assert.That(results, Is.Empty);
        }

        [Test]
        public void ExtractDeltas_ReturnsErrorChunk_OnOpenAiError()
        {
            var json = "data: {\"error\":{\"message\":\"Cannot find model\",\"type\":\"invalid_request_error\",\"code\":\"model_not_found\"}}";
            var results = _parser.ExtractDeltas(json);

            Assert.That(results, Is.Not.Empty);
            Assert.That(results[0] is ErrorStreamChunk);
            var err = (ErrorStreamChunk)results[0];
            Assert.That(err.Message, Is.EqualTo("Cannot find model"));
            Assert.That(err.ErrorType, Is.EqualTo("invalid_request_error"));
            Assert.That(err.ErrorCode, Is.EqualTo("model_not_found"));
        }

        [Test]
        public void ExtractDeltas_ReturnsErrorChunk_WithDuplicateMessageField()
        {
            // LM Studio format: message duplicated at root level
            var json = "data: {\"error\":{\"message\":\"Cannot find model\"},\"message\":\"Cannot find model\"}";
            var results = _parser.ExtractDeltas(json);

            Assert.That(results, Is.Not.Empty);
            Assert.That(results[0] is ErrorStreamChunk);
            var err = (ErrorStreamChunk)results[0];
            Assert.That(err.Message, Does.Contain("Cannot find model"));
        }

        [Test]
        public void ExtractDeltas_ReturnsErrorChunk_WhenErrorIsString()
        {
            var results = _parser.ExtractDeltas("data: {\"error\":\"Model crashed\"}");

            Assert.That(results.Count, Is.EqualTo(1));
            Assert.That(results[0], Is.InstanceOf<ErrorStreamChunk>());
            Assert.That(((ErrorStreamChunk)results[0]).Message, Is.EqualTo("Model crashed"));
        }

        [TestCase("null")]
        [TestCase("\"\"")]
        public void ExtractDeltas_IgnoresEmptyError(string error)
        {
            var results = _parser.ExtractDeltas("data: {\"error\":" + error + ",\"choices\":[{\"delta\":{\"content\":\"hello\"}}]}");

            Assert.That(results.Count, Is.EqualTo(1));
            Assert.That(((TextStreamChunk)results[0]).Text, Is.EqualTo("hello"));
        }

        [Test]
        public void ExtractDeltas_ErrorChunk_TakesPriorityOverChoices()
        {
            // Error + choices in same JSON — error must win
            var json = "data: {\"error\":{\"message\":\"Rate limit exceeded\"},\"choices\":[{\"delta\":{\"content\":\"hello\"}}]}";
            var results = _parser.ExtractDeltas(json);

            Assert.That(results.Count, Is.EqualTo(1));
            Assert.That(results[0] is ErrorStreamChunk);
            var err = (ErrorStreamChunk)results[0];
            Assert.That(err.Message, Is.EqualTo("Rate limit exceeded"));
        }

        [Test]
        public void ExtractDeltas_ErrorChunk_ClearsBufferedToolCall()
        {
            // Partial tool call in buffer — error should clear it, not flush it
            var line1 = "data: {\"choices\":[{\"delta\":{\"reasoning_content\":\"<tool_call>Search\"}}]}";
            var line2 = "data: {\"error\":{\"message\":\"Server error\"}}";

            _parser.ExtractDeltas(line1); // buffers the incomplete tool call
            var results2 = _parser.ExtractDeltas(line2);

            Assert.That(results2.Count, Is.EqualTo(1));
            Assert.That(results2[0] is ErrorStreamChunk);

            // After error, parser should be clean — no leftover buffer
            var line3 = "data: {\"choices\":[{\"delta\":{\"content\":\"fresh\"}}]}";
            var results3 = _parser.ExtractDeltas(line3);
            Assert.That(results3.Count, Is.EqualTo(1));
            Assert.That(results3[0] is TextStreamChunk);
            Assert.That(((TextStreamChunk)results3[0]).Text, Is.EqualTo("fresh"));
        }

        [Test]
        public void ExtractDeltas_ParsesCachedTokens_FromPromptTokensDetails()
        {
            // DeepSeek format: cached_tokens inside prompt_tokens_details (+ duplicate at usage root)
            var json = @"data: {""choices"":[{""finish_reason"":""stop"",""delta"":{}}],""usage"":{""prompt_tokens"":7545,""completion_tokens"":446,""total_tokens"":7991,""prompt_tokens_details"":{""cached_tokens"":4224},""prompt_cache_hit_tokens"":4224,""prompt_cache_miss_tokens"":3321}}";
            var results = _parser.ExtractDeltas(json);

            Assert.That(results, Is.Not.Empty);
            Assert.That(results[0], Is.TypeOf<CompletionStreamChunk>());
            var c = (CompletionStreamChunk)results[0];
            Assert.That(c.CachedTokens, Is.EqualTo(4224));
        }

        // ================ Gemini extra_content (thought_signature echo-back) ================

        [Test]
        public void ExtractDeltas_ExtraContent_AlongsideIdAndName_IsCapturedAsRawJson()
        {
            // extra_content arrives in the SAME delta that carries id/name (OpenAI-compat Gemini layer).
            var json = @"data: {""choices"":[{""delta"":{""tool_calls"":[{""index"":0,""id"":""call0"",""function"":{""name"":""fn0""},""extra_content"":{""google"":{""thought_signature"":""sigA""}}}]}}]}";

            var results = _parser.ExtractDeltas(json);

            Assert.That(results, Is.Not.Empty);
            Assert.That(results[0], Is.TypeOf<ToolCallMetadataChunk>());
            var meta = (ToolCallMetadataChunk)results[0];

            Assert.That(meta.CallId, Is.EqualTo("call0"));
            Assert.That(meta.FunctionName, Is.EqualTo("fn0"));
            Assert.That(meta.ExtraContentJson, Is.EqualTo("{\"google\":{\"thought_signature\":\"sigA\"}}"));
        }

        [Test]
        public void ExtractDeltas_ExtraContent_Missing_IsNull()
        {
            // Non-Gemini / calls without signature: no extra_content key => null.
            var json = @"data: {""choices"":[{""delta"":{""tool_calls"":[{""index"":0,""id"":""call0"",""function"":{""name"":""fn0""}}]}}]}";

            var results = _parser.ExtractDeltas(json);

            Assert.That(results[0], Is.TypeOf<ToolCallMetadataChunk>());
            var meta = (ToolCallMetadataChunk)results[0];
            Assert.That(meta.ExtraContentJson, Is.Null);
        }

        [Test]
        public void ExtractDeltas_ExtraContent_ExplicitNull_IsNull()
        {
            // Some layers may emit extra_content:null on non-signature calls.
            var json = @"data: {""choices"":[{""delta"":{""tool_calls"":[{""index"":0,""id"":""call0"",""function"":{""name"":""fn0""},""extra_content"":null}]}}]}";

            var results = _parser.ExtractDeltas(json);

            Assert.That(results[0], Is.TypeOf<ToolCallMetadataChunk>());
            var meta = (ToolCallMetadataChunk)results[0];
            Assert.That(meta.ExtraContentJson, Is.Null);
        }

        [Test]
        public void ExtractDeltas_ExtraContent_NormalizedToCompactJson()
        {
            // Whitespace/pretty-printed input must be normalized to compact JSON via ToString(Formatting.None).
            var json = @"data: {""choices"":[{""delta"":{""tool_calls"":[{""index"":0,""id"":""c"",""function"":{""name"":""f""},""extra_content"":{ ""google"" : { ""thought_signature"" : ""sigB"" } }}]}}]}";

            var results = _parser.ExtractDeltas(json);

            var meta = (ToolCallMetadataChunk)results[0];
            Assert.That(meta.ExtraContentJson, Is.EqualTo("{\"google\":{\"thought_signature\":\"sigB\"}}"));
        }

        [Test]
        public void ExtractDeltas_ExtraContent_WithInitialArguments_IsCarried()
        {
            // id + name + extra_content + an inline argument fragment in a single delta.
            var json = @"data: {""choices"":[{""delta"":{""tool_calls"":[{""index"":0,""id"":""c"",""function"":{""name"":""f"",""arguments"":""{\""a\"":1}""},""extra_content"":{""google"":{""thought_signature"":""sigC""}}}]}}]}";

            var results = _parser.ExtractDeltas(json);

            var meta = (ToolCallMetadataChunk)results[0];
            Assert.That(meta.InitialArguments, Is.EqualTo("{\"a\":1}"));
            Assert.That(meta.ExtraContentJson, Is.EqualTo("{\"google\":{\"thought_signature\":\"sigC\"}}"));
        }

        [Test]
        public void ExtractDeltas_ExtraContent_OnArgsOnlyDelta_IsNotCaptured()
        {
            // Known v9 limitation (risk 6.4): if extra_content arrives on an index-only arguments delta
            // WITHOUT id/name, the parser emits a plain TextStreamChunk and the signature is dropped.
            // Pinned here so a future change to this contract is visible.
            var json = @"data: {""choices"":[{""delta"":{""tool_calls"":[{""index"":0,""function"":{""arguments"":""{\""a\"":1}""},""extra_content"":{""google"":{""thought_signature"":""sigD""}}}]}}]}";

            var results = _parser.ExtractDeltas(json);

            Assert.That(results[0], Is.TypeOf<TextStreamChunk>());
            Assert.That(((TextStreamChunk)results[0]).Kind, Is.EqualTo(ChunkKind.ToolCallArguments));
        }


        [Test]
        public void ExtractDeltas_DateText_StaysUnchanged()
        {
            var chunk = _parser.ExtractDeltas("data: {\"choices\":[{\"delta\":{\"content\":\"2026-12-18T10:00:00Z\"}}]}").OfType<TextStreamChunk>().Single();

            Assert.That(chunk.Text, Is.EqualTo("2026-12-18T10:00:00Z"));
        }

        [Test]
        public void ExtractDeltas_DataLinesWithoutSpace_AreRead()
        {
            var text = _parser.ExtractDeltas("data:{\"choices\":[{\"delta\":{\"content\":\"hi\"}}]}").OfType<TextStreamChunk>().Single();
            var done = _parser.ExtractDeltas("data:[DONE]").OfType<CompletionStreamChunk>().Single();

            Assert.That(text.Text, Is.EqualTo("hi"));
            Assert.That(done.FinishReason, Is.EqualTo("stop"));
        }
    }
}
