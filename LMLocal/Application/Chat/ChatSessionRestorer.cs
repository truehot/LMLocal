using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Core.Models;

namespace LMLocal.Application.Chat
{
    /// <summary>Startup restore of a conversation: walks the sessions of the open solution newest first, continues the window's own last session and otherwise copies the newest free one.</summary>
    internal sealed class ChatSessionRestorer
    {
        private readonly IChatPersistenceService _persistence;

        public ChatSessionRestorer(IChatPersistenceService persistence)
        {
            _persistence = persistence;
        }

        /// <summary>Returns the conversation to put into an empty history: the own session continued under its own id, or a copy of the newest free session of another window; null when there is nothing to restore.</summary>
        public async Task<List<ChatMessage>> RestoreAsync()
        {
            string solutionKey = _persistence.CurrentSolutionKey;
            var sessions = await _persistence.ListSessionsAsync(solutionKey).ConfigureAwait(false);

            if (sessions == null || sessions.Count == 0)
                return null;

            string vs = _persistence.CurrentVsKey ?? string.Empty;
            string tabId = _persistence.CurrentTabId ?? string.Empty;
            var readable = new List<ChatSessionInfo>(sessions.Count);

            foreach (var session in sessions)
            {
                if (!await _persistence.ReadSessionHeaderAsync(session).ConfigureAwait(false))
                    continue;

                readable.Add(session);

                if (!IsOwnSession(session, vs, tabId) || _persistence.IsSessionTaken(session))
                    continue;

                var own = await _persistence.LoadSessionAsync(session, continueSession: true).ConfigureAwait(false);

                if (!HasConversation(own))
                    continue;

                return own;
            }

            foreach (var session in readable)
            {
                if (_persistence.IsSessionTaken(session))
                    continue;

                var copy = await _persistence.LoadSessionAsync(session).ConfigureAwait(false);

                if (!HasConversation(copy))
                    continue;

                // The solution changed while its session was read: a chat of the previous one must not become a chat of the one open now.
                if (!await _persistence.TryStartCopyAsync(copy, solutionKey, CancellationToken.None).ConfigureAwait(false))
                    return null;

                return copy;
            }

            return null;
        }

        /// <summary>A session of this Visual Studio installation and tab; sessions of earlier versions recorded neither, so they are never continued in place.</summary>
        private static bool IsOwnSession(ChatSessionInfo session, string vs, string tabId)
        {
            return session != null
                && !string.IsNullOrEmpty(vs)
                && string.Equals(session.Vs, vs, StringComparison.Ordinal)
                && string.Equals(session.TabId, tabId, StringComparison.Ordinal);
        }

        /// <summary>True when the loaded messages hold a request or an answer: a file with only its header, or with the tool steps of a crashed run, is skipped.</summary>
        private static bool HasConversation(IReadOnlyList<ChatMessage> messages)
        {
            if (messages == null)
                return false;

            foreach (var message in messages)
            {
                string role = message?.Role;

                if (string.Equals(role, "user", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(role, "assistant", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }
    }
}
