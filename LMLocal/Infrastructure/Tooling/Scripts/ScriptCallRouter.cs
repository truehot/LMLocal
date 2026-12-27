using System;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Scripting;

namespace LMLocal.Infrastructure.Tooling.Scripts
{
    /// <summary>Routes the API calls of one script run: <c>llm.ask</c> goes to <see cref="ScriptLlmService"/>, every other call to the <see cref="ScriptBroker"/>.</summary>
    internal sealed class ScriptCallRouter : IScriptCallHandler
    {
        private const string LlmPrefix = "llm.";

        private readonly IScriptCallHandler _broker;
        private readonly ScriptLlmService _llm;

        public ScriptCallRouter(IScriptCallHandler broker, ScriptLlmService llm)
        {
            _broker = broker ?? throw new ArgumentNullException(nameof(broker));
            _llm = llm ?? throw new ArgumentNullException(nameof(llm));
        }

        public Task<ScriptReplyMessage> HandleAsync(ScriptCallMessage call, CancellationToken stop)
        {
            if (call?.Call != null && call.Call.StartsWith(LlmPrefix, StringComparison.Ordinal))
                return _llm.HandleAsync(call, stop);

            return _broker.HandleAsync(call, stop);
        }
    }
}
