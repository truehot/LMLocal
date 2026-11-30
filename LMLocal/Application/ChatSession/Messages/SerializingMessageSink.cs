using System;
using System.Threading;
using System.Threading.Tasks;

namespace LMLocal.Application.ChatSession.Messages
{
    /// <summary>Serializes every call to the downstream session message sink.</summary>
    internal sealed class SerializingMessageSink
    {
        private readonly Func<SessionMessage, Task> _inner;
        private readonly SemaphoreSlim _gate = new SemaphoreSlim(1, 1);

        public SerializingMessageSink(Func<SessionMessage, Task> inner)
        {
            _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        }

        public async Task SendAsync(SessionMessage message)
        {
            await _gate.WaitAsync().ConfigureAwait(false);
            try
            {
                await _inner(message).ConfigureAwait(false);
            }
            finally
            {
                _gate.Release();
            }
        }
    }
}
