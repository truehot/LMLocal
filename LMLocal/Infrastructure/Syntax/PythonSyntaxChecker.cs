using System;
using System.Collections.Generic;
using LMLocal.Core.Common;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Python;
using Newtonsoft.Json.Linq;

namespace LMLocal.Infrastructure.Syntax
{
    /// <summary>
    /// Validates Python syntax with the interpreter itself: the source goes to stdin of a short <c>ast.parse</c> script in
    /// isolated mode, so nothing is written to disk and a same-named module of the workspace cannot shadow the standard
    /// library. When no interpreter is available the check passes, because a missing Python must not block file edits.
    /// </summary>
    internal sealed class PythonSyntaxChecker : ISyntaxChecker
    {
        private const string ErrorId = "PY-SYNTAX";

        /// <summary>
        /// A syntax check runs on every edit, so it must fail fast instead of delaying the file tool.
        /// </summary>
        private static readonly TimeSpan CheckTimeout = TimeSpan.FromSeconds(2);

        /// <summary>
        /// The check itself. <c>-I</c> ignores PYTHONPATH and the script directory, so <c>ast.py</c> or <c>json.py</c> in the
        /// working copy cannot replace the standard modules.
        /// </summary>
        private const string CheckScript =
            "import ast, json, sys\n" +
            "try:\n" +
            "    ast.parse(sys.stdin.read())\n" +
            "except SyntaxError as e:\n" +
            "    print(json.dumps({'id': 'PY-SYNTAX', 'line': e.lineno or 1, 'column': e.offset or 1, " +
            "'end_line': getattr(e, 'end_lineno', None) or e.lineno or 1, " +
            "'end_column': getattr(e, 'end_offset', None) or e.offset or 1, " +
            "'message': e.msg or str(e)}))\n" +
            "    sys.exit(1)\n";

        private static readonly IReadOnlyList<string> CheckArguments = new[] { "-I", "-B", "-X", "utf8", "-c", CheckScript };

        private static int _missingInterpreterWarned;

        private readonly IPythonExecutableLocator _locator;
        private readonly IPythonProcessRunner _runner;

        /// <summary>
        /// Both dependencies are optional so the factory can create the checker without DI; the shared locator searches once
        /// per VS session.
        /// </summary>
        internal PythonSyntaxChecker(IPythonExecutableLocator locator = null, IPythonProcessRunner runner = null)
        {
            _locator = locator ?? PythonExecutableLocator.Shared;
            _runner = runner ?? new PythonProcessRunner();
        }

        public bool IsSyntaxValid(string sourceCode, out List<SyntaxError> errors)
        {
            errors = new List<SyntaxError>();

            if (string.IsNullOrEmpty(sourceCode))
                return true;

            PythonExecutable python;
            string locateError;
            if (!_locator.TryLocateGlobal(out python, out locateError))
            {
                if (System.Threading.Interlocked.Exchange(ref _missingInterpreterWarned, 1) == 0)
                    InternalLogger.Warn($"PythonSyntaxChecker: {locateError} Python syntax is not checked until an interpreter is available.");

                return true;
            }

            PythonProcessResult result;
            try
            {
                result = _runner.RunSync(python, CheckArguments, System.IO.Path.GetTempPath(), CheckTimeout, StripBom(sourceCode));
            }
            catch (Exception ex)
            {
                InternalLogger.Warn("PythonSyntaxChecker: the syntax check could not run; the source is accepted", ex);
                return true;
            }

            if (result == null || result.Cancelled || result.TimedOut)
            {
                InternalLogger.Warn("PythonSyntaxChecker: the syntax check timed out or was cancelled; the source is accepted");
                return true;
            }

            if (result.ExitCode == 0)
                return true;

            SyntaxError error = ParseError(result.StdOut);
            if (error == null)
            {
                InternalLogger.Warn($"PythonSyntaxChecker: unexpected result (exit code {result.ExitCode}); the source is accepted");
                return true;
            }

            errors.Add(error);
            return false;
        }

        /// <summary>
        /// Error the check script printed as JSON, or null when stdout is not that JSON (a broken check must not report a
        /// wrong position or block the edit).
        /// </summary>
        internal static SyntaxError ParseError(string standardOutput)
        {
            if (string.IsNullOrWhiteSpace(standardOutput))
                return null;

            foreach (string line in standardOutput.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                JObject payload;
                try
                {
                    payload = JObject.Parse(line.Trim());
                }
                catch (Exception)
                {
                    continue;
                }

                int startLine = ReadInt(payload, "line", 1);
                int startColumn = ReadInt(payload, "column", 1);

                // Python reports a 1-based offset; the editor positions of this solution are 1-based as well.
                return new SyntaxError
                {
                    Id = payload.Value<string>("id") ?? ErrorId,
                    StartLine = startLine,
                    StartColumn = startColumn,
                    EndLine = ReadInt(payload, "end_line", startLine),
                    EndColumn = ReadInt(payload, "end_column", startColumn + 1),
                    Message = payload.Value<string>("message") ?? "Invalid Python syntax.",
                    Severity = "Error"
                };
            }

            return null;
        }

        /// <summary>
        /// A file read with its BOM keeps U+FEFF, which Python would see as the first character of the source.
        /// </summary>
        internal static string StripBom(string sourceCode)
        {
            if (string.IsNullOrEmpty(sourceCode) || sourceCode[0] != '\uFEFF')
                return sourceCode;

            return sourceCode.Substring(1);
        }

        private static int ReadInt(JObject payload, string name, int fallback)
        {
            JToken token = payload[name];
            if (token == null || token.Type == JTokenType.Null)
                return fallback;

            int value;
            return token.Type == JTokenType.Integer && TryRead(token, out value) && value > 0 ? value : fallback;
        }

        private static bool TryRead(JToken token, out int value)
        {
            try
            {
                value = token.Value<int>();
                return true;
            }
            catch (Exception)
            {
                value = 0;
                return false;
            }
        }
    }
}
