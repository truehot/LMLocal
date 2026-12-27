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
    internal class ChatPersistenceService : IChatPersistenceService, IDisposable
    {
        /// <summary>Role of the message that opens a chat: every chat starts with the user's request.</summary>
        private const string UserRole = "user";

        /// <summary>Role of the message that answers a chat.</summary>
        private const string AssistantRole = "assistant";

        /// <summary>Tab that starts a session; the window is not split into tabs yet.</summary>
        private const string DefaultTabId = "main";

        private readonly string _chatHistoryDir;
        private readonly IFileSystem _fileSystem;
        private readonly ISettingsManager _settingsManager;
        private readonly SemaphoreSlim _writeSemaphore = new SemaphoreSlim(1, 1);
        private readonly IFileLockManager _fileLockManager;
        private readonly Func<WorkspaceInfo> _workspace;
        private readonly Func<string> _vsKey;
        private readonly bool _hourlyLayout;
        private readonly ChatHistoryMigration _migration;

        /// <summary>
        /// Identifies the current chat session. Regenerated at every session boundary.
        /// </summary>
        private Guid _currentSessionId;
        private int _sessionVersion;

        /// <summary>
        /// Open handle of the session file of the current session; null until its first message creates the file.
        /// </summary>
        private ChatSessionFile _currentFile;

        /// <summary>
        /// Path of the session file of the current session; null while the session has written nothing yet.
        /// </summary>
        private string _currentFilePath;

        /// <summary>
        /// Folder key of the solution the current session was started in; null while a new chat has no message yet.
        /// </summary>
        private string _currentSessionSolutionKey;

        /// <summary>
        /// Solution path that the session_start line of the current session records; remembered with the folder key, so a later message cannot change it.
        /// </summary>
        private string _currentSessionSolutionPath;

        /// <summary>
        /// True when the messages of the current session are not on disk: its file could not be opened, a write failed, or messages arrived while chat logging was off.
        /// </summary>
        private bool _sessionUnsaved;

        /// <summary>
        /// Id of the session currently being written or loaded (the live session). Read-only.
        /// </summary>
        public Guid? CurrentSessionId => _currentSessionId;

        public int SessionVersion => Volatile.Read(ref _sessionVersion);

        /// <summary>
        /// Folder key of the solution the current session was started in; null while a new chat has no message yet.
        /// </summary>
        public string CurrentSessionSolutionKey => _currentSessionSolutionKey;

        /// <summary>
        /// True when the chat on screen is not on disk (its file could not be opened, a write failed, or messages arrived while chat logging was off), so nothing is written until the whole chat is started again; always false while chat logging is off.
        /// </summary>
        public bool IsSessionUnsaved => _sessionUnsaved && _settingsManager?.Current?.EnableChatLogging == true;

        /// <summary>
        /// Solution open in Visual Studio: the folder its sessions are stored in and the name and path a session of it records; null when no solution is open.
        /// </summary>
        public SolutionListing CurrentSolution
        {
            get
            {
                var workspace = CurrentWorkspace();
                string directory = workspace?.RootDirectory ?? string.Empty;
                string key = SolutionFolderKey(directory);

                if (key.Length == 0)
                    return null;

                string path = SolutionPathOf(workspace);

                return new SolutionListing
                {
                    Key = key,
                    Name = SolutionNameOf(path, directory),
                    Path = string.IsNullOrWhiteSpace(path) ? directory : path
                };
            }
        }

        /// <summary>
        /// Folder that holds the sessions of the open solution; the same hash names the snapshot folder of that solution.
        /// </summary>
        public string CurrentSolutionKey => WorkspaceKeyOf(CurrentWorkspace());

        /// <summary>Name of the history folder of a workspace; the shared folder when nothing is open.</summary>
        private static string WorkspaceKeyOf(WorkspaceInfo workspace)
        {
            string key = SolutionFolderKey(workspace?.RootDirectory);

            return key.Length == 0 ? ChatLogConstants.NoSolutionKey : key;
        }

        /// <summary>
        /// Name of the history folder of a solution folder; empty when no solution is open.
        /// </summary>
        private static string SolutionFolderKey(string directory)
        {
            return string.IsNullOrWhiteSpace(directory) ? string.Empty : SolutionHash.ComputeFolderName(directory);
        }

        /// <summary>
        /// Creates a persistence service bound to the configured local chat history directory.
        /// </summary>
        public ChatPersistenceService(ISettingsManager settingsManager, IFileSystem fileSystem)
            : this(settingsManager, fileSystem, null, FileLockManager.Shared)
        {
        }

        /// <summary>
        /// Creates a persistence service bound to an explicit directory.
        /// </summary>
        public ChatPersistenceService(ISettingsManager settingsManager, IFileSystem fileSystem, string explicitDirectory, Func<WorkspaceInfo> workspace = null, Func<string> vsKey = null)
            : this(settingsManager, fileSystem, explicitDirectory, FileLockManager.Shared, workspace, vsKey)
        {
        }

        /// <summary>
        /// Creates a persistence service bound to the configured local chat history directory, using the supplied process-wide file lock manager to serialize appends to the hourly log files.
        /// </summary>
        public ChatPersistenceService(ISettingsManager settingsManager, IFileSystem fileSystem, IFileLockManager fileLockManager, Func<WorkspaceInfo> workspace = null, Func<string> vsKey = null)
            : this(settingsManager, fileSystem, null, fileLockManager, workspace, vsKey)
        {
        }

        /// <summary>
        /// Creates a persistence service. <paramref name="workspace"/> returns the workspace open at the moment a session file is created: its root names the folder of sessions and its solution file is recorded as the solution of a new session; without it a session records none. <paramref name="vsKey"/> is recorded as the Visual Studio installation that started the session. <paramref name="hourlyLayout"/> keeps the hourly files of the subagent logs instead of one file per session.
        /// </summary>
        public ChatPersistenceService(ISettingsManager settingsManager, IFileSystem fileSystem, string explicitDirectory, IFileLockManager fileLockManager, Func<WorkspaceInfo> workspace = null, Func<string> vsKey = null, bool hourlyLayout = false)
        {
            _settingsManager = settingsManager ?? throw new ArgumentNullException(nameof(settingsManager));
            _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
            _fileLockManager = fileLockManager ?? throw new ArgumentNullException(nameof(fileLockManager));
            _workspace = workspace;
            _vsKey = vsKey;
            _hourlyLayout = hourlyLayout;

            _chatHistoryDir = string.IsNullOrWhiteSpace(explicitDirectory)
                ? Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    _settingsManager.LocalAppDataFolder,
                    _settingsManager.ChatHistoryFolder
                )
                : explicitDirectory;
            _fileSystem.CreateDirectory(_chatHistoryDir);

            _migration = new ChatHistoryMigration(_chatHistoryDir, _fileSystem);
            _currentSessionId = Guid.NewGuid();
        }

        /// <summary>
        /// Appends a single chat message line (JSON) for the current session.
        /// </summary>
        public async Task SaveLastMessageAsync(ChatMessage message, CancellationToken cancellationToken = default)
        {
            if (message == null)
                return;

            await _writeSemaphore.WaitAsync(cancellationToken).ConfigureAwait(false);

            try
            {
                RememberSessionSolution();

                if (_settingsManager?.Current?.EnableChatLogging != true)
                {
                    if (!_hourlyLayout)
                        _sessionUnsaved = true;

                    return;
                }

                if (_sessionUnsaved)
                    return;

                await AppendMessagesAsync(new[] { message }, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                InternalLogger.Error("Failed to save chat message history", ex);

                if (_hourlyLayout)
                    await TryFallbackSaveAsync(message, _currentSessionId, cancellationToken).ConfigureAwait(false);
                else
                    _sessionUnsaved = true;
            }
            finally
            {
                _writeSemaphore.Release();
            }
        }

        /// <summary>
        /// Appends multiple chat message lines in a single write, acquiring the write semaphore once.
        /// </summary>
        public async Task SaveMessagesAsync(IEnumerable<ChatMessage> messages, CancellationToken cancellationToken = default)
        {
            if (messages == null)
                return;

            var list = messages.Where(m => m != null).ToList();

            if (list.Count == 0)
                return;

            await _writeSemaphore.WaitAsync(cancellationToken).ConfigureAwait(false);

            try
            {
                RememberSessionSolution();

                if (_settingsManager?.Current?.EnableChatLogging != true)
                {
                    if (!_hourlyLayout)
                        _sessionUnsaved = true;

                    return;
                }

                if (_sessionUnsaved)
                    return;

                await AppendMessagesAsync(list, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                InternalLogger.Error("Failed to batch-save chat messages", ex);

                if (_hourlyLayout)
                {
                    foreach (var message in list)
                        await TryFallbackSaveAsync(message, _currentSessionId, cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    _sessionUnsaved = true;
                }
            }
            finally
            {
                _writeSemaphore.Release();
            }
        }

        private void SetCurrentSession(Guid sessionId)
        {
            if (_currentSessionId == sessionId)
                return;

            _currentSessionId = sessionId;
            Interlocked.Increment(ref _sessionVersion);
        }

        /// <summary>
        /// Closes the file of the current session and rotates the session id; the next message opens the file of the new session.
        /// </summary>
        public async Task MarkNewSessionAsync(CancellationToken cancellationToken = default)
        {
            await _writeSemaphore.WaitAsync(cancellationToken).ConfigureAwait(false);

            try
            {
                CloseCurrentFile();
                SetCurrentSession(Guid.NewGuid());
                ForgetSessionSolution();

                if (!_hourlyLayout || _settingsManager?.Current?.EnableChatLogging != true)
                    return;

                string marker = ChatLogSerializer.BuildSessionStartMarker(_currentSessionId.ToString(), DateTime.UtcNow, null, null, DefaultTabId);
                await AppendHourlyAsync(marker, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                InternalLogger.Error("Failed to write the session_start line of a new chat session", ex);
            }
            finally
            {
                _writeSemaphore.Release();
            }
        }

        /// <summary>
        /// Starts a new session and writes its session_start line together with the supplied messages as a single append, under one semaphore acquisition and one session ID rotation; with <paramref name="sameChat"/> a chat takes the next session in the folder it was started in, including a chat started without a solution, even while another solution or none is open, and even when no message is left; a chat that is not on disk goes into the open solution instead.
        /// </summary>
        public async Task<bool> StartSessionWithMessagesAsync(IReadOnlyList<ChatMessage> messages, bool sameChat = false, CancellationToken cancellationToken = default)
        {
            return await StartSessionCoreAsync(messages, sameChat, null, cancellationToken).ConfigureAwait(false) == true;
        }

        /// <summary>
        /// Starts a new session with a copy of messages read for the solution <paramref name="solutionKey"/>; false, with the current session left as it is, when that solution is no longer the open one.
        /// </summary>
        public async Task<bool> TryStartCopyAsync(IReadOnlyList<ChatMessage> messages, string solutionKey, CancellationToken cancellationToken = default)
        {
            return await StartSessionCoreAsync(messages, false, solutionKey, cancellationToken).ConfigureAwait(false) != null;
        }

        /// <summary>
        /// Starts a new session: true when it was written, false when it was not (chat logging is off or the file failed), and null, with nothing changed, when <paramref name="expectedSolutionKey"/> is given and another solution is open.
        /// </summary>
        private async Task<bool?> StartSessionCoreAsync(IReadOnlyList<ChatMessage> messages, bool sameChat, string expectedSolutionKey, CancellationToken cancellationToken)
        {
            var validMessages = messages?.Where(message => message != null).ToList() ?? new List<ChatMessage>();

            await _writeSemaphore.WaitAsync(cancellationToken).ConfigureAwait(false);

            try
            {
                string previousKey = _currentSessionSolutionKey;
                string previousPath = _currentSessionSolutionPath;
                var workspace = CurrentWorkspace();
                string openPath = SolutionPathOf(workspace);
                string openKey = WorkspaceKeyOf(workspace);
                bool movesToOpenSolution = _sessionUnsaved && openKey != ChatLogConstants.NoSolutionKey;
                bool sameChatFolder = sameChat && previousKey != null && !movesToOpenSolution;

                // Checked under the semaphore: the solution may change while this call waits for an earlier write.
                if (expectedSolutionKey != null && !string.Equals(openKey, expectedSolutionKey, StringComparison.OrdinalIgnoreCase))
                    return null;

                CloseCurrentFile();
                SetCurrentSession(Guid.NewGuid());

                bool hasMessages = validMessages.Count > 0;
                string sessionKey = sameChatFolder ? previousKey : hasMessages ? openKey : null;
                string sessionPath = sameChatFolder ? previousPath : hasMessages ? openPath : null;

                _currentSessionSolutionKey = sessionKey;
                _currentSessionSolutionPath = sessionPath;
                _sessionUnsaved = false;

                if (_settingsManager?.Current?.EnableChatLogging != true)
                {
                    _sessionUnsaved = hasMessages && !_hourlyLayout;
                    return false;
                }

                DateTime utcNow = DateTime.UtcNow;
                string sessionId = _currentSessionId.ToString();

                if (!hasMessages && !_hourlyLayout)
                    return true;

                if (_hourlyLayout)
                {
                    var hourly = new StringBuilder(validMessages.Count * 256 + 256);
                    hourly.Append(ChatLogSerializer.BuildSessionStartMarker(sessionId, utcNow, null, null, DefaultTabId));

                    foreach (var message in validMessages)
                        hourly.Append(ChatLogSerializer.BuildMessageLine(message, sessionId, utcNow));

                    await AppendHourlyAsync(hourly.ToString(), cancellationToken).ConfigureAwait(false);
                    return true;
                }

                string filePath = BuildSessionFilePath(_currentSessionId, utcNow, sessionKey);
                ChatSessionFile file = ChatSessionFile.TryOpen(filePath, ex => InternalLogger.Error($"Failed to create the chat session file '{filePath}'", ex));

                if (file == null)
                {
                    _sessionUnsaved = true;
                    return false;
                }

                _currentFile = file;
                _currentFilePath = filePath;

                var payload = new StringBuilder(validMessages.Count * 256 + 256);
                payload.Append(ChatLogSerializer.BuildSessionStartMarker(sessionId, utcNow, sessionPath ?? string.Empty, CurrentVsKeyCore(), DefaultTabId));

                foreach (var message in validMessages)
                    payload.Append(ChatLogSerializer.BuildMessageLine(message, sessionId, utcNow));

                if (await WriteToSessionFileAsync(payload.ToString(), cancellationToken).ConfigureAwait(false))
                    return true;

                CloseCurrentFile();
                _sessionUnsaved = true;
                return false;
            }
            catch (Exception ex)
            {
                InternalLogger.Error("Failed to start chat session with messages", ex);

                if (!_hourlyLayout)
                {
                    CloseCurrentFile();
                    _sessionUnsaved = validMessages.Count > 0;
                }

                return false;
            }
            finally
            {
                _writeSemaphore.Release();
            }
        }

        /// <summary>
        /// Reads the messages of one session file on a pool thread, and with <paramref name="continueSession"/> takes the file over and keeps writing into it under its own id; a session another window holds is not continued and gives no messages.
        /// </summary>
        public Task<List<ChatMessage>> LoadSessionByIdAsync(string sessionId, bool continueSession = false, CancellationToken cancellationToken = default)
        {
            return Task.Run(() => LoadSessionByIdCoreAsync(sessionId, continueSession, cancellationToken), cancellationToken);
        }

        private async Task<List<ChatMessage>> LoadSessionByIdCoreAsync(string sessionId, bool continueSession, CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(sessionId))
                return new List<ChatMessage>();

            string filePath = FindSessionFilePath(sessionId);

            return filePath == null
                ? new List<ChatMessage>()
                : await LoadSessionFileAsync(sessionId, filePath, continueSession, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// Reads the messages of a listed session on a pool thread from the path the listing gave, so no folder is searched for it again.
        /// </summary>
        public Task<List<ChatMessage>> LoadSessionAsync(ChatSessionInfo session, bool continueSession = false, CancellationToken cancellationToken = default)
        {
            if (session == null || string.IsNullOrWhiteSpace(session.FilePath))
                return Task.FromResult(new List<ChatMessage>());

            string sessionId = string.IsNullOrWhiteSpace(session.SessionId)
                ? Path.GetFileNameWithoutExtension(session.FilePath)
                : session.SessionId;

            return Task.Run(() => LoadSessionFileAsync(sessionId, session.FilePath, continueSession, cancellationToken), cancellationToken);
        }

        /// <summary>
        /// Messages of one session file; with <paramref name="continueSession"/> the session is taken over under its own id, and another window holding the file gives no messages. A file that cannot be read to its end gives none either, so a part of a chat is never taken for the whole.
        /// </summary>
        private async Task<List<ChatMessage>> LoadSessionFileAsync(string sessionId, string filePath, bool continueSession, CancellationToken cancellationToken)
        {
            var messages = new List<ChatMessage>();
            string firstLine = null;

            try
            {
                await _fileSystem.ReadLinesAsync(filePath, (lineNumber, line) =>
                {
                    if (firstLine == null)
                        firstLine = line;

                    ChatMessage message = ParseMessageLine(line);
                    if (message != null)
                        messages.Add(message);
                }, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                InternalLogger.Error($"Error reading the chat session file '{filePath}'", ex);
                return new List<ChatMessage>();
            }

            if (!continueSession || !HasConversation(messages))
                return messages;

            if (!Guid.TryParse(sessionId, out Guid parsed)
                || !await TryContinueSessionAsync(parsed, filePath, ParseHeaderLine(firstLine), cancellationToken).ConfigureAwait(false))
            {
                return new List<ChatMessage>();
            }

            return messages;
        }

        /// <summary>
        /// Session files of one solution folder, newest write first, read on a pool thread; the files themselves are not opened, so the listing knows only their names and write times.
        /// </summary>
        public Task<List<ChatSessionInfo>> ListSessionsAsync(string solutionKey, CancellationToken cancellationToken = default)
        {
            return Task.Run(() => ListSessionsCore(solutionKey, cancellationToken), cancellationToken);
        }

        private List<ChatSessionInfo> ListSessionsCore(string solutionKey, CancellationToken cancellationToken)
        {
            var sessions = new List<ChatSessionInfo>();

            foreach (string keyFolder in SolutionFolders(solutionKey))
            {
                foreach (string monthFolder in MonthFolders(keyFolder))
                {
                    foreach (string filePath in _fileSystem.GetFiles(monthFolder, "*.jsonl") ?? Array.Empty<string>())
                    {
                        cancellationToken.ThrowIfCancellationRequested();

                        sessions.Add(SessionFileInfo(filePath));
                    }
                }
            }

            return sessions
                .OrderByDescending(info => info.Updated)
                .ThenByDescending(info => info.SessionId, StringComparer.Ordinal)
                .ToList();
        }

        /// <summary>
        /// Fills the header of one listed session from the first line of its file; false when that line is not a readable session_start line.
        /// </summary>
        public Task<bool> ReadSessionHeaderAsync(ChatSessionInfo session, CancellationToken cancellationToken = default)
        {
            if (session == null || string.IsNullOrWhiteSpace(session.FilePath))
                return Task.FromResult(false);

            return Task.Run(() => ReadSessionHeaderCoreAsync(session, cancellationToken), cancellationToken);
        }

        private async Task<bool> ReadSessionHeaderCoreAsync(ChatSessionInfo session, CancellationToken cancellationToken)
        {
            string firstLine;

            try
            {
                firstLine = await _fileSystem.ReadFirstLineAsync(session.FilePath, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                InternalLogger.Error($"Error reading the header of the chat session file '{session.FilePath}'", ex);
                return false;
            }

            ChatSessionInfo header = ParseHeaderLine(firstLine);

            if (header == null)
                return false;

            session.Solution = header.Solution;
            session.Vs = header.Vs;
            session.TabId = header.TabId;
            session.Created = header.Created;

            return true;
        }

        /// <summary>
        /// The header a session_start line describes, or null when the line is not a readable one.
        /// </summary>
        private static ChatSessionInfo ParseHeaderLine(string line)
        {
            if (string.IsNullOrWhiteSpace(line))
                return null;

            try
            {
                return ChatLogSerializer.ParseSessionStart(ChatLogSerializer.ParseLine(line));
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// True when another window holds the file of that session.
        /// </summary>
        public bool IsSessionTaken(string sessionId)
        {
            if (string.IsNullOrWhiteSpace(sessionId))
                return false;

            return IsSessionFileTaken(sessionId, FindSessionFilePath(sessionId));
        }

        /// <summary>
        /// True when another window holds the file of a listed session; the path of the listing is used as it is.
        /// </summary>
        public bool IsSessionTaken(ChatSessionInfo session)
        {
            if (session == null || string.IsNullOrWhiteSpace(session.SessionId))
                return false;

            return IsSessionFileTaken(session.SessionId, session.FilePath);
        }

        private bool IsSessionFileTaken(string sessionId, string filePath)
        {
            if (Guid.TryParse(sessionId, out Guid parsed) && parsed == _currentSessionId)
                return false;

            return filePath != null && ChatSessionFile.IsTaken(filePath);
        }

        /// <summary>
        /// Header of one session, or null when no folder holds a file for it or its header does not read.
        /// </summary>
        public Task<ChatSessionInfo> FindSessionAsync(string sessionId, CancellationToken cancellationToken = default)
        {
            return Task.Run(async () =>
            {
                string filePath = FindSessionFilePath(sessionId);

                if (filePath == null)
                    return null;

                ChatSessionInfo info = SessionFileInfo(filePath);

                return await ReadSessionHeaderCoreAsync(info, cancellationToken).ConfigureAwait(false) ? info : null;
            }, cancellationToken);
        }

        /// <summary>
        /// Streams the newest session files of one solution folder on a pool thread: one file is read into memory, handed to the callback and released before the next one is opened.
        /// </summary>
        public Task ReadSessionsAsync(string solutionKey, Action<ChatSessionLog> onSession, CancellationToken cancellationToken = default)
        {
            if (onSession == null) throw new ArgumentNullException(nameof(onSession));

            return Task.Run(() => ReadSessionsCoreAsync(solutionKey, onSession, cancellationToken), cancellationToken);
        }

        /// <summary>
        /// Reads the newest <see cref="ChatLogConstants.DefaultSessionListLimit"/> session files of one solution folder with a readable header, newest write first; the file of a session that was deleted after the listing is passed over.
        /// </summary>
        private async Task ReadSessionsCoreAsync(string solutionKey, Action<ChatSessionLog> onSession, CancellationToken cancellationToken)
        {
            int headersRead = 0;

            foreach (ChatSessionInfo info in ListSessionsCore(solutionKey, cancellationToken))
            {
                if (headersRead >= ChatLogConstants.DefaultSessionListLimit)
                    break;

                cancellationToken.ThrowIfCancellationRequested();

                if (!await ReadSessionHeaderCoreAsync(info, cancellationToken).ConfigureAwait(false))
                    continue;

                headersRead++;

                var entries = new List<ChatLogEntry>();

                try
                {
                    await _fileSystem.ReadLinesAsync(info.FilePath, (lineNumber, line) =>
                    {
                        ChatMessage message = ParseMessageLine(line, out JObject obj);
                        if (message != null)
                            entries.Add(new ChatLogEntry { Message = message, TimestampUtc = ChatLogSerializer.ParseTimestamp(obj) });
                    }, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    InternalLogger.Error($"Error reading the chat session file '{info.FilePath}'", ex);
                    continue;
                }

                onSession(new ChatSessionLog
                {
                    SessionId = info.SessionId,
                    Info = info,
                    Entries = entries
                });
            }
        }

        /// <summary>
        /// Solution folders of the history on a pool thread, by name and without the one of sessions started without a solution.
        /// </summary>
        public Task<List<SolutionListing>> ListSolutionsAsync(CancellationToken cancellationToken = default)
        {
            return Task.Run(() => ListSolutionsCoreAsync(cancellationToken), cancellationToken);
        }

        /// <summary>
        /// Every solution folder that holds a session with a readable header, named after the newest of its sessions.
        /// </summary>
        private async Task<List<SolutionListing>> ListSolutionsCoreAsync(CancellationToken cancellationToken)
        {
            var solutions = new List<SolutionListing>();

            foreach (string keyFolder in SolutionFolders(null))
            {
                cancellationToken.ThrowIfCancellationRequested();

                string key = Path.GetFileName(keyFolder);

                if (string.IsNullOrEmpty(key) || string.Equals(key, ChatLogConstants.NoSolutionKey, StringComparison.OrdinalIgnoreCase))
                    continue;

                SolutionListing listing = await NewestSolutionAsync(key, cancellationToken).ConfigureAwait(false);

                if (listing != null)
                    solutions.Add(listing);
            }

            return solutions
                .OrderBy(solution => solution.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        /// <summary>
        /// Name and path recorded by the newest session of one solution folder whose header reads; null when no file of the folder starts a session.
        /// </summary>
        private async Task<SolutionListing> NewestSolutionAsync(string key, CancellationToken cancellationToken)
        {
            foreach (ChatSessionInfo info in ListSessionsCore(key, cancellationToken))
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (!await ReadSessionHeaderCoreAsync(info, cancellationToken).ConfigureAwait(false))
                    continue;

                string path = info.Solution;

                return new SolutionListing
                {
                    Key = key,
                    Name = string.IsNullOrWhiteSpace(path) ? key : SolutionNameOf(path, key),
                    Path = string.IsNullOrWhiteSpace(path) ? key : path
                };
            }

            return null;
        }

        /// <summary>
        /// Streams the archived chats newest first on a pool thread: reads one session file at a time from its end and hands a chat over as soon as its user request is reached, so only the chats still being assembled stay in memory. A false answer from the callback stops the reading at once, and the chats still being assembled are not handed over.
        /// </summary>
        public Task ReadChatsAsync(string solutionKey, string skipSessionId, Func<ChatLog, bool> onChat, CancellationToken cancellationToken = default)
        {
            if (onChat == null) throw new ArgumentNullException(nameof(onChat));

            return Task.Run(() => ReadChatsCoreAsync(solutionKey, skipSessionId, onChat, cancellationToken), cancellationToken);
        }

        /// <summary>
        /// Reads the newest <see cref="ChatLogConstants.MaxSessionsToRead"/> session files of one solution folder with a readable header, from the newest write to the oldest; a file with an unreadable header is passed over and the next one is read instead.
        /// </summary>
        private async Task ReadChatsCoreAsync(string solutionKey, string skipSessionId, Func<ChatLog, bool> onChat, CancellationToken cancellationToken)
        {
            var pending = new Dictionary<string, PendingChat>(StringComparer.Ordinal);
            int sessionsRead = 0;

            foreach (ChatSessionInfo info in ListSessionsCore(solutionKey, cancellationToken))
            {
                if (sessionsRead >= ChatLogConstants.MaxSessionsToRead)
                    break;

                cancellationToken.ThrowIfCancellationRequested();

                if (string.Equals(info.SessionId, skipSessionId, StringComparison.Ordinal))
                    continue;

                if (!await ReadSessionHeaderCoreAsync(info, cancellationToken).ConfigureAwait(false))
                    continue;

                sessionsRead++;

                List<string> lines;
                try
                {
                    lines = await ReadRawLinesAsync(info.FilePath, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (FileNotFoundException)
                {
                    InternalLogger.Info($"Chat session file '{info.FilePath}' was deleted after the listing; skipped.");
                    continue;
                }
                catch (Exception ex)
                {
                    InternalLogger.Error($"Error reading the chat session file '{info.FilePath}'", ex);
                    continue;
                }

                for (int i = lines.Count - 1; i >= 0; i--)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    JObject obj;
                    try { obj = ChatLogSerializer.ParseLine(lines[i]); }
                    catch { continue; }

                    string sessionId = obj.Value<string>("session_id");
                    if (string.IsNullOrEmpty(sessionId)) continue;

                    if (ChatLogSerializer.IsSessionStart(obj))
                    {
                        if (!CompletePendingChat(pending, sessionId, onChat))
                            return;

                        continue;
                    }

                    var message = ChatLogSerializer.ParseChatMessage(obj);
                    if (message == null) continue;

                    if (!pending.TryGetValue(sessionId, out PendingChat chat))
                    {
                        chat = new PendingChat(sessionId);
                        pending[sessionId] = chat;
                    }

                    chat.Entries.Add(new ChatLogEntry
                    {
                        Message = message,
                        TimestampUtc = ChatLogSerializer.ParseTimestamp(obj)
                    });

                    if (string.Equals(message.Role, UserRole, StringComparison.OrdinalIgnoreCase)
                        && !CompletePendingChat(pending, sessionId, onChat))
                    {
                        return;
                    }
                }
            }

            foreach (string sessionId in pending.Keys.ToList())
            {
                if (!CompletePendingChat(pending, sessionId, onChat))
                    return;
            }
        }

        public void Dispose()
        {
            CloseCurrentFile();
        }

        /// <summary>
        /// Appends the messages to the open session file, creating it with its session_start line on the first write; when they cannot be written, the session is unsaved.
        /// </summary>
        private async Task AppendMessagesAsync(IReadOnlyList<ChatMessage> messages, CancellationToken cancellationToken)
        {
            DateTime utcNow = DateTime.UtcNow;
            string sessionId = _currentSessionId.ToString();

            if (_hourlyLayout)
            {
                var hourly = new StringBuilder(messages.Count * 256);

                foreach (var message in messages)
                    hourly.Append(ChatLogSerializer.BuildMessageLine(message, sessionId, utcNow));

                await AppendHourlyAsync(hourly.ToString(), cancellationToken).ConfigureAwait(false);
                return;
            }

            ChatSessionFile file = await EnsureSessionFileAsync(utcNow, cancellationToken).ConfigureAwait(false);

            if (file == null)
            {
                _sessionUnsaved = true;
                return;
            }

            var payload = new StringBuilder(messages.Count * 256);

            foreach (var message in messages)
                payload.Append(ChatLogSerializer.BuildMessageLine(message, sessionId, utcNow));

            if (!await WriteToSessionFileAsync(payload.ToString(), cancellationToken).ConfigureAwait(false))
                _sessionUnsaved = true;
        }

        /// <summary>
        /// Writes lines to the open session file; when the write fails the file is reopened and the lines are written once more, after a line break that ends whatever part of them did reach the file. False when the lines were not written.
        /// </summary>
        private async Task<bool> WriteToSessionFileAsync(string lines, CancellationToken cancellationToken)
        {
            ChatSessionFile file = _currentFile;

            if (file == null)
                return false;

            try
            {
                await file.WriteLinesAsync(lines, cancellationToken).ConfigureAwait(false);
                return true;
            }
            catch (Exception ex) when (ex is IOException || ex is ObjectDisposedException || ex is UnauthorizedAccessException)
            {
                InternalLogger.Warn($"Failed to write to the chat session file '{file.Path}'; reopening it", ex);
            }

            file.Dispose();
            _currentFile = null;

            ChatSessionFile reopened = ChatSessionFile.TryOpen(file.Path, ex => InternalLogger.Error($"Failed to reopen the chat session file '{file.Path}'", ex));

            if (reopened == null)
                return false;

            _currentFile = reopened;

            try
            {
                await reopened.WriteLinesAsync(reopened.IsEmpty ? lines : Environment.NewLine + lines, cancellationToken).ConfigureAwait(false);
                return true;
            }
            catch (Exception ex) when (ex is IOException || ex is ObjectDisposedException || ex is UnauthorizedAccessException)
            {
                InternalLogger.Error($"Failed to write to the chat session file '{file.Path}' after reopening it; the lines are lost", ex);
                reopened.Dispose();
                _currentFile = null;
                return false;
            }
        }

        /// <summary>
        /// The open file of the current session, opened on first use; null when it is held by another window and this session therefore cannot be written.
        /// </summary>
        private async Task<ChatSessionFile> EnsureSessionFileAsync(DateTime utcNow, CancellationToken cancellationToken)
        {
            if (_currentFile != null)
                return _currentFile;

            string filePath = _currentFilePath ?? BuildSessionFilePath(_currentSessionId, utcNow, _currentSessionSolutionKey);

            ChatSessionFile file = ChatSessionFile.TryOpen(filePath, ex => InternalLogger.Error($"Failed to open the chat session file '{filePath}'", ex));

            if (file == null)
                return null;

            _currentFile = file;
            _currentFilePath = filePath;

            if (file.IsEmpty)
            {
                await WriteToSessionFileAsync(ChatLogSerializer.BuildSessionStartMarker(
                    _currentSessionId.ToString(), utcNow, _currentSessionSolutionPath ?? CurrentSolutionPath(), CurrentVsKeyCore(), DefaultTabId), cancellationToken).ConfigureAwait(false);
            }

            return _currentFile;
        }

        /// <summary>
        /// Closes the open session file; the session keeps its id and path until it is replaced.
        /// </summary>
        private void CloseCurrentFile()
        {
            var file = _currentFile;
            _currentFile = null;
            _currentFilePath = null;

            file?.Dispose();
        }

        /// <summary>
        /// Remembers the open solution as the one the current session is started in, once, before its first message is written; called under the write semaphore, so a session change that is still waiting cannot forget it afterwards.
        /// </summary>
        private void RememberSessionSolution()
        {
            if (_currentSessionSolutionKey != null)
                return;

            var workspace = CurrentWorkspace();
            _currentSessionSolutionKey = WorkspaceKeyOf(workspace);
            _currentSessionSolutionPath = SolutionPathOf(workspace);
        }

        /// <summary>
        /// Forgets the solution of the current session and the failure of its file, so the next message starts over.
        /// </summary>
        private void ForgetSessionSolution()
        {
            _currentSessionSolutionKey = null;
            _currentSessionSolutionPath = null;
            _sessionUnsaved = false;
        }

        /// <summary>
        /// Remembers the solution of a session file this window has just continued; it comes from the file, because another solution may have been opened while the file was read.
        /// </summary>
        private void AdoptContinuedSolution(string filePath, ChatSessionInfo header)
        {
            _currentSessionSolutionKey = SolutionKeyOf(filePath);
            _currentSessionSolutionPath = header != null ? header.Solution ?? string.Empty : CurrentSolutionPath();
            _sessionUnsaved = false;
        }

        /// <summary>
        /// Opens an existing session file at once and makes it the current one, so no other window can take it before this one writes; false when another window holds it.
        /// </summary>
        private async Task<bool> TryContinueSessionAsync(Guid sessionId, string filePath, ChatSessionInfo header, CancellationToken cancellationToken)
        {
            await _writeSemaphore.WaitAsync(cancellationToken).ConfigureAwait(false);

            try
            {
                if (_currentFile != null && string.Equals(_currentFile.Path, filePath, StringComparison.OrdinalIgnoreCase))
                {
                    SetCurrentSession(sessionId);
                    AdoptContinuedSolution(filePath, header);
                    return true;
                }

                ChatSessionFile file = ChatSessionFile.TryOpen(filePath, ex => InternalLogger.Info($"Chat session file '{filePath}' is held by another window; not continued. {ex.Message}"));

                if (file == null)
                    return false;

                CloseCurrentFile();
                SetCurrentSession(sessionId);
                _currentFile = file;
                _currentFilePath = filePath;
                AdoptContinuedSolution(filePath, header);
                return true;
            }
            finally
            {
                _writeSemaphore.Release();
            }
        }

        /// <summary>
        /// Path of the session file: one folder per solution, one folder per month, the id as the name.
        /// </summary>
        private string BuildSessionFilePath(Guid sessionId, DateTime utcNow, string solutionKey)
        {
            return Path.Combine(_chatHistoryDir, solutionKey ?? CurrentSolutionKey, utcNow.ToString("yyyyMM"), sessionId + ".jsonl");
        }

        /// <summary>
        /// Appends a payload to the hourly log file of the subagent logs, creating it when missing.
        /// </summary>
        private async Task AppendHourlyAsync(string payload, CancellationToken cancellationToken)
        {
            string filePath = Path.Combine(_chatHistoryDir, ChatLogSerializer.BuildFileName(DateTime.UtcNow, _settingsManager.ChatHistoryFileLabel));
            byte[] data = Encoding.UTF8.GetBytes(payload);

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

        /// <summary>
        /// Fallback save into a file of its own when the append fails: a message that reached the log is worth a stray file.
        /// </summary>
        private async Task TryFallbackSaveAsync(ChatMessage message, Guid sessionId, CancellationToken cancellationToken)
        {
            try
            {
                string baseName = ChatLogSerializer.BuildFileName(DateTime.UtcNow, _settingsManager.ChatHistoryFileLabel);
                string fileName = baseName.Replace(".jsonl", $"_{Guid.NewGuid():N}.jsonl");
                string filePath = Path.Combine(_chatHistoryDir, fileName);

                string jsonLine = ChatLogSerializer.BuildMessageLine(message, sessionId.ToString(), DateTime.UtcNow);

                await _fileSystem.WriteAllBytesAsync(filePath, Encoding.UTF8.GetBytes(jsonLine), cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                InternalLogger.Error("Failed to save chat message history", ex);
            }
        }

        /// <summary>
        /// True when the history folder still holds hourly log files of an earlier version that the user has not imported yet.
        /// </summary>
        public bool HasEarlierVersionLogs()
        {
            return !_hourlyLayout && _migration.IsNeeded();
        }

        /// <summary>
        /// Moves the hourly logs of an earlier version into session files on a pool thread, holding the lock that keeps the windows apart; the hourly files are parked only after every session file is written.
        /// </summary>
        public Task<ChatHistoryImportResult> ImportEarlierVersionLogsAsync(CancellationToken cancellationToken = default)
        {
            if (_hourlyLayout)
                return Task.FromResult(ChatHistoryImportResult.Nothing());

            return Task.Run(() => _migration.RunAsync(cancellationToken), cancellationToken);
        }

        /// <summary>
        /// True when the messages hold a request or an answer, so a file with only a header, or with tool steps of a crashed run, is not worth continuing.
        /// </summary>
        private static bool HasConversation(IReadOnlyList<ChatMessage> messages)
        {
            if (messages == null)
                return false;

            foreach (var message in messages)
            {
                string role = message?.Role;

                if (string.Equals(role, UserRole, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(role, AssistantRole, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// A message line of a session file, or null for the session_start line and for lines that do not parse.
        /// </summary>
        private static ChatMessage ParseMessageLine(string line)
        {
            return ParseMessageLine(line, out _);
        }

        /// <summary>
        /// A message line and its parsed entry, or null for the session_start line and for lines that do not parse.
        /// </summary>
        private static ChatMessage ParseMessageLine(string line, out JObject entry)
        {
            entry = null;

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

            ChatMessage message = ChatLogSerializer.ParseChatMessage(obj);

            if (message != null)
                entry = obj;

            return message;
        }

        /// <summary>
        /// A listed session file: the id and the solution folder come from its name and path, the write time from the file itself, so the file is not opened.
        /// </summary>
        private ChatSessionInfo SessionFileInfo(string filePath)
        {
            var info = new ChatSessionInfo
            {
                SessionId = Path.GetFileNameWithoutExtension(filePath),
                FilePath = filePath,
                SolutionKey = SolutionKeyOf(filePath)
            };

            try
            {
                info.Updated = _fileSystem.GetFileInfo(filePath).LastWriteTimeUtc;
            }
            catch (Exception ex)
            {
                InternalLogger.Warn($"Failed to read the write time of the chat session file '{filePath}'", ex);
            }

            return info;
        }

        /// <summary>
        /// Name of the solution folder that holds a session file, two levels up from it.
        /// </summary>
        private static string SolutionKeyOf(string filePath)
        {
            string monthFolder = Path.GetDirectoryName(filePath);
            string keyFolder = string.IsNullOrEmpty(monthFolder) ? null : Path.GetDirectoryName(monthFolder);

            return string.IsNullOrEmpty(keyFolder) ? string.Empty : Path.GetFileName(keyFolder);
        }

        /// <summary>
        /// Name a solution is shown with: the file name without extension, or the name of the folder it was recorded with.
        /// </summary>
        private static string SolutionNameOf(string path, string folder)
        {
            string value = string.IsNullOrWhiteSpace(path) ? folder : path.Trim();

            try
            {
                string name = value.EndsWith(".sln", StringComparison.OrdinalIgnoreCase)
                    ? Path.GetFileNameWithoutExtension(value)
                    : Path.GetFileName(value.TrimEnd('\\', '/'));

                return string.IsNullOrEmpty(name) ? value : name;
            }
            catch (ArgumentException)
            {
                return value;
            }
        }

        /// <summary>
        /// Path of the session file of one session: the current one first, then every solution folder, newest folder first.
        /// </summary>
        private string FindSessionFilePath(string sessionId)
        {
            if (string.IsNullOrWhiteSpace(sessionId))
                return null;

            if (_currentFilePath != null
                && string.Equals(Path.GetFileNameWithoutExtension(_currentFilePath), sessionId, StringComparison.OrdinalIgnoreCase))
            {
                return _currentFilePath;
            }

            foreach (string keyFolder in SolutionFolders(null))
            {
                foreach (string monthFolder in MonthFolders(keyFolder))
                {
                    string candidate = Path.Combine(monthFolder, sessionId + ".jsonl");

                    if (_fileSystem.FileExists(candidate))
                        return candidate;
                }
            }

            return null;
        }

        /// <summary>
        /// Solution folders of the history root: the requested one, or every folder with the open solution's folder first.
        /// </summary>
        private IEnumerable<string> SolutionFolders(string solutionKey)
        {
            string[] folders = _fileSystem.GetDirectories(_chatHistoryDir) ?? Array.Empty<string>();

            if (solutionKey != null)
            {
                return folders.Where(folder => string.Equals(Path.GetFileName(folder), solutionKey, StringComparison.OrdinalIgnoreCase));
            }

            string currentKey = CurrentSolutionKey;

            return folders
                .OrderByDescending(folder => string.Equals(Path.GetFileName(folder), currentKey, StringComparison.OrdinalIgnoreCase))
                .ThenBy(folder => Path.GetFileName(folder), StringComparer.Ordinal);
        }

        /// <summary>
        /// Month folders of one solution folder.
        /// </summary>
        private IEnumerable<string> MonthFolders(string keyFolder)
        {
            return _fileSystem.GetDirectories(keyFolder) ?? Array.Empty<string>();
        }

        /// <summary>
        /// Reads one session file into its non-empty raw lines: the backward scan parses them one by one, so no parsed line outlives the file it came from.
        /// </summary>
        private async Task<List<string>> ReadRawLinesAsync(string filePath, CancellationToken cancellationToken)
        {
            var lines = new List<string>();

            await _fileSystem.ReadLinesAsync(filePath, (lineNumber, line) =>
            {
                if (!string.IsNullOrWhiteSpace(line))
                    lines.Add(line);
            }, cancellationToken).ConfigureAwait(false);

            return lines;
        }

        /// <summary>
        /// Solution recorded in a session_start line: the .sln file, or the folder when there is none.
        /// </summary>
        private string CurrentSolutionPath()
        {
            return SolutionPathOf(CurrentWorkspace());
        }

        /// <summary>The path a session records for the workspace: its solution file, or its root when a folder is open.</summary>
        private static string SolutionPathOf(WorkspaceInfo workspace)
        {
            if (workspace == null)
                return string.Empty;

            return string.IsNullOrWhiteSpace(workspace.SolutionFile) ? workspace.RootDirectory ?? string.Empty : workspace.SolutionFile;
        }

        /// <summary>The workspace of this moment, or null when nothing is open or the provider fails.</summary>
        private WorkspaceInfo CurrentWorkspace()
        {
            try
            {
                return _workspace?.Invoke();
            }
            catch (Exception ex)
            {
                InternalLogger.Warn("Failed to read the solution folder for the chat log", ex);
                return null;
            }
        }

        /// <summary>
        /// Visual Studio installation and hive a new session records.
        /// </summary>
        public string CurrentVsKey => CurrentVsKeyCore();

        /// <summary>
        /// Tab a new session records; the window is not split into tabs yet.
        /// </summary>
        public string CurrentTabId => DefaultTabId;

        /// <summary>
        /// Visual Studio installation and hive that started the session.
        /// </summary>
        private string CurrentVsKeyCore()
        {
            try
            {
                return _vsKey?.Invoke() ?? string.Empty;
            }
            catch (Exception ex)
            {
                InternalLogger.Warn("Failed to read the Visual Studio key for the chat log", ex);
                return string.Empty;
            }
        }

        /// <summary>
        /// Hands over the chat a session is still assembling, if any, and forgets it; false when the callback asked to stop.
        /// </summary>
        private static bool CompletePendingChat(Dictionary<string, PendingChat> pending, string sessionId, Func<ChatLog, bool> onChat)
        {
            if (!pending.TryGetValue(sessionId, out PendingChat chat))
                return true;

            pending.Remove(sessionId);
            return chat.Emit(onChat);
        }

        /// <summary>
        /// A chat being assembled: its entries arrive newest first, because the log is read from its end.
        /// </summary>
        private sealed class PendingChat
        {
            public PendingChat(string sessionId)
            {
                SessionId = sessionId;
            }

            public string SessionId { get; }

            public List<ChatLogEntry> Entries { get; } = new List<ChatLogEntry>();

            /// <summary>
            /// Hands the chat over in chronological order; a chat without entries is not reported. False when the callback asked to stop.
            /// </summary>
            public bool Emit(Func<ChatLog, bool> onChat)
            {
                if (Entries.Count == 0)
                    return true;

                Entries.Reverse();
                return onChat(new ChatLog { SessionId = SessionId, Entries = Entries });
            }
        }
    }
}
