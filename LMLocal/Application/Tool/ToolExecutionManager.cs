using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Application.Usage;
using LMLocal.Core.Common;
using LMLocal.Core.Models;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace LMLocal.Application.Tool
{
    /// <summary>
    /// Manages tool execution support.
    /// </summary>
    internal interface IToolExecutionManager
    {
        /// <summary>
        /// Executes a tool call against an explicit queue. <paramref name="budget"/> passes the caller's remaining time
        /// to long-running tools; null means unlimited.
        /// </summary>
        Task<ToolExecutionResult> ExecuteToolAsync(ToolCallRecord toolCall, CancellationToken ct, ToolQueue queue, ToolExecutionBudget budget = null, UsageCallContext context = null);

        /// <summary>
        /// Executes a tool call in the main chat context, streaming progress steps.
        /// </summary>
        Task<ToolExecutionResult> ExecuteToolAsync(ToolCallRecord toolCall, CancellationToken ct, IProgress<ToolActivityEvent> progress, ToolExecutionBudget budget = null, UsageCallContext context = null);

        /// <summary>
        /// Gets processing message for a tool based on its tool call.
        /// </summary>
        string GetProcessingMessage(ToolCallRecord toolCall);

        /// <summary>
        /// The tool in a message for the user; see <see cref="IToolRouter.GetToolLabel"/>.
        /// </summary>
        string GetToolLabel(string toolName);

        /// <summary>
        /// Returns the maximum execution time for a tool.
        /// </summary>
        TimeSpan? GetToolTimeout(string toolName);
    }


    internal class ToolExecutionManager : IToolExecutionManager
    {
        private readonly IToolRouter _toolRouter;
        private readonly IToolQueueProvider _toolQueueProvider;

        public ToolExecutionManager(
            IToolRouter toolRouter,
            IToolQueueProvider toolQueueProvider)
        {
            _toolRouter = toolRouter ?? throw new ArgumentNullException(nameof(toolRouter));
            _toolQueueProvider = toolQueueProvider ?? throw new ArgumentNullException(nameof(toolQueueProvider));
        }

        public Task<ToolExecutionResult> ExecuteToolAsync(ToolCallRecord toolCall, CancellationToken ct, ToolQueue queue, ToolExecutionBudget budget = null, UsageCallContext context = null)
        {
            return ExecuteCoreAsync(toolCall, ct, queue, null, budget, context);
        }

        public Task<ToolExecutionResult> ExecuteToolAsync(ToolCallRecord toolCall, CancellationToken ct, IProgress<ToolActivityEvent> progress, ToolExecutionBudget budget = null, UsageCallContext context = null)
        {
            var queue = _toolQueueProvider.GetMainQueue();
            return ExecuteCoreAsync(toolCall, ct, queue, progress, budget, context);
        }

        private async Task<ToolExecutionResult> ExecuteCoreAsync(
            ToolCallRecord toolCall,
            CancellationToken ct,
            ToolQueue queue,
            IProgress<ToolActivityEvent> progress,
            ToolExecutionBudget budget,
            UsageCallContext context)
        {
            if (toolCall == null)
            {
                return new ToolExecutionResult
                {
                    Error = "Tool call is null"
                };
            }

            InternalLogger.Info($"ToolExecutionManager.ExecuteToolAsync: {toolCall.FunctionName} (id: {toolCall.CallId})");

            if (toolCall.IsInvalid)
            {
                var userMsg = $"Tool {GetToolLabel(toolCall.FunctionName)}: arguments are not valid JSON, tool was not executed.";
                var errorMsg = $"Tool '{toolCall.FunctionName}' call '{toolCall.CallId}': arguments are not valid JSON, tool was not executed. Do not repeat the same full request; split large changes into smaller patches/chunks.";
                InternalLogger.Warn($"[ToolExecutionManager] Skipping {toolCall.FunctionName} (id: {toolCall.CallId}): invalid tool arguments.");

                return new ToolExecutionResult
                {
                    ToolId = toolCall.CallId,
                    ToolName = toolCall.FunctionName,
                    Error = errorMsg,
                    UserMessage = userMsg
                };
            }

            try
            {
                Dictionary<string, object> parameters = new Dictionary<string, object>();

                if (!string.IsNullOrWhiteSpace(toolCall.ArgumentsJson))
                {
                    parameters = ParseArguments(toolCall.ArgumentsJson);
                }

                if (queue?.Allows(toolCall.FunctionName) != true)
                {
                    var errorMsg = _toolRouter.GetUnavailableReason(toolCall.FunctionName)
                        ?? $"Tool '{toolCall.FunctionName}' not found or not allowed in the current context";
                    InternalLogger.Warn($"ToolExecutionManager: {errorMsg}");
                    return new ToolExecutionResult
                    {
                        ToolId = toolCall.CallId,
                        ToolName = toolCall.FunctionName,
                        Error = errorMsg
                    };
                }

                InternalLogger.Info($"ToolExecutionManager: Executing {toolCall.FunctionName}");
                var result = await _toolRouter.ExecuteAsync(
                    toolCall.FunctionName,
                    parameters,
                    ct,
                    progress,
                    budget,
                    context).ConfigureAwait(false);

                var completionMessage = _toolRouter.GetCompletionMessage(toolCall.FunctionName, result);

                var outcome = result as IToolExecutionOutcome;
                if (outcome?.Success == false)
                {
                    var outcomeError = string.IsNullOrWhiteSpace(outcome.Error)
                        ? $"Tool '{toolCall.FunctionName}' failed without a message."
                        : outcome.Error;

                    InternalLogger.Warn($"ToolExecutionManager: {toolCall.FunctionName} reported failure: {outcomeError}");
                    return new ToolExecutionResult
                    {
                        ToolId = toolCall.CallId,
                        ToolName = toolCall.FunctionName,
                        Error = outcomeError,
                        UserMessage = string.IsNullOrWhiteSpace(completionMessage) ? "Tool failed." : completionMessage
                    };
                }

                InternalLogger.Info($"ToolExecutionManager: {toolCall.FunctionName} completed successfully");
                return new ToolExecutionResult
                {
                    ToolId = toolCall.CallId,
                    ToolName = toolCall.FunctionName,
                    Result = outcome?.Result ?? result,
                    CompletionMessage = completionMessage,
                    UiData = (result as IToolUiData)?.UiData
                };
            }
            catch (OperationCanceledException)
            {
                var errorMsg = $"Tool execution stopped before completion: {toolCall.FunctionName}";
                InternalLogger.Warn($"ToolExecutionManager: {errorMsg}");
                return new ToolExecutionResult
                {
                    ToolId = toolCall.CallId,
                    ToolName = toolCall.FunctionName,
                    Error = errorMsg
                };
            }
            catch (ToolBudgetExhaustedException ex)
            {
                InternalLogger.Warn($"ToolExecutionManager: {toolCall.FunctionName} not started", ex);
                return new ToolExecutionResult
                {
                    ToolId = toolCall.CallId,
                    ToolName = toolCall.FunctionName,
                    Error = ex.Message,
                    UserMessage = ex.Message
                };
            }
            catch (ArgumentException ex)
            {
                InternalLogger.Warn($"ToolExecutionManager: Argument error in {toolCall.FunctionName}", ex);
                return new ToolExecutionResult
                {
                    ToolId = toolCall.CallId,
                    ToolName = toolCall.FunctionName,
                    Error = $"Invalid parameters: {ex.Message}"
                };
            }
            catch (Exception ex)
            {
                InternalLogger.Error($"ToolExecutionManager: Error executing {toolCall.FunctionName}", ex);

                return new ToolExecutionResult
                {
                    ToolId = toolCall.CallId,
                    ToolName = toolCall.FunctionName,
                    Error = $"Execution error: {ex.Message}"
                };
            }
        }

        public string GetProcessingMessage(ToolCallRecord toolCall)
        {
            if (toolCall == null)
                return "Processing...";

            if (toolCall.IsInvalid)
                return "Invalid tool arguments";

            if (string.IsNullOrWhiteSpace(toolCall.FunctionName))
                return "Processing...";

            Dictionary<string, object> parameters = new Dictionary<string, object>();
            if (!string.IsNullOrWhiteSpace(toolCall.ArgumentsJson))
            {
                try
                {
                    parameters = ParseArguments(toolCall.ArgumentsJson);
                }
                catch (Exception)
                {
                    return "Processing...";
                }
            }

            return _toolRouter.GetProcessingMessage(toolCall.FunctionName, parameters) ?? "Processing...";
        }

        public string GetToolLabel(string toolName)
        {
            return _toolRouter.GetToolLabel(toolName) ?? $"'{toolName}'";
        }

        public TimeSpan? GetToolTimeout(string toolName)
        {
            if (string.IsNullOrWhiteSpace(toolName))
                return null;

            return _toolRouter.GetToolTimeout(toolName);
        }

        /// <summary>The arguments object as JObject.Parse reads it, except that a string shaped like a date stays a string.</summary>
        internal static Dictionary<string, object> ParseArguments(string argumentsJson)
        {
            using (var reader = new JsonTextReader(new StringReader(argumentsJson)) { DateParseHandling = DateParseHandling.None })
            {
                JObject arguments = JObject.Load(reader);
                while (reader.Read())
                {
                    if (reader.TokenType != JsonToken.Comment)
                        throw new JsonReaderException("Additional text encountered after finished reading JSON content.");
                }

                return arguments.ToObject<Dictionary<string, object>>();
            }
        }
    }
}
