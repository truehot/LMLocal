using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Core.Common;
using LMLocal.Core.Models;

namespace LMLocal.Application.Abstractions.Ports
{
    /// <summary>
    /// Saves and loads chat messages to/from the session files of the local chat history.
    /// </summary>
    public interface IChatPersistenceService
    {
        /// <summary>
        /// Appends a single chat message line to the session file of the current session.
        /// </summary>
        Task SaveLastMessageAsync(ChatMessage message, CancellationToken cancellationToken = default);

        /// <summary>
        /// Appends multiple chat message lines in a single write, acquiring the write semaphore once.
        /// </summary>
        Task SaveMessagesAsync(IEnumerable<ChatMessage> messages, CancellationToken cancellationToken = default);

        /// <summary>
        /// Closes the file of the current session and starts a new one; the new file is created by its first message.
        /// </summary>
        Task MarkNewSessionAsync(CancellationToken cancellationToken = default);

        /// <summary>
        /// Starts a new session and writes its session_start line together with <paramref name="messages"/> as a single append; with <paramref name="sameChat"/> a chat takes the next session in the folder it was started in, including a chat started without a solution, even while another solution or none is open, and even when no message is left; a chat that is not on disk goes into the open solution instead.
        /// </summary>
        Task<bool> StartSessionWithMessagesAsync(IReadOnlyList<ChatMessage> messages, bool sameChat = false, CancellationToken cancellationToken = default);

        /// <summary>
        /// Starts a new session with a copy of <paramref name="messages"/> read for the solution <paramref name="solutionKey"/>; false when another solution, or none, is open by the time the copy is written: the current session then stays as it is and nothing is written.
        /// </summary>
        Task<bool> TryStartCopyAsync(IReadOnlyList<ChatMessage> messages, string solutionKey, CancellationToken cancellationToken = default);

        /// <summary>
        /// Reads the messages of one session file in chronological order; with <paramref name="continueSession"/> the file is taken over at once and later messages are appended to it, and a session another window holds gives no messages.
        /// </summary>
        Task<List<ChatMessage>> LoadSessionByIdAsync(string sessionId, bool continueSession = false, CancellationToken cancellationToken = default);

        /// <summary>
        /// Id of the session currently being written or loaded (the live session). Read-only; querying it never mutates state.
        /// </summary>
        Guid? CurrentSessionId { get; }

        /// <summary>
        /// Grows each time another session becomes the current one, so a return to an earlier chat is told from staying in it.
        /// </summary>
        int SessionVersion { get; }

        /// <summary>
        /// Solution open in Visual Studio: the folder its sessions are stored in and the name and path a session of it records; null when no solution is open.
        /// </summary>
        SolutionListing CurrentSolution { get; }

        /// <summary>
        /// Name of the folder that holds the sessions of the open solution, or no-solution when none is open.
        /// </summary>
        string CurrentSolutionKey { get; }

        /// <summary>
        /// Name of the folder that holds the sessions of the solution the current session was started in; null while a new chat has no message yet.
        /// </summary>
        string CurrentSessionSolutionKey { get; }

        /// <summary>
        /// True when the chat on screen is not on disk (its file could not be opened, a write failed, or messages arrived while chat logging was off), so the chat stays in memory only until the whole chat is started again; always false while chat logging is off.
        /// </summary>
        bool IsSessionUnsaved { get; }

        /// <summary>
        /// Visual Studio installation and hive that a new session records, so a window finds its own conversations again.
        /// </summary>
        string CurrentVsKey { get; }

        /// <summary>
        /// Tab that a new session records; the window is not split into tabs yet.
        /// </summary>
        string CurrentTabId { get; }

        /// <summary>
        /// Session files of one solution folder (<paramref name="solutionKey"/> null reads every folder) without opening them, newest write first and then by file name: only <see cref="ChatSessionInfo.SessionId"/>, <see cref="ChatSessionInfo.FilePath"/>, <see cref="ChatSessionInfo.SolutionKey"/> and <see cref="ChatSessionInfo.Updated"/> are filled.
        /// </summary>
        Task<List<ChatSessionInfo>> ListSessionsAsync(string solutionKey, CancellationToken cancellationToken = default);

        /// <summary>
        /// Fills the header of one listed session from the first line of its file; false when the file has no readable header, so the session is neither shown nor loaded.
        /// </summary>
        Task<bool> ReadSessionHeaderAsync(ChatSessionInfo session, CancellationToken cancellationToken = default);

        /// <summary>
        /// True when another window holds the file of that session, so it must not be opened for writing.
        /// </summary>
        bool IsSessionTaken(string sessionId);

        /// <summary>
        /// True when another window holds the file of a listed session, so it must not be opened for writing; the path of the listing is used as it is, without searching the folders again.
        /// </summary>
        bool IsSessionTaken(ChatSessionInfo session);

        /// <summary>
        /// Reads the messages of a listed session in chronological order from the path the listing gave; with <paramref name="continueSession"/> the file is taken over at once and later messages are appended to it, and a session another window holds gives no messages.
        /// </summary>
        Task<List<ChatMessage>> LoadSessionAsync(ChatSessionInfo session, bool continueSession = false, CancellationToken cancellationToken = default);

        /// <summary>
        /// Header of one session, or null when no folder holds a file for it or its header does not read.
        /// </summary>
        Task<ChatSessionInfo> FindSessionAsync(string sessionId, CancellationToken cancellationToken = default);

        /// <summary>
        /// Streams the archived chats newest first: the newest <see cref="ChatLogConstants.MaxSessionsToRead"/> session files of one solution folder (<paramref name="solutionKey"/> null reads every folder) are read one at a time, and every chat is handed to <paramref name="onChat"/> as soon as its user request is reached, with the id of the session it belongs to; a false answer stops the reading at once and the chats still being assembled are not handed over. Only the chats still being assembled are kept in memory.
        /// </summary>
        Task ReadChatsAsync(string solutionKey, string skipSessionId, Func<ChatLog, bool> onChat, CancellationToken cancellationToken = default);

        /// <summary>
        /// Streams the newest <see cref="ChatLogConstants.DefaultSessionListLimit"/> session files of one solution folder (<paramref name="solutionKey"/> null reads every folder), newest write first: every session is handed to <paramref name="onSession"/> with the header of its file and its messages in chronological order, and the next file is opened only after the callback returns, so one session is in memory at a time.
        /// </summary>
        Task ReadSessionsAsync(string solutionKey, Action<ChatSessionLog> onSession, CancellationToken cancellationToken = default);

        /// <summary>
        /// Solution folders of the history except the one of sessions started without a solution, by name: the key of the folder and the name and path its newest session with a readable header recorded.
        /// </summary>
        Task<List<SolutionListing>> ListSolutionsAsync(CancellationToken cancellationToken = default);

        /// <summary>
        /// True when the history folder still holds hourly log files of an earlier version that the user has not imported yet.
        /// </summary>
        bool HasEarlierVersionLogs();

        /// <summary>
        /// Imports the hourly log files of an earlier version into session files; the hourly files are parked only after every session file is written.
        /// </summary>
        Task<ChatHistoryImportResult> ImportEarlierVersionLogsAsync(CancellationToken cancellationToken = default);
    }
}
