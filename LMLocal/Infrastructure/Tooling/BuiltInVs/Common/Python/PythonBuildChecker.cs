using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Core.Common;
using Newtonsoft.Json.Linq;

namespace LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Python
{
    /// <summary>
    /// Checks a Python folder without a build: every source file is compiled in memory (no .pyc, no __pycache__) and,
    /// when ruff is installed next to the interpreter, <c>ruff check</c> reports lint issues.
    /// </summary>
    internal sealed class PythonBuildChecker
    {
        /// <summary>
        /// Issues reported per run, the same limit the MSBuild branch applies to compiler errors.
        /// </summary>
        internal const int MaxReportedErrors = 25;

        /// <summary>
        /// Guard for a folder that is not a Python project at all: a huge tree cannot turn one tool call into a scan of
        /// hundreds of thousands of files.
        /// </summary>
        internal const int MaxCheckedFiles = 5000;

        private const int ErrorDetailMaxChars = 500;

        private static readonly TimeSpan RuffTimeout = TimeSpan.FromSeconds(120);

        private static readonly string[] SourceExtensions = { ".py", ".pyw", ".pyi" };

        /// <summary>
        /// Compiles every path read from stdin in memory: <c>compile(raw bytes)</c> honours a BOM and a PEP 263 coding
        /// line, and writing nothing keeps __pycache__ out of the working copy.
        /// </summary>
        private const string BatchCompileScript =
            "import json, sys\n" +
            "errors = []\n" +
            "for path in sys.stdin.read().split('\\n'):\n" +
            "    path = path.strip()\n" +
            "    if not path:\n" +
            "        continue\n" +
            "    try:\n" +
            "        with open(path, 'rb') as source:\n" +
            "            data = source.read()\n" +
            "        compile(data, path, 'exec')\n" +
            "    except SyntaxError as error:\n" +
            "        errors.append({'file': path, 'line': error.lineno or 1, 'column': error.offset or 1, " +
            "'code': 'PY-SYNTAX', 'message': error.msg or str(error)})\n" +
            "    except ValueError as error:\n" +
            "        errors.append({'file': path, 'line': 1, 'column': 1, 'code': 'PY-SYNTAX', 'message': str(error)})\n" +
            "    except OSError as error:\n" +
            "        errors.append({'file': path, 'line': 1, 'column': 1, 'code': 'PY-READ', 'message': str(error)})\n" +
            "print(json.dumps(errors))\n";

        private static readonly IReadOnlyList<string> CompileArguments = new[] { "-I", "-B", "-X", "utf8", "-c", BatchCompileScript };

        private static readonly IReadOnlyList<string> RuffArguments = new[] { "check", "--output-format", "json-lines", "--no-fix", "." };

        private readonly IPythonExecutableLocator _locator;
        private readonly IPythonProcessRunner _runner;
        private readonly int _maxCheckedFiles;

        internal PythonBuildChecker(IPythonExecutableLocator locator = null, IPythonProcessRunner runner = null, int maxCheckedFiles = MaxCheckedFiles)
        {
            _runner = runner ?? new PythonProcessRunner();
            _locator = locator ?? (runner == null ? PythonExecutableLocator.Shared : new PythonExecutableLocator(_runner));
            _maxCheckedFiles = maxCheckedFiles > 0 ? maxCheckedFiles : MaxCheckedFiles;
        }

        /// <summary>
        /// Checks the target folder; the timeout covers the compile step and the optional ruff step together.
        /// </summary>
        public async Task<PythonCheckResult> CheckAsync(
            PythonBuildTarget target, string solutionDir, TimeSpan timeout, CancellationToken cancellationToken)
        {
            var result = new PythonCheckResult();

            if (target == null || string.IsNullOrEmpty(target.Directory) || !Directory.Exists(target.Directory))
            {
                result.Success = false;
                result.ErrorMessage = $"Folder of the Python project was not found: '{target?.Directory}'.";
                return result;
            }

            PythonExecutable python;
            string locateError;
            if (!_locator.TryLocate(target.Directory, solutionDir, target.PyProjectPath, out python, out locateError))
            {
                result.Success = false;
                result.ErrorMessage = locateError ?? PythonExecutableLocator.MissingPythonError;
                return result;
            }

            if (timeout <= TimeSpan.Zero)
                timeout = TimeSpan.FromSeconds(1);

            var stopwatch = Stopwatch.StartNew();
            bool filesTruncated;
            IReadOnlyList<string> files = CollectSourceFiles(target.Directory, out filesTruncated, _maxCheckedFiles);

            PythonCompileOutcome compile = await RunCompileAsync(python, files, target, solutionDir, timeout, cancellationToken).ConfigureAwait(false);
            AddMessages(result, compile.Messages, compile.Total);

            if (compile.Error != null)
            {
                result.Success = false;
                result.ErrorMessage = compile.Error;
                result.Configuration = python.Description + " (compile)";
                return result;
            }

            TimeSpan remaining = timeout - stopwatch.Elapsed;
            bool ruffRan = false;
            string ruffPath;
            if (_locator.TryLocateRuff(python, out ruffPath) && remaining > TimeSpan.FromSeconds(1))
            {
                TimeSpan ruffBudget = remaining < RuffTimeout ? remaining : RuffTimeout;
                PythonRuffOutcome ruff = await RunRuffAsync(ruffPath, target, solutionDir, ruffBudget, cancellationToken).ConfigureAwait(false);
                ruffRan = true;
                AddMessages(result, ruff.Messages, ruff.Total);

                if (ruff.Error != null)
                {
                    result.Success = false;
                    result.ErrorMessage = ruff.Error;
                }
            }

            result.Configuration = python.Description + (ruffRan ? " (compile + ruff)" : " (compile)");
            if (filesTruncated)
            {
                result.Note = $"The check was limited: the limit of {_maxCheckedFiles} source files was reached, so the remaining files were not compiled. Narrow the check with project_name set to a Python project or folder.";
                InternalLogger.Warn($"PythonBuildChecker: limit of {_maxCheckedFiles} files reached in '{target.Directory}'.");
            }

            if (result.TotalMessages > 0)
                result.Success = false;

            return result;
        }

        /// <summary>Source files of the folder, pruned by the shared exclusion list and virtual environments.</summary>
        internal static IReadOnlyList<string> CollectSourceFiles(string directory)
        {
            bool unused;
            return CollectSourceFiles(directory, out unused);
        }

        /// <summary>Source files of the folder up to <see cref="MaxCheckedFiles"/>; sets <paramref name="truncated"/> when more exist.</summary>
        internal static IReadOnlyList<string> CollectSourceFiles(string directory, out bool truncated, int maxFiles = MaxCheckedFiles)
        {
            truncated = false;
            var files = new List<string>();
            if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
                return files;

            var pending = new Stack<string>();
            pending.Push(directory);

            while (pending.Count > 0)
            {
                string current = pending.Pop();

                string[] childDirectories;
                string[] childFiles;
                try
                {
                    childDirectories = Directory.GetDirectories(current);
                    childFiles = Directory.GetFiles(current);
                }
                catch (Exception ex)
                {
                    InternalLogger.Debug($"PythonBuildChecker: cannot enumerate '{current}': {ex.Message}");
                    continue;
                }

                foreach (string child in childDirectories)
                {
                    if (!SourceFileFilter.ShouldExcludePath(ToRelative(child, directory)) && !IsVirtualEnvironmentDirectory(child))
                        pending.Push(child);
                }

                foreach (string file in childFiles)
                {
                    if (!HasSourceExtension(file) || SourceFileFilter.ShouldExclude(ToRelative(file, directory)))
                        continue;

                    if (files.Count >= maxFiles)
                    {
                        truncated = true;
                        break;
                    }

                    files.Add(file);
                }

                if (truncated)
                    break;
            }

            files.Sort(StringComparer.OrdinalIgnoreCase);
            return files;
        }

        /// <summary>True when a folder is a Python virtual environment (even if named <c>env</c> or custom) so site-packages are never compiled.</summary>
        internal static bool IsVirtualEnvironmentDirectory(string directory)
        {
            if (string.IsNullOrEmpty(directory))
                return false;

            try
            {
                return File.Exists(Path.Combine(directory, "pyvenv.cfg"))
                    || File.Exists(Path.Combine(directory, "Scripts", "python.exe"))
                    || File.Exists(Path.Combine(directory, "bin", "python"));
            }
            catch (Exception)
            {
                return false;
            }
        }

        private async Task<PythonCompileOutcome> RunCompileAsync(
            PythonExecutable python,
            IReadOnlyList<string> files,
            PythonBuildTarget target,
            string solutionDir,
            TimeSpan timeout,
            CancellationToken cancellationToken)
        {
            var outcome = new PythonCompileOutcome();
            if (files.Count == 0)
                return outcome;

            string input = string.Join("\n", files);
            PythonProcessResult run = await _runner
                .RunAsync(python, CompileArguments, target.Directory, timeout, cancellationToken, input)
                .ConfigureAwait(false);

            if (run.Cancelled)
                throw new OperationCanceledException("The Python check was cancelled.", cancellationToken);

            if (run.TimedOut)
            {
                outcome.Error = $"Python compilation check timed out after {DescribeSeconds(timeout)} s.";
                return outcome;
            }

            JArray errors;
            if (!TryParseArray(run.StdOut, out errors))
            {
                outcome.Error = "Python compilation check failed: " + DescribeFailure(run);
                return outcome;
            }

            foreach (JObject item in errors.OfType<JObject>())
            {
                outcome.Total++;
                if (outcome.Messages.Count >= MaxReportedErrors)
                    continue;

                outcome.Messages.Add(new PythonCheckIssue
                {
                    Code = ReadString(item, "code") ?? "PY-SYNTAX",
                    File = ToRelativePath(ReadString(item, "file"), solutionDir),
                    Line = ReadInt(item, "line"),
                    Column = ReadInt(item, "column"),
                    Message = ReadString(item, "message")
                });
            }

            return outcome;
        }

        private async Task<PythonRuffOutcome> RunRuffAsync(
            string ruffPath,
            PythonBuildTarget target,
            string solutionDir,
            TimeSpan timeout,
            CancellationToken cancellationToken)
        {
            var outcome = new PythonRuffOutcome();
            PythonProcessResult run = await _runner
                .RunExecutableAsync(ruffPath, RuffArguments, target.Directory, timeout, cancellationToken)
                .ConfigureAwait(false);

            if (run.Cancelled)
                throw new OperationCanceledException("The ruff check was cancelled.", cancellationToken);

            if (run.TimedOut)
            {
                outcome.Error = $"ruff check timed out after {DescribeSeconds(timeout)} s.";
                return outcome;
            }

            // Exit code 0 is a clean run; 1 means violations were reported as json-lines (or a JSON array).
            if (run.ExitCode == 0)
                return outcome;

            List<JObject> violations;
            if (!TryParseRuffViolations(run.StdOut, run.OutputTruncated, out violations))
            {
                outcome.Error = "ruff check failed: " + DescribeFailure(run);
                return outcome;
            }

            foreach (JObject item in violations)
            {
                outcome.Total++;
                if (outcome.Messages.Count >= MaxReportedErrors)
                    continue;

                var location = item["location"] as JObject;
                outcome.Messages.Add(new PythonCheckIssue
                {
                    Code = ReadString(item, "code"),
                    File = ToRelativePath(ReadString(item, "filename"), solutionDir),
                    Line = location == null ? 0 : ReadInt(location, "row"),
                    Column = location == null ? 0 : ReadInt(location, "column"),
                    Message = ReadString(item, "message")
                });
            }

            if (run.OutputTruncated)
                outcome.Error = "ruff output exceeded the capture limit and was truncated; the reported lint issues are incomplete.";
            else if (outcome.Total == 0)
                outcome.Error = "ruff check failed: " + DescribeFailure(run);

            return outcome;
        }

        /// <summary>Parses ruff output as json-lines (tolerating lines split at a truncation boundary) or a legacy JSON array.</summary>
        internal static bool TryParseRuffViolations(string text, bool truncated, out List<JObject> items)
        {
            items = new List<JObject>();
            if (string.IsNullOrWhiteSpace(text))
                return false;

            string trimmed = text.Trim();
            if (trimmed.StartsWith("[", StringComparison.Ordinal))
            {
                JArray array;
                if (TryParseArray(trimmed, out array))
                {
                    items.AddRange(array.OfType<JObject>());
                    return true;
                }

                if (!truncated)
                    return false;
            }

            string[] lines = text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            bool sawInvalid = false;
            foreach (string rawLine in lines)
            {
                string line = rawLine.Trim();
                if (line.Length == 0 || line.StartsWith(HeadTailBuffer.TruncationMarkerPrefix, StringComparison.Ordinal))
                    continue;

                try
                {
                    items.Add(JObject.Parse(line));
                }
                catch (Exception)
                {
                    sawInvalid = true;
                    if (!truncated)
                        return false;
                }
            }

            return items.Count > 0 || (!sawInvalid && !truncated);
        }

        /// <summary>Adds messages without double-counting duplicates and enforces <see cref="MaxReportedErrors"/>.</summary>
        private static void AddMessages(PythonCheckResult result, List<PythonCheckIssue> messages, int total)
        {
            int duplicates = 0;
            foreach (PythonCheckIssue message in messages)
            {
                if (ContainsSameIssue(result.Messages, message))
                {
                    duplicates++;
                    continue;
                }

                if (result.Messages.Count < MaxReportedErrors)
                    result.Messages.Add(message);
            }

            result.TotalMessages += Math.Max(0, total - duplicates);
        }

        private static bool ContainsSameIssue(List<PythonCheckIssue> messages, PythonCheckIssue candidate)
        {
            foreach (PythonCheckIssue message in messages)
            {
                if (string.Equals(message.File, candidate.File, StringComparison.OrdinalIgnoreCase) &&
                    message.Line == candidate.Line &&
                    message.Column == candidate.Column)
                {
                    return true;
                }
            }

            return false;
        }

        internal static bool HasSourceExtension(string path)
        {
            string extension = Path.GetExtension(path);
            if (string.IsNullOrEmpty(extension))
                return false;

            foreach (string candidate in SourceExtensions)
            {
                if (string.Equals(extension, candidate, StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            return false;
        }

        private static string ToRelative(string path, string directory)
        {
            return ToRelativePath(path, directory);
        }

        /// <summary>Path relative to the base directory when inside it on a directory boundary; original path otherwise.</summary>
        internal static string ToRelativePath(string path, string solutionDir)
        {
            if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(solutionDir))
                return path;

            string normalizedRoot = solutionDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (normalizedRoot.Length == 0 || !path.StartsWith(normalizedRoot, StringComparison.OrdinalIgnoreCase))
                return path;

            if (path.Length == normalizedRoot.Length)
                return string.Empty;

            char next = path[normalizedRoot.Length];
            if (next != Path.DirectorySeparatorChar && next != Path.AltDirectorySeparatorChar)
                return path;

            return path.Substring(normalizedRoot.Length + 1).TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }

        private static bool TryParseArray(string text, out JArray array)
        {
            array = null;
            if (string.IsNullOrWhiteSpace(text))
                return false;

            try
            {
                array = JArray.Parse(text.Trim());
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static string DescribeFailure(PythonProcessResult run)
        {
            string text = run.StdErr;
            if (string.IsNullOrWhiteSpace(text))
                text = run.StdOut;

            if (string.IsNullOrWhiteSpace(text))
                return $"exit code {run.ExitCode}, no details were returned.";

            text = text.Trim();
            if (text.Length > ErrorDetailMaxChars)
                text = text.Substring(text.Length - ErrorDetailMaxChars);

            return $"exit code {run.ExitCode}: {text}";
        }

        private static string DescribeSeconds(TimeSpan timeout)
        {
            return Math.Max(1, (int)Math.Round(timeout.TotalSeconds, MidpointRounding.AwayFromZero))
                .ToString(CultureInfo.InvariantCulture);
        }

        private static string ReadString(JObject item, string name)
        {
            JToken token = item[name];
            return token == null || token.Type == JTokenType.Null ? null : token.Value<string>();
        }

        private static int ReadInt(JObject item, string name)
        {
            JToken token = item[name];
            if (token == null || token.Type == JTokenType.Null)
                return 0;

            try
            {
                return token.Value<int>();
            }
            catch (Exception)
            {
                return 0;
            }
        }

        private sealed class PythonCompileOutcome
        {
            public List<PythonCheckIssue> Messages { get; } = new List<PythonCheckIssue>();
            public int Total { get; set; }
            public string Error { get; set; }
        }

        private sealed class PythonRuffOutcome
        {
            public List<PythonCheckIssue> Messages { get; } = new List<PythonCheckIssue>();
            public int Total { get; set; }
            public string Error { get; set; }
        }
    }
}
