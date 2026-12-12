namespace LMLocal.Application.ChatSession.Messages
{
    /// <summary>Tool call invocation details: the start of a call, one progress step of it, or its end.</summary>
    internal class SessionToolCallMessage : SessionMessage
    {
        /// <summary>Function name being invoked (e.g. "search_in_files").</summary>
        public string FunctionName { get; set; }

        /// <summary>UI-scoped identifier of this invocation, identical across its start/step/end messages.</summary>
        public string CallId { get; set; }

        /// <summary>JSON-formatted arguments of the call.</summary>
        public string ArgumentsJson { get; set; }

        /// <summary>Message describing what the tool is doing (e.g. "Searching for 'X'...").</summary>
        public string Message { get; set; }

        /// <summary>Whether the tool execution failed.</summary>
        public bool IsError { get; set; }

        /// <summary>Optional 1-based step number, present on step messages.</summary>
        public int? Step { get; set; }

        /// <summary>Optional data for the UI only, set on the end of a call whose result the UI renders.</summary>
        public object UiData { get; set; }

        /// <summary>Code the call runs, set on <see cref="SessionMessageType.StreamToolCode"/>.</summary>
        public string Code { get; set; }
    }
}
