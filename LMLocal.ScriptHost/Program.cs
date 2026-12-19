using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using LMLocal.ScriptHost.Protocol;
using Newtonsoft.Json;

namespace LMLocal.ScriptHost
{
    /// <summary>
    /// Entry point of the sandboxed process: loads the compiled script into memory, runs it and reports its output and errors to the host.
    /// </summary>
    internal static class Program
    {
        /// <summary>Upper bound of the captured console output; the host truncates further for the model.</summary>
        private const int MaxOutputChars = 10 * 1024 * 1024;

        /// <summary>Argument of the sandbox check: the host starts, answers one completion and exits without reading a script.</summary>
        internal const string ProbeArgument = "--probe";

        internal static int Main(string[] arguments)
        {
            CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
            CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.InvariantCulture;
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;

            var encoding = new UTF8Encoding(false);
            var input = new StreamReader(Console.OpenStandardInput(), encoding);
            var output = new StreamWriter(Console.OpenStandardOutput(), encoding);

            var captured = new CappedTextWriter(MaxOutputChars);
            Console.SetOut(captured);

            BrokerChannel.Initialize(output, input);

            if (arguments != null && Array.IndexOf(arguments, ProbeArgument) >= 0)
            {
                Console.Write("probe " + Environment.Version);
                WriteCompletion(captured, null);
                return 0;
            }

            ScriptError error = null;
            try
            {
                string requestLine = input.ReadLine();
                ScriptStartRequest request = string.IsNullOrEmpty(requestLine)
                    ? null
                    : JsonConvert.DeserializeObject<ScriptStartRequest>(requestLine);

                if (request == null || string.IsNullOrEmpty(request.Assembly))
                    error = new ScriptError { Type = "ProtocolError", Message = "The host sent no script assembly." };
                else
                {
                    AppDomain.CurrentDomain.AssemblyResolve += ResolveHostAssembly;
                    error = Run(request);
                }
            }
            catch (Exception ex)
            {
                error = ScriptError.FromException(ex);
            }

            WriteCompletion(captured, error);

            return error == null ? 0 : 1;
        }

        /// <summary>
        /// Loads the script image from memory, invokes its entry point and returns the unhandled exception it threw, if any.
        /// </summary>
        private static ScriptError Run(ScriptStartRequest request)
        {
            byte[] image = Convert.FromBase64String(request.Assembly);
            byte[] symbols = string.IsNullOrEmpty(request.Pdb) ? null : Convert.FromBase64String(request.Pdb);

            Assembly assembly = symbols == null ? Assembly.Load(image) : Assembly.Load(image, symbols);

            MethodInfo entryPoint = assembly.EntryPoint ?? throw new InvalidOperationException("The compiled script has no entry point.");

            string[] args = request.ToArgumentArray();
            object[] arguments = entryPoint.GetParameters().Length == 0 ? null : new object[] { args };

            try
            {
                entryPoint.Invoke(null, arguments);
                return null;
            }
            catch (TargetInvocationException ex)
            {
                return ScriptError.FromException(ex.InnerException ?? ex);
            }
        }

        /// <summary>
        /// Resolves Newtonsoft.Json requests to the version loaded by the script host, even if the script was compiled against another version.
        /// </summary>
        private static Assembly ResolveHostAssembly(object sender, ResolveEventArgs args)
        {
            if (string.IsNullOrEmpty(args?.Name))
                return null;

            var requested = new AssemblyName(args.Name);
            if (string.Equals(requested.Name, "Newtonsoft.Json", StringComparison.OrdinalIgnoreCase))
                return typeof(JsonConvert).Assembly;

            return null;
        }

        /// <summary>
        /// Sends the completion message: the captured output and, when the script threw, the error with its script line.
        /// </summary>
        private static void WriteCompletion(CappedTextWriter captured, ScriptError error)
        {
            var completion = new ScriptCompletion
            {
                Done = true,
                Output = captured.GetText(),
                OutputTruncated = captured.Truncated,
                Error = error
            };

            string json = JsonConvert.SerializeObject(completion, Formatting.None);

            BrokerChannel.WriteRaw(json);
        }
    }
}
