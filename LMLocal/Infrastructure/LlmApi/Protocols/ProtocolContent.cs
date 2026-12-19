using System.Collections.Generic;
using System.Text;
using LMLocal.Core.Models;

namespace LMLocal.Infrastructure.LlmApi.Protocols
{
    /// <summary>Reads the parts of a request that every protocol sends: the system prompt as one text and the text of a message content.</summary>
    internal static class ProtocolContent
    {
        /// <summary>Takes the system messages out of the history; the caller sends them as instructions or system prompt.</summary>
        public static string CollectInstructions(MessageContext messageContext)
        {
            var parts = new List<string>();

            if (messageContext.Input != null)
            {
                foreach (var message in messageContext.Input)
                {
                    if (message == null || message.Role != "system")
                        continue;

                    string text = ReadText(message.Content);
                    if (!string.IsNullOrEmpty(text))
                        parts.Add(text);
                }
            }

            if (parts.Count == 0 && !string.IsNullOrEmpty(messageContext.SystemPrompt))
                parts.Add(messageContext.SystemPrompt);

            return parts.Count == 0 ? null : string.Join("\n\n", parts);
        }

        /// <summary>Text of a message content: the string itself or the text parts joined together.</summary>
        public static string ReadText(object content)
        {
            if (content == null)
                return null;

            if (content is string text)
                return text;

            var parts = content as IEnumerable<ContentPart>;
            if (parts == null)
                return null;

            var builder = new StringBuilder();

            foreach (var part in parts)
            {
                if (part != null && !string.IsNullOrEmpty(part.Text))
                    builder.Append(part.Text);
            }

            return builder.ToString();
        }
    }
}
