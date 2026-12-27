using System.Collections.Generic;
using Newtonsoft.Json;

namespace LMLocal.ScriptHost.Api
{
    /// <summary>Parameters of one <c>Llm.Ask</c> call; an unset value follows the settings of the script model.</summary>
    public sealed class LlmOptions
    {
        /// <summary>Sampling temperature; null leaves it to the provider.</summary>
        public double? Temperature { get; set; }

        /// <summary>Reasoning effort "none", "low", "medium" or "high"; null leaves it to the provider.</summary>
        public string ReasoningEffort { get; set; }

        /// <summary>Maximum tokens of one answer; null leaves it to the provider.</summary>
        public int? MaxTokens { get; set; }

        /// <summary>Maximum model rounds, the rounds that call tools included, from 1 to 100; null uses the default of the host.</summary>
        public int? MaxRounds { get; set; }

        /// <summary>Time limit of this call in seconds, from 1 to 3600; null means no separate limit, the time limit of the run still applies.</summary>
        public int? TimeoutSeconds { get; set; }
    }

    /// <summary>Asks the model of the C# Scripts settings; the host sends the request, so the address, the key and the headers never reach the script.</summary>
    public static class Llm
    {
        /// <summary>Asks the model without tools and returns its answer.</summary>
        public static string Ask(string system, string text)
        {
            return Ask(system, text, null, new string[0]);
        }

        /// <summary>Asks the model and lets it call the named read-only tools; the host runs the calls and returns the final answer.</summary>
        public static string Ask(string system, string text, params string[] tools)
        {
            return Ask(system, text, null, tools);
        }

        /// <summary>Asks the model with explicit parameters and optionally the named read-only tools.</summary>
        public static string Ask(string system, string text, LlmOptions options, params string[] tools)
        {
            var arguments = new List<string>
            {
                system ?? string.Empty,
                text ?? string.Empty,
                options == null ? "{}" : JsonConvert.SerializeObject(options, Formatting.None)
            };

            if (tools != null)
            {
                foreach (string tool in tools)
                {
                    if (!string.IsNullOrWhiteSpace(tool))
                        arguments.Add(tool.Trim());
                }
            }

            return BrokerChannel.CallText("llm.ask", arguments.ToArray());
        }
    }
}
