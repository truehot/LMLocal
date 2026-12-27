using System.Threading;
using System.Threading.Tasks;

namespace LMLocal.Application.Abstractions.Ports
{
    /// <summary>
    /// What a check before the confirmation card found: the call ends here with <see cref="RejectedResult"/>, or it goes on,
    /// with the text the card shows.
    /// </summary>
    internal sealed class ToolPreflightResult
    {
        /// <summary>The tool's answer for a call that cannot run (it does not compile, it is not allowed); null when the call goes on.</summary>
        public object RejectedResult { get; set; }

        /// <summary>Short line for the chat when the call was rejected.</summary>
        public string RejectedMessage { get; set; }

        /// <summary>Code the call runs (a script), shown on the confirmation card and under the call in the chat; null when the tool has none.</summary>
        public string Code { get; set; }

        /// <summary>One line the card shows under the code, such as the file a script call replaces; null when there is nothing to add.</summary>
        public string CodeNote { get; set; }

        /// <summary>Arguments the call runs with, fixed to what the card shows, such as the full path of a relative folder; null when it runs with the arguments the model sent.</summary>
        public string ApprovedArgumentsJson { get; set; }

        public bool IsRejected => RejectedResult != null;
    }

    /// <summary>
    /// Checks a call before the user is asked to confirm it, so the user never approves a call that cannot run.
    /// </summary>
    internal interface IToolPreflight
    {
        /// <summary>Null when the tool has no check of its own.</summary>
        Task<ToolPreflightResult> CheckAsync(string toolName, string argumentsJson, CancellationToken cancellationToken);
    }
}
