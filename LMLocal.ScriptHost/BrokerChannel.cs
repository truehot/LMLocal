using System;
using System.Collections.Generic;
using System.IO;
using LMLocal.ScriptHost.Protocol;
using Newtonsoft.Json;

namespace LMLocal.ScriptHost
{
    /// <summary>
    /// Synchronous JSON-line channel to the host: one call is written to stdout and the answer is read from stdin before the script continues.
    /// </summary>
    internal static class BrokerChannel
    {
        private static readonly object SyncRoot = new object();

        private static StreamWriter _output;
        private static TextReader _input;
        private static int _lastCallId;

        internal static void Initialize(StreamWriter output, TextReader input)
        {
            if (output == null) throw new ArgumentNullException(nameof(output));
            if (input == null) throw new ArgumentNullException(nameof(input));

            _output = output;
            _input = input;
        }

        /// <summary>
        /// Sends one call and returns the host's answer; a refused call throws <see cref="ScriptApiException"/> with the host's message.
        /// </summary>
        internal static BrokerReply Send(string call, params string[] arguments)
        {
            lock (SyncRoot)
            {
                if (_output == null)
                    throw new InvalidOperationException("The broker channel is not initialized.");

                int id = ++_lastCallId;

                var request = new BrokerCall
                {
                    Call = call,
                    Id = id,
                    Arguments = arguments == null ? new List<string>() : new List<string>(arguments)
                };

                _output.WriteLine(JsonConvert.SerializeObject(request, Formatting.None));
                _output.Flush();

                string line = _input.ReadLine();
                if (line == null)
                    throw new ScriptApiException("The host closed the broker channel.");

                BrokerReply reply = JsonConvert.DeserializeObject<BrokerReply>(line);
                if (reply == null)
                    throw new ScriptApiException("The host sent an empty broker answer.");

                if (reply.Id != id)
                    throw new ScriptApiException("The host answered a different call.");

                if (!reply.Ok)
                    throw new ScriptApiException(reply.Error ?? "The host refused the call.");

                return reply;
            }
        }

        /// <summary>Shorthand for a call whose answer is a single string.</summary>
        internal static string CallText(string call, params string[] arguments)
        {
            return Send(call, arguments).Value;
        }

        /// <summary>Writes one protocol message (the completion message) on the same stream and lock as the calls.</summary>
        internal static void WriteRaw(string json)
        {
            lock (SyncRoot)
            {
                if (_output == null)
                    return;

                _output.WriteLine(json);
                _output.Flush();
            }
        }
    }
}
