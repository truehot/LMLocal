using System.Collections.Generic;
using Newtonsoft.Json;

namespace LMLocal.Infrastructure.WebView.Models
{
    /// <summary>
    /// Response for GetChatSessionsAsync — the cards of the sessions of one solution folder, the solution the selection starts with and the solutions the selection offers.
    /// </summary>
    public class ChatSessionsResponse
    {
        [JsonProperty("sessions")]
        public List<ChatSessionSummaryResponse> Sessions { get; set; } = new List<ChatSessionSummaryResponse>();

        /// <summary>Solution open in Visual Studio, which the dialog selects first; null when no solution is open.</summary>
        [JsonProperty("currentSolution")]
        public SolutionOptionResponse CurrentSolution { get; set; }

        /// <summary>Solutions that have sessions, by name.</summary>
        [JsonProperty("solutions")]
        public List<SolutionOptionResponse> Solutions { get; set; } = new List<SolutionOptionResponse>();
    }

    /// <summary>
    /// A single session summary formatted for the frontend with camelCase property names.
    /// </summary>
    public class ChatSessionSummaryResponse
    {
        [JsonProperty("sessionId")]
        public string SessionId { get; set; }

        [JsonProperty("prompt")]
        public string Prompt { get; set; }

        [JsonProperty("timestamp")]
        public string Timestamp { get; set; }

        [JsonProperty("messageCount")]
        public int MessageCount { get; set; }

        /// <summary>Models that produced the session's answers, in order of first use (may be empty).</summary>
        [JsonProperty("models")]
        public List<string> Models { get; set; } = new List<string>();

        /// <summary>Solution the session belongs to, taken from its first line; null when the session records none.</summary>
        [JsonProperty("solution")]
        public SolutionSummaryResponse Solution { get; set; }
    }
}
