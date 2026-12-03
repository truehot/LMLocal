using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Application.ChatSession.Messages;
using LMLocal.Core.Common;
using LMLocal.Core.Models;

namespace LMLocal.Application.Tool
{
    /// <summary>
    /// Confirms a tool call with the user when the rules require it, keeps the permissions of the chat session and writes
    /// every decision to the audit journal. Shared by every tool source: a new source only needs its own rules.
    /// </summary>
    internal interface IToolApprovalService
    {
        /// <summary>
        /// True when the call may run. Emits StreamToolApproval and waits for the answer of the page when a card is
        /// required; the wait has no time limit of its own and ends only with the answer or with <paramref name="ct"/>.
        /// </summary>
        Task<bool> RequestAsync(
            string callId,
            string toolName,
            string argumentsJson,
            Func<SessionMessage, Task> onMessage,
            CancellationToken ct);

        /// <summary>Answers a card that is still open; false when the call is unknown or was already answered.</summary>
        bool Resolve(string callId, ToolApprovalDecision decision);
    }

    internal sealed class ToolApprovalService : IToolApprovalService
    {
        private readonly IToolApprovalRules _rules;
        private readonly IToolApprovalJournal _journal;
        private readonly IChatPersistenceService _chatPersistence;
        private readonly IAttentionNotifier _attentionNotifier;
        private readonly ITimeProvider _timeProvider;

        private readonly object _sync = new object();
        private readonly Dictionary<string, TaskCompletionSource<ToolApprovalDecision>> _pendingCards =
            new Dictionary<string, TaskCompletionSource<ToolApprovalDecision>>(StringComparer.Ordinal);
        private readonly HashSet<string> _sessionAllows = new HashSet<string>(StringComparer.Ordinal);
        private Guid? _sessionAllowsId;

        public ToolApprovalService(
            IToolApprovalRules rules,
            IToolApprovalJournal journal,
            IChatPersistenceService chatPersistence,
            IAttentionNotifier attentionNotifier,
            ITimeProvider timeProvider)
        {
            _rules = rules ?? throw new ArgumentNullException(nameof(rules));
            _journal = journal ?? throw new ArgumentNullException(nameof(journal));
            _chatPersistence = chatPersistence ?? throw new ArgumentNullException(nameof(chatPersistence));
            _attentionNotifier = attentionNotifier ?? throw new ArgumentNullException(nameof(attentionNotifier));
            _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        }

        public async Task<bool> RequestAsync(
            string callId,
            string toolName,
            string argumentsJson,
            Func<SessionMessage, Task> onMessage,
            CancellationToken ct)
        {
            ToolApprovalRequirement requirement = await _rules.GetRequirementAsync(toolName, ct).ConfigureAwait(false);

            // A tool of another source, such as a built-in tool or a SubAgent, is answered without a card: no file read, no
            // journal entry and no message for it.
            if (requirement == null || !requirement.Required)
                return true;

            Guid? chatSessionId = _chatPersistence.CurrentSessionId;

            if (requirement.AllowedByConfig)
            {
                await RecordAsync(requirement, argumentsJson, chatSessionId, ToolApprovalDecisions.ConfigAllow).ConfigureAwait(false);
                return true;
            }

            if (HasSessionAllow(chatSessionId, requirement))
            {
                await RecordAsync(requirement, argumentsJson, chatSessionId, ToolApprovalDecisions.SessionAllow).ConfigureAwait(false);
                return true;
            }

            if (string.Equals(requirement.Mode, McpApprovalModes.Allow, StringComparison.Ordinal))
            {
                await RecordAsync(requirement, argumentsJson, chatSessionId, ToolApprovalDecisions.ModeAllow).ConfigureAwait(false);
                return true;
            }

            return await AskAsync(callId, requirement, argumentsJson, chatSessionId, onMessage, ct).ConfigureAwait(false);
        }

        public bool Resolve(string callId, ToolApprovalDecision decision)
        {
            if (string.IsNullOrEmpty(callId))
                return false;

            TaskCompletionSource<ToolApprovalDecision> card;
            lock (_sync)
            {
                if (!_pendingCards.TryGetValue(callId, out card))
                    return false;
            }

            return card.TrySetResult(decision);
        }

        /// <summary>
        /// Shows the card and waits for the answer. The completion source resumes the rest of the round on a pool thread:
        /// the answer arrives from the page on the UI thread, and the tool call must not run on it.
        /// </summary>
        private async Task<bool> AskAsync(
            string callId,
            ToolApprovalRequirement requirement,
            string argumentsJson,
            Guid? chatSessionId,
            Func<SessionMessage, Task> onMessage,
            CancellationToken ct)
        {
            var card = new TaskCompletionSource<ToolApprovalDecision>(TaskCreationOptions.RunContinuationsAsynchronously);

            lock (_sync)
            {
                _pendingCards[callId] = card;
            }

            ToolApprovalDecision decision;
            using (ct.Register(() => card.TrySetCanceled(ct)))
            {
                try
                {
                    ct.ThrowIfCancellationRequested();

                    _attentionNotifier.RequestAttention();

                    await onMessage(new SessionToolApprovalMessage
                    {
                        Type = SessionMessageType.StreamToolApproval,
                        CallId = callId,
                        ServerName = requirement.ServerName,
                        ToolName = requirement.ToolName,
                        ArgumentsJson = argumentsJson
                    }).ConfigureAwait(false);

                    decision = await card.Task.ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    await RecordAsync(requirement, argumentsJson, chatSessionId, ToolApprovalDecisions.Canceled).ConfigureAwait(false);
                    throw;
                }
                finally
                {
                    lock (_sync)
                    {
                        _pendingCards.Remove(callId);
                    }
                }
            }

            switch (decision)
            {
                case ToolApprovalDecision.Deny:
                    await RecordAsync(requirement, argumentsJson, chatSessionId, ToolApprovalDecisions.Denied).ConfigureAwait(false);
                    return false;

                case ToolApprovalDecision.Always:
                    // No session permission on purpose: if the write fails, the next call asks again instead of running silently.
                    await RecordAsync(requirement, argumentsJson, chatSessionId, ToolApprovalDecisions.UserAlways).ConfigureAwait(false);
                    await SetAlwaysAllowAsync(requirement).ConfigureAwait(false);
                    return true;

                default:
                    // In the "ask once per session" mode a single allowance is remembered too, otherwise the mode asks every time.
                    if (decision == ToolApprovalDecision.Session ||
                        string.Equals(requirement.Mode, McpApprovalModes.Session, StringComparison.Ordinal))
                    {
                        RememberSessionAllow(chatSessionId, requirement);
                    }

                    await RecordAsync(
                        requirement,
                        argumentsJson,
                        chatSessionId,
                        decision == ToolApprovalDecision.Session ? ToolApprovalDecisions.UserSession : ToolApprovalDecisions.UserOnce).ConfigureAwait(false);
                    return true;
            }
        }

        /// <summary>
        /// Writes the permanent permission. A failed write costs only the permission: the answered call still runs and the
        /// next call asks again.
        /// </summary>
        private async Task SetAlwaysAllowAsync(ToolApprovalRequirement requirement)
        {
            try
            {
                await _rules
                    .SetAlwaysAllowAsync(requirement.ServerName, requirement.ToolName, CancellationToken.None)
                    .ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                InternalLogger.Warn(
                    $"ToolApprovalService: cannot store the permission of '{requirement.ServerName}/{requirement.ToolName}'", ex);
            }
        }

        /// <summary>
        /// Writes one journal line. The entry is written even when the call is being cancelled, and a failed write never
        /// breaks the call it records.
        /// </summary>
        private async Task RecordAsync(
            ToolApprovalRequirement requirement,
            string argumentsJson,
            Guid? chatSessionId,
            string decision)
        {
            try
            {
                await _journal.AppendAsync(new ToolApprovalJournalEntry
                {
                    Timestamp = _timeProvider.UtcNow,
                    ChatSessionId = chatSessionId,
                    ServerName = requirement.ServerName,
                    ToolName = requirement.ToolName,
                    Mode = requirement.Mode,
                    Decision = decision,
                    ArgumentsJson = argumentsJson
                }, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                InternalLogger.Warn("ToolApprovalService: cannot write the approval journal entry", ex);
            }
        }

        private bool HasSessionAllow(Guid? chatSessionId, ToolApprovalRequirement requirement)
        {
            if (!chatSessionId.HasValue)
                return false;

            string key = SessionKey(chatSessionId.Value, requirement);

            lock (_sync)
            {
                SyncSession(chatSessionId.Value);
                return _sessionAllows.Contains(key);
            }
        }

        private void RememberSessionAllow(Guid? chatSessionId, ToolApprovalRequirement requirement)
        {
            if (!chatSessionId.HasValue)
                return;

            string key = SessionKey(chatSessionId.Value, requirement);

            lock (_sync)
            {
                SyncSession(chatSessionId.Value);
                _sessionAllows.Add(key);
            }
        }

        /// <summary>
        /// Drops the permissions of the previous chat: another chat has its own, so the set never grows with the number of
        /// chats the user opens.
        /// </summary>
        private void SyncSession(Guid chatSessionId)
        {
            if (_sessionAllowsId == chatSessionId)
                return;

            _sessionAllowsId = chatSessionId;
            _sessionAllows.Clear();
        }

        private static string SessionKey(Guid chatSessionId, ToolApprovalRequirement requirement)
        {
            return chatSessionId.ToString("N") + "|" + requirement.ServerName + "|" + requirement.ToolName;
        }
    }
}
