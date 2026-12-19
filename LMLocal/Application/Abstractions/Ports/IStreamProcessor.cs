using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Core.Models;

namespace LMLocal.Application.Abstractions.Ports
{
    /// <summary>
    /// Parses an SSE response stream.
    /// </summary>
    internal interface IStreamProcessor
    {
        /// <summary>
        /// Reads the stream with the parser of its protocol and collects content, reasoning, tool calls and usage.
        /// </summary>
        Task<StreamCompletionResult> ProcessStreamAsync(Stream stream, ISseParser parser, CancellationToken cancellationToken, Func<TextStreamChunk, TokenGenerationStats, Task> onChunk, int batchIntervalMs = 50);
    }
}
