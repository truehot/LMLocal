using System;

namespace LMLocal.ScriptHost
{
    /// <summary>
    /// Raised in the script when the host refuses a broker call, such as a path outside the allowed folders.
    /// </summary>
    public sealed class ScriptApiException : Exception
    {
        public ScriptApiException(string message)
            : base(message)
        {
        }

        public ScriptApiException(string message, Exception innerException)
            : base(message, innerException)
        {
        }
    }
}
