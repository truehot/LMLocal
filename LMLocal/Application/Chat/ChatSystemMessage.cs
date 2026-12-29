using System;
using System.Text;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Core.Common;

namespace LMLocal.Application.Chat
{
    /// <summary>System message of one chat: the prompt, the project instructions and the date line, the last two taken once per chat so the prompt prefix stays cacheable.</summary>
    internal sealed class ChatSystemMessage
    {
        private readonly ITimeProvider _timeProvider;
        private string _chatDateLine;
        private volatile LoadedInstructions _loaded;

        /// <summary>Creates the system message of one chat; without a clock it gets no date line, as in a SubAgent run.</summary>
        public ChatSystemMessage(ITimeProvider timeProvider)
        {
            _timeProvider = timeProvider;
        }

        /// <summary>Sets the line to the current time when the chat has none yet: local servers reuse the cached prompt prefix, so the line is taken once per chat and must not change while the chat lives.</summary>
        public void EnsureDateLine()
        {
            if (_timeProvider == null || _chatDateLine != null)
                return;

            _chatDateLine = CurrentDateLine.Format(_timeProvider.UtcNow, _timeProvider.LocalTimeZone);
        }

        /// <summary>Loads the project instructions once per chat, so the cached prompt prefix stays unchanged; re-reads when the solution or mode changed.</summary>
        public void EnsureProjectInstructions(IProjectInstructionsProvider provider)
        {
            if (provider == null)
                return;

            string key;

            try
            {
                key = provider.GetCurrentKey();
            }
            catch (Exception ex)
            {
                InternalLogger.Warn("ChatSystemMessage: cannot identify the project instructions of the solution", ex);
                return;
            }

            var loaded = _loaded;
            if (loaded != null && string.Equals(key, loaded.Key, StringComparison.Ordinal))
                return;

            ProjectInstructions instructions = null;

            try
            {
                instructions = provider.Read();

                // The solution or the mode changed during the read: without a key the next request reads the file again.
                if (!string.Equals(provider.GetCurrentKey(), key, StringComparison.Ordinal))
                    key = null;
            }
            catch (Exception ex)
            {
                InternalLogger.Warn("ChatSystemMessage: cannot read the project instructions", ex);
            }

            _loaded = new LoadedInstructions(key, instructions);
        }

        /// <summary>Loaded project instructions, or the file the next request would load; null when none.</summary>
        public ProjectInstructions GetProjectInstructionsInfo(IProjectInstructionsProvider provider)
        {
            if (provider == null)
                return null;

            try
            {
                var loaded = _loaded;
                if (loaded != null && string.Equals(provider.GetCurrentKey(), loaded.Key, StringComparison.Ordinal))
                    return loaded.Instructions;

                return provider.Read();
            }
            catch (Exception ex)
            {
                InternalLogger.Warn("ChatSystemMessage: cannot describe the project instructions", ex);
                return null;
            }
        }

        /// <summary>Drops the date line and the loaded instructions, so the next chat takes its own.</summary>
        public void Reset()
        {
            _chatDateLine = null;
            _loaded = null;
        }

        /// <summary>Prompt, then the project instructions, then the date line last, so the cached prefix stays unchanged; null when there is nothing to add.</summary>
        public string Compose(string systemPrompt)
        {
            var loaded = _loaded;
            string chatDateLine = _chatDateLine;

            return ComposeSystemMessage(systemPrompt, BuildProjectInstructionsBlock(loaded?.Instructions), chatDateLine);
        }

        private static string ComposeSystemMessage(string systemPrompt, string instructionsBlock, string chatDateLine)
        {
            if (string.IsNullOrEmpty(instructionsBlock))
            {
                if (string.IsNullOrEmpty(chatDateLine))
                    return string.IsNullOrEmpty(systemPrompt) ? null : systemPrompt;

                if (string.IsNullOrEmpty(systemPrompt))
                    return chatDateLine;

                return systemPrompt.TrimEnd() + "\n\n" + chatDateLine;
            }

            string text = string.IsNullOrEmpty(systemPrompt)
                ? instructionsBlock
                : systemPrompt.TrimEnd() + "\n\n" + instructionsBlock;

            return string.IsNullOrEmpty(chatDateLine) ? text : text + "\n\n" + chatDateLine;
        }

        /// <summary>Header with the file name, the file text, then the truncation note.</summary>
        private static string BuildProjectInstructionsBlock(ProjectInstructions instructions)
        {
            if (instructions == null || !instructions.HasText)
                return null;

            var block = new StringBuilder(instructions.Text.Length + 128);
            block.Append("Project instructions (").Append(instructions.FileName).Append("):\n");
            block.Append(instructions.Text);

            if (instructions.Truncated)
            {
                block.Append("\n\n[truncated: first ")
                    .Append(instructions.Text.Length)
                    .Append(" of ")
                    .Append(instructions.OriginalLength)
                    .Append(" characters]");
            }

            return block.ToString();
        }

        /// <summary>Instructions of one key: the key and what was read for it, so a reader never mixes two loads; the key is null when it changed during the read.</summary>
        private sealed class LoadedInstructions
        {
            public LoadedInstructions(string key, ProjectInstructions instructions)
            {
                Key = key;
                Instructions = instructions;
            }

            public string Key { get; }

            public ProjectInstructions Instructions { get; }
        }
    }
}
