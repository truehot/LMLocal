using System.Collections.Generic;
using LMLocal.Core.Models;

namespace LMLocal.Application.Abstractions.Ports
{
    /// <summary>Turns one line of a server-sent event stream into the chunks of its protocol.</summary>
    internal interface ISseParser
    {
        /// <summary>True when a stream that ends without a completion event is an error, not a finished answer.</summary>
        bool RequiresCompletion { get; }

        /// <summary>Extracts all completed chunks from an SSE line, including buffered tool call parts.</summary>
        List<StreamChunk> ExtractDeltas(string line);
    }
}
