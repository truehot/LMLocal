using System;
using System.IO;
using System.Net.Http;
using LMLocal.Application.Abstractions.Ports;

namespace LMLocal.Infrastructure.LlmApi.Responses
{
    /// <summary>Owns the HTTP response, its stream and the parser of its protocol for a streaming chat request.</summary>
    internal sealed class StreamingResponse : IDisposable
    {
        private readonly HttpResponseMessage _response;
        private readonly HttpRequestMessage _request;
        private readonly StringContent _content;
        private bool _disposed;

        public Stream Stream { get; }

        /// <summary>Parser of the protocol that produced this stream.</summary>
        public ISseParser Parser { get; set; }

        /// <summary>Characters of reasoning_content the request carried, for the usage log.</summary>
        public int ReasoningEchoChars { get; set; }

        public StreamingResponse(Stream stream, HttpResponseMessage response, HttpRequestMessage request, StringContent content)
        {
            Stream = stream;
            _response = response;
            _request = request;
            _content = content;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Stream.Dispose();
            _response.Dispose();
            _request.Dispose();
            _content.Dispose();
        }
    }
}
