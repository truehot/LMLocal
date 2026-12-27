using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Application.ChatSession.Messages;
using LMLocal.Core.Common;
using LMLocal.Core.Models;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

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

        /// <summary>
        /// The same as <see cref="RequestAsync(string, string, string, Func{SessionMessage, Task}, CancellationToken)"/>, with
        /// what the check before the card produced: the code or command line the card shows, the line under it and the
        /// arguments the call runs with.
        /// </summary>
        Task<bool> RequestAsync(
            string callId,
            string toolName,
            string argumentsJson,
            ToolPreflightResult preflight,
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
        private int _sessionAllowsVersion;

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

        public Task<bool> RequestAsync(
            string callId,
            string toolName,
            string argumentsJson,
            Func<SessionMessage, Task> onMessage,
            CancellationToken ct)
        {
            return RequestAsync(callId, toolName, argumentsJson, null, onMessage, ct);
        }

        public async Task<bool> RequestAsync(
            string callId,
            string toolName,
            string argumentsJson,
            ToolPreflightResult preflight,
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
                await RecordAsync(requirement, argumentsJson, preflight, chatSessionId, ToolApprovalDecisions.ConfigAllow).ConfigureAwait(false);
                return true;
            }

            if (HasSessionAllow(chatSessionId, requirement, preflight))
            {
                await RecordAsync(requirement, argumentsJson, preflight, chatSessionId, ToolApprovalDecisions.SessionAllow).ConfigureAwait(false);
                return true;
            }

            if (string.Equals(requirement.Mode, ToolApprovalModes.Allow, StringComparison.Ordinal))
            {
                await RecordAsync(requirement, argumentsJson, preflight, chatSessionId, ToolApprovalDecisions.ModeAllow).ConfigureAwait(false);
                return true;
            }

            return await AskAsync(callId, requirement, argumentsJson, preflight, chatSessionId, onMessage, ct).ConfigureAwait(false);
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
            ToolPreflightResult preflight,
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
                        ArgumentsJson = argumentsJson,
                        Code = preflight?.Code,
                        CodeNote = preflight?.CodeNote,
                        ExactCallOnly = requirement.ExactCallOnly
                    }).ConfigureAwait(false);

                    decision = await card.Task.ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    await RecordAsync(requirement, argumentsJson, preflight, chatSessionId, ToolApprovalDecisions.Canceled).ConfigureAwait(false);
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

            // A permission of an exact call without the arguments the card fixed can cover nothing, and "always" never exists for it.
            if (requirement.ExactCallOnly && decision != ToolApprovalDecision.Deny &&
                (decision == ToolApprovalDecision.Always || !CanRememberForSession(requirement, preflight)))
            {
                decision = ToolApprovalDecision.Once;
            }

            switch (decision)
            {
                case ToolApprovalDecision.Deny:
                    await RecordAsync(requirement, argumentsJson, preflight, chatSessionId, ToolApprovalDecisions.Denied).ConfigureAwait(false);
                    return false;

                case ToolApprovalDecision.Always:
                    // No session permission on purpose: if the write fails, the next call asks again instead of running silently.
                    await RecordAsync(requirement, argumentsJson, preflight, chatSessionId, ToolApprovalDecisions.UserAlways).ConfigureAwait(false);
                    await SetAlwaysAllowAsync(requirement).ConfigureAwait(false);
                    return true;

                default:
                    // In the "ask once per session" mode a single allowance is remembered too, otherwise the mode asks every time.
                    if (CanRememberForSession(requirement, preflight) &&
                        (decision == ToolApprovalDecision.Session ||
                        string.Equals(requirement.Mode, ToolApprovalModes.Session, StringComparison.Ordinal)))
                    {
                        RememberSessionAllow(chatSessionId, requirement, preflight);
                    }

                    await RecordAsync(
                        requirement,
                        argumentsJson,
                        preflight,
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
                    .SetAlwaysAllowAsync(requirement, CancellationToken.None)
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
            ToolPreflightResult preflight,
            Guid? chatSessionId,
            string decision)
        {
            try
            {
                string approvalCode = preflight?.Code;
                string codeSha256 = approvalCode == null ? null : Sha256Hex(approvalCode);
                await _journal.AppendAsync(new ToolApprovalJournalEntry
                {
                    Timestamp = _timeProvider.UtcNow,
                    ChatSessionId = chatSessionId,
                    ServerName = requirement.ServerName,
                    ToolName = requirement.ToolName,
                    Mode = requirement.Mode,
                    Journal = requirement.Journal,
                    Decision = decision,
                    ArgumentsJson = JournalArguments(requirement, argumentsJson, preflight),
                    CodeSha256 = codeSha256
                }, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                InternalLogger.Warn("ToolApprovalService: cannot write the approval journal entry", ex);
            }
        }

        /// <summary>Lowercase hex SHA-256 of the UTF-8 text.</summary>
        internal static string Sha256Hex(string text)
        {
            using (SHA256 sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(text));
                var hex = new StringBuilder(hash.Length * 2);
                foreach (byte b in hash)
                    hex.Append(b.ToString("x2", CultureInfo.InvariantCulture));
                return hex.ToString();
            }
        }

        /// <summary>
        /// The arguments for the journal: those the card fixed, such as a command with the full path of its folder, when
        /// the check before the card produced any, otherwise those the model sent. For a script a top-level string equal
        /// to the code the card showed is dropped, since its hash is already in
        /// <see cref="ToolApprovalJournalEntry.CodeSha256"/> and a large script is not copied into every line.
        /// </summary>
        internal static string JournalArguments(ToolApprovalRequirement requirement, string argumentsJson, ToolPreflightResult preflight)
        {
            if (!string.IsNullOrWhiteSpace(preflight?.ApprovedArgumentsJson))
                return preflight.ApprovedArgumentsJson;

            string approvalCode = preflight?.Code;
            if (approvalCode == null || string.IsNullOrWhiteSpace(argumentsJson))
                return argumentsJson;

            if (!string.Equals(requirement.Journal, ToolApprovalJournals.Script, StringComparison.Ordinal))
                return argumentsJson;

            try
            {
                if (!(argumentsJson.ParseJson() is JObject arguments))
                    return argumentsJson;

                List<JProperty> code = arguments.Properties()
                    .Where(property => property.Value.Type == JTokenType.String && string.Equals((string)property.Value, approvalCode, StringComparison.Ordinal))
                    .ToList();

                if (code.Count == 0)
                    return argumentsJson;

                foreach (JProperty property in code)
                    property.Remove();

                return arguments.ToString(Formatting.None);
            }
            catch (JsonException)
            {
                return argumentsJson;
            }
        }

        /// <summary>The answer can be kept for the session: a permission of an exact call only when the card fixed its arguments.</summary>
        private static bool CanRememberForSession(ToolApprovalRequirement requirement, ToolPreflightResult preflight)
        {
            return !requirement.ExactCallOnly || !string.IsNullOrWhiteSpace(preflight?.ApprovedArgumentsJson);
        }

        private bool HasSessionAllow(Guid? chatSessionId, ToolApprovalRequirement requirement, ToolPreflightResult preflight)
        {
            if (!chatSessionId.HasValue || !CanRememberForSession(requirement, preflight))
                return false;

            string key = SessionKey(chatSessionId.Value, requirement, preflight);

            lock (_sync)
            {
                SyncSession();
                return _sessionAllows.Contains(key);
            }
        }

        private void RememberSessionAllow(Guid? chatSessionId, ToolApprovalRequirement requirement, ToolPreflightResult preflight)
        {
            if (!chatSessionId.HasValue || !CanRememberForSession(requirement, preflight))
                return;

            string key = SessionKey(chatSessionId.Value, requirement, preflight);

            lock (_sync)
            {
                SyncSession();
                _sessionAllows.Add(key);
            }
        }

        /// <summary>Drops the permissions once another chat was opened, even when the user has come back to the first one since.</summary>
        private void SyncSession()
        {
            int version = _chatPersistence.SessionVersion;
            if (_sessionAllowsVersion == version)
                return;

            _sessionAllowsVersion = version;
            _sessionAllows.Clear();
        }

        /// <summary>
        /// The journal tells the sources apart: an MCP server may carry the name a built-in source shows on its card. A
        /// permission of an exact call also names the arguments the card fixed, so another command in another folder asks again.
        /// </summary>
        private static string SessionKey(Guid chatSessionId, ToolApprovalRequirement requirement, ToolPreflightResult preflight)
        {
            string key = chatSessionId.ToString("N") + "|" + requirement.Journal + "|" + requirement.ServerName + "|" + requirement.ToolName;

            return requirement.ExactCallOnly ? key + "|" + preflight.ApprovedArgumentsJson : key;
        }
    }
}
