using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Core.Common;
using LMLocal.Core.Models;
using Newtonsoft.Json.Linq;

namespace LMLocal.Infrastructure.Persistence
{
    /// <summary>
    /// Moves the hourly chat logs of earlier versions into one file per session, laid out by solution folder and month.
    /// </summary>
    internal sealed class ChatHistoryMigration
    {
        private const string OldFolderName = "ChatHistory_Old";
        private const string LockFileName = "migration.lock";
        private const string DoneMarkerName = "migration.done";
        private const string DefaultTabId = "main";
        private const int LockRetryDelayMs = 100;

        private readonly string _historyDir;
        private readonly IFileSystem _fileSystem;

        internal ChatHistoryMigration(string historyDir, IFileSystem fileSystem)
        {
            if (string.IsNullOrWhiteSpace(historyDir)) throw new ArgumentNullException(nameof(historyDir));
            _historyDir = historyDir;
            _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
        }

        /// <summary>Folder the migrated hourly logs are parked in, next to the history root.</summary>
        internal string OldFolderPath => Path.Combine(Path.GetDirectoryName(_historyDir.TrimEnd('\\', '/')) ?? _historyDir, OldFolderName);

        private string DoneMarkerPath => Path.Combine(_historyDir, DoneMarkerName);

        /// <summary>
        /// True while the history root still holds hourly log files of an earlier version, or the marker of a run whose parking was cut short; session files live in subfolders, so the root alone is checked.
        /// </summary>
        internal bool IsNeeded()
        {
            return HourlyFileNames().Any() || _fileSystem.FileExists(DoneMarkerPath);
        }

        /// <summary>
        /// Migrates every hourly log file, holding <c>migration.lock</c> so that only one window of one Visual Studio does it.
        /// The hourly files are parked only after every session file is written, and <c>migration.done</c> marks that point: a run cut short before it is repeated from the start, a run cut short while parking only parks the rest, so a session file is never rewritten from part of its lines.
        /// </summary>
        internal async Task<ChatHistoryImportResult> RunAsync(CancellationToken cancellationToken = default)
        {
            if (!IsNeeded())
                return ChatHistoryImportResult.Nothing();

            using (await AcquireLockAsync(cancellationToken).ConfigureAwait(false))
            {
                if (!IsNeeded())
                    return ChatHistoryImportResult.Nothing();

                return await MigrateAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Writes the session files unless an earlier run already did, then parks the hourly files; a failed write leaves every hourly file in place for the next try.
        /// </summary>
        private async Task<ChatHistoryImportResult> MigrateAsync(CancellationToken cancellationToken)
        {
            int imported = 0;

            if (!_fileSystem.FileExists(DoneMarkerPath))
            {
                int? written = await WriteSessionFilesAsync(cancellationToken).ConfigureAwait(false);

                if (written == null)
                {
                    InternalLogger.Error("Chat history import did not finish; the hourly logs stay in place and the import can be tried again");
                    return ChatHistoryImportResult.Failed("the old log files could not be read or the session files could not be written");
                }

                imported = written.Value;

                await _fileSystem.WriteAllBytesAsync(DoneMarkerPath, Array.Empty<byte>(), cancellationToken).ConfigureAwait(false);
            }

            bool allParked = ParkHourlyFiles();

            if (allParked)
                _fileSystem.Delete(DoneMarkerPath);

            if (imported == 0 && allParked)
                return ChatHistoryImportResult.Nothing();

            return ChatHistoryImportResult.Done(imported, oldLogsLeft: !allParked);
        }

        /// <summary>
        /// Reads the hourly files one at a time, from the oldest to the newest, and appends the lines of each session to its <c>.tmp</c> file, so only one hourly file is held in memory.
        /// When every hourly file is read, each <c>.tmp</c> replaces its session file, which gets the time of its last line as its write time; the count of the written sessions, or null when any file could not be read or written.
        /// </summary>
        private async Task<int?> WriteSessionFilesAsync(CancellationToken cancellationToken)
        {
            var sessions = new Dictionary<string, MigratedSession>(StringComparer.Ordinal);

            foreach (string hourlyPath in HourlyFileNames())
            {
                cancellationToken.ThrowIfCancellationRequested();

                var linesBySession = new Dictionary<string, StringBuilder>(StringComparer.Ordinal);

                try
                {
                    await _fileSystem.ReadLinesAsync(hourlyPath, (lineNumber, line) =>
                    {
                        string sessionId = TakeMessageLine(line, sessions, out DateTime timestamp);

                        if (sessionId == null)
                            return;

                        if (!linesBySession.TryGetValue(sessionId, out StringBuilder lines))
                        {
                            lines = new StringBuilder();
                            linesBySession.Add(sessionId, lines);
                        }

                        lines.Append(line).Append(Environment.NewLine);

                        MigratedSession session = sessions[sessionId];
                        if (timestamp > session.LastUtc)
                            session.LastUtc = timestamp;
                    }, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (!(ex is OperationCanceledException))
                {
                    InternalLogger.Error($"Failed to read the hourly chat log '{hourlyPath}' for migration", ex);
                    return null;
                }

                foreach (var pair in linesBySession)
                {
                    MigratedSession session = sessions[pair.Key];

                    try
                    {
                        await AppendToTemporaryFileAsync(session, pair.Value.ToString(), cancellationToken).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (!(ex is OperationCanceledException))
                    {
                        InternalLogger.Error($"Failed to write chat session '{session.SessionId}' during migration", ex);
                        return null;
                    }
                }
            }

            foreach (MigratedSession session in sessions.Values)
            {
                cancellationToken.ThrowIfCancellationRequested();

                try
                {
                    _fileSystem.ReplaceOrCreate(session.TemporaryPath, session.FilePath);

                    if (session.LastUtc != DateTime.MinValue)
                        File.SetLastWriteTimeUtc(session.FilePath, session.LastUtc);
                }
                catch (Exception ex) when (!(ex is OperationCanceledException))
                {
                    InternalLogger.Error($"Failed to finish chat session '{session.SessionId}' during migration", ex);
                    return null;
                }
            }

            return sessions.Count;
        }

        /// <summary>
        /// The session id of a message line, registering the session on its first line; null for session_start lines, other entries and lines that do not parse.
        /// </summary>
        private string TakeMessageLine(string line, Dictionary<string, MigratedSession> sessions, out DateTime timestamp)
        {
            timestamp = DateTime.MinValue;

            if (string.IsNullOrWhiteSpace(line))
                return null;

            JObject obj;
            try
            {
                obj = ChatLogSerializer.ParseLine(line);
            }
            catch
            {
                return null;
            }

            if (!ChatLogSerializer.IsMessage(obj))
                return null;

            string sessionId = obj.Value<string>("session_id");
            if (string.IsNullOrWhiteSpace(sessionId))
                return null;

            timestamp = ChatLogSerializer.ParseTimestamp(obj);

            if (!sessions.ContainsKey(sessionId))
                sessions.Add(sessionId, MigratedSession.FromFirstMessage(sessionId, obj, _historyDir));

            return sessionId;
        }

        /// <summary>
        /// Appends the lines of one hourly file to the <c>.tmp</c> file of the session; the first append of this run starts the file over with the session header, so a <c>.tmp</c> left by an interrupted run is replaced.
        /// </summary>
        private async Task AppendToTemporaryFileAsync(MigratedSession session, string lines, CancellationToken cancellationToken)
        {
            if (!session.Started)
            {
                _fileSystem.EnsureDirectoryExistsForFile(session.FilePath);

                DateTime created = session.CreatedUtc == DateTime.MinValue ? DateTime.UtcNow : session.CreatedUtc;
                string header = ChatLogSerializer.BuildSessionStartMarker(session.SessionId, created, session.Solution, null, DefaultTabId);

                await _fileSystem.WriteAllBytesAsync(session.TemporaryPath, Encoding.UTF8.GetBytes(header + lines), cancellationToken).ConfigureAwait(false);
                session.Started = true;
                return;
            }

            await _fileSystem.AppendAllBytesAsync(session.TemporaryPath, Encoding.UTF8.GetBytes(lines), cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// Moves the hourly files out of the history root; the old folder is created next to it. True when none is left.
        /// </summary>
        private bool ParkHourlyFiles()
        {
            try
            {
                _fileSystem.CreateDirectory(OldFolderPath);
            }
            catch (Exception ex)
            {
                InternalLogger.Error($"Failed to create the folder for the old chat logs '{OldFolderPath}'", ex);
                return false;
            }

            bool allMoved = true;

            foreach (string filePath in HourlyFileNames())
            {
                try
                {
                    string destination = Path.Combine(OldFolderPath, Path.GetFileName(filePath));

                    if (_fileSystem.FileExists(destination))
                        _fileSystem.Delete(destination);

                    _fileSystem.Move(filePath, destination);
                }
                catch (Exception ex)
                {
                    InternalLogger.Error($"Failed to move the hourly chat log '{filePath}' to '{OldFolderPath}'", ex);
                    allMoved = false;
                }
            }

            return allMoved;
        }

        /// <summary>
        /// Names of the hourly log files still in the history root, oldest first; their fallback files carry a suffix and sort with them.
        /// </summary>
        private List<string> HourlyFileNames()
        {
            string[] files = _fileSystem.GetFiles(_historyDir, "*.jsonl") ?? Array.Empty<string>();

            return files
                .Where(path => IsHourlyFileName(Path.GetFileName(path)))
                .OrderBy(path => Path.GetFileName(path), StringComparer.Ordinal)
                .ToList();
        }

        /// <summary>
        /// True for names built by the earlier versions: yyyyMMdd_HH_label.jsonl and its fallback yyyyMMdd_HH_label_&lt;guid&gt;.jsonl.
        /// </summary>
        internal static bool IsHourlyFileName(string fileName)
        {
            if (string.IsNullOrEmpty(fileName) || !fileName.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase))
                return false;

            if (fileName.Length < 8 + 1 + 2 + 1 + ".jsonl".Length)
                return false;

            for (int i = 0; i < 8; i++)
            {
                if (!char.IsDigit(fileName[i]))
                    return false;
            }

            return fileName[8] == '_' && char.IsDigit(fileName[9]) && char.IsDigit(fileName[10]) && fileName[11] == '_';
        }

        /// <summary>
        /// Waits for the migration lock of another window; the wait is only bounded by cancellation.
        /// </summary>
        private async Task<IDisposable> AcquireLockAsync(CancellationToken cancellationToken)
        {
            string lockPath = Path.Combine(_historyDir, LockFileName);
            _fileSystem.CreateDirectory(_historyDir);

            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();

                try
                {
                    return new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                }
                catch (IOException)
                {
                    await Task.Delay(LockRetryDelayMs, cancellationToken).ConfigureAwait(false);
                }
            }
        }

        /// <summary>
        /// A session being migrated: where its file goes, what its header says, and the time of its newest line.
        /// </summary>
        private sealed class MigratedSession
        {
            public string SessionId { get; private set; }

            public string Solution { get; private set; }

            public DateTime CreatedUtc { get; private set; }

            public string FilePath { get; private set; }

            public string TemporaryPath => FilePath + ".tmp";

            /// <summary>True once this run has started the <c>.tmp</c> file with the session header.</summary>
            public bool Started { get; set; }

            /// <summary>Time of the newest line, given to the session file as its write time.</summary>
            public DateTime LastUtc { get; set; } = DateTime.MinValue;

            /// <summary>
            /// Reads the solution and the time off the first logged message: the header names the solution file when the message recorded one, the folder otherwise; the folder is the hash of the solution folder and the month is the month of the message.
            /// </summary>
            public static MigratedSession FromFirstMessage(string sessionId, JObject obj, string historyDir)
            {
                string solutionFile = obj.Value<string>("solution_file");
                string solutionDir = obj.Value<string>("solution_dir");

                string solution = string.IsNullOrEmpty(solutionFile) ? solutionDir : solutionFile;
                DateTime created = ChatLogSerializer.ParseTimestamp(obj);

                string solutionKey = string.IsNullOrWhiteSpace(solutionDir)
                    ? ChatLogConstants.NoSolutionKey
                    : SolutionHash.ComputeFolderName(solutionDir);

                if (string.IsNullOrEmpty(solutionKey))
                    solutionKey = ChatLogConstants.NoSolutionKey;

                DateTime monthSource = created == DateTime.MinValue ? DateTime.UtcNow : created;

                return new MigratedSession
                {
                    SessionId = sessionId,
                    Solution = string.IsNullOrEmpty(solution) ? null : solution,
                    CreatedUtc = created,
                    FilePath = Path.Combine(historyDir, solutionKey, monthSource.ToString("yyyyMM"), sessionId + ".jsonl")
                };
            }
        }
    }
}
