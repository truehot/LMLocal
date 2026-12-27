using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Application.Tool;
using LMLocal.Core.Common;
using Newtonsoft.Json;

namespace LMLocal.Infrastructure.Persistence
{
    /// <summary>
    /// Writes the decision of every tool call to monthly JSON Lines files under <c>%LOCALAPPDATA%\&lt;app&gt;\Approvals</c>,
    /// one file per journal: MCP tools, C# scripts and commands.
    /// </summary>
    internal sealed class ToolApprovalJournal : IToolApprovalJournal
    {
        /// <summary>Folder under the app data directory that holds the approval files.</summary>
        internal const string FolderName = "Approvals";

        /// <summary>Suffix of a monthly file of MCP tool calls: <c>202611_mcp-approvals.jsonl</c>.</summary>
        internal const string McpFileSuffix = "_mcp-approvals.jsonl";

        /// <summary>Suffix of a monthly file of C# script runs: <c>202611_script-approvals.jsonl</c>.</summary>
        internal const string ScriptFileSuffix = "_script-approvals.jsonl";

        /// <summary>Suffix of a monthly file of command runs: <c>202611_command-approvals.jsonl</c>.</summary>
        internal const string CommandFileSuffix = "_command-approvals.jsonl";

        private const string TimestampField = "ts";
        private const string SolutionDirField = "solution_dir";
        private const string ChatSessionIdField = "chatSessionId";
        private const string ServerField = "server";
        private const string ToolField = "tool";
        private const string ModeField = "mode";
        private const string DecisionField = "decision";
        private const string ArgsField = "args";
        private const string CodeSha256Field = "code_sha256";

        private readonly IFileSystem _fileSystem;
        private readonly IFileLockManager _fileLockManager;
        private readonly ITimeProvider _timeProvider;
        private readonly Func<string> _solutionDirectory;
        private readonly string _directory;

        public ToolApprovalJournal(
            ISettingsManager settingsManager,
            IFileSystem fileSystem,
            IFileLockManager fileLockManager,
            Func<string> solutionDirectory,
            ITimeProvider timeProvider = null)
        {
            if (settingsManager == null)
                throw new ArgumentNullException(nameof(settingsManager));
            _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
            _fileLockManager = fileLockManager ?? throw new ArgumentNullException(nameof(fileLockManager));
            _solutionDirectory = solutionDirectory ?? throw new ArgumentNullException(nameof(solutionDirectory));
            _timeProvider = timeProvider ?? new Time.SystemTimeProvider();

            _directory = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                settingsManager.LocalAppDataFolder,
                FolderName);

            try
            {
                _fileSystem.CreateDirectory(_directory);
            }
            catch (Exception ex)
            {
                InternalLogger.Warn($"ToolApprovalJournal: failed to create the folder '{_directory}'", ex);
            }
        }

        /// <summary>Folder the approval files are written to; exposed for diagnostics and tests.</summary>
        internal string ApprovalsDirectory { get { return _directory; } }

        public async Task AppendAsync(ToolApprovalJournalEntry entry, CancellationToken cancellationToken = default)
        {
            if (entry == null)
                return;

            try
            {
                DateTime timestamp = entry.Timestamp == default ? _timeProvider.UtcNow : entry.Timestamp;

                string filePath = Path.Combine(_directory, BuildFileName(timestamp, entry.Journal));
                byte[] data = Encoding.UTF8.GetBytes(BuildLine(entry, timestamp, CurrentSolutionDirectory()));

                _fileSystem.EnsureDirectoryExistsForFile(filePath);

                await _fileLockManager.WaitAsync(filePath, cancellationToken).ConfigureAwait(false);

                try
                {
                    if (_fileSystem.FileExists(filePath))
                    {
                        await _fileSystem.AppendAllBytesAsync(filePath, data, cancellationToken).ConfigureAwait(false);
                    }
                    else
                    {
                        await _fileSystem.WriteAllBytesAsync(filePath, data, cancellationToken).ConfigureAwait(false);
                    }
                }
                finally
                {
                    _fileLockManager.Release(filePath);
                }
            }
            catch (Exception ex)
            {
                // The journal is an audit trail: losing a line must never break the call that produced it.
                InternalLogger.Warn("ToolApprovalJournal: failed to append a decision", ex);
            }
        }

        /// <summary>
        /// Name of the monthly file an entry belongs to: the UTC month of its timestamp and its journal; an entry without a
        /// journal goes to the MCP file.
        /// </summary>
        internal static string BuildFileName(DateTime moment, string journal)
        {
            string suffix = string.Equals(journal, ToolApprovalJournals.Script, StringComparison.Ordinal)
                ? ScriptFileSuffix
                : string.Equals(journal, ToolApprovalJournals.Command, StringComparison.Ordinal) ? CommandFileSuffix : McpFileSuffix;
            return moment.ToUniversalTime().ToString("yyyyMM", CultureInfo.InvariantCulture) + suffix;
        }

        /// <summary>
        /// Serializes one entry as a JSON line.
        /// </summary>
        internal static string BuildLine(ToolApprovalJournalEntry entry, DateTime timestamp, string solutionDirectory)
        {
            if (entry == null)
                throw new ArgumentNullException(nameof(entry));

            var fields = new Dictionary<string, object>
            {
                { TimestampField, timestamp.ToUniversalTime().ToString(UsageRecordSerializer.TimestampFormat, CultureInfo.InvariantCulture) },
                { SolutionDirField, solutionDirectory },
                { ChatSessionIdField, entry.ChatSessionId },
                { ServerField, entry.ServerName },
                { ToolField, entry.ToolName },
                { ModeField, entry.Mode },
                { DecisionField, entry.Decision },
                { ArgsField, ParseArguments(entry.ArgumentsJson) }
            };

            if (entry.CodeSha256 != null)
                fields[CodeSha256Field] = entry.CodeSha256;

            return JsonConvert.SerializeObject(fields) + Environment.NewLine;
        }

        /// <summary>
        /// Arguments of the entry as JSON, with a string shaped like a date left as it is. A broken payload is
        /// written as its raw text, so the line keeps the evidence instead of losing the call.
        /// </summary>
        private static object ParseArguments(string argumentsJson)
        {
            if (string.IsNullOrWhiteSpace(argumentsJson))
                return null;

            try
            {
                return argumentsJson.ParseJson();
            }
            catch (JsonException)
            {
                return argumentsJson;
            }
        }

        /// <summary>
        /// Folder of the solution open at write time, or null when none is open. The folder is only a label on the line, so
        /// a provider that fails costs the label and nothing else.
        /// </summary>
        private string CurrentSolutionDirectory()
        {
            try
            {
                string directory = _solutionDirectory();

                return string.IsNullOrWhiteSpace(directory) ? null : directory;
            }
            catch (Exception ex)
            {
                InternalLogger.Warn("ToolApprovalJournal: failed to read the solution folder", ex);
                return null;
            }
        }
    }
}
