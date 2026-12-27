using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Application.SubAgents;
using LMLocal.Application.Tool;
using LMLocal.Application.Usage;
using LMLocal.Core.Common;
using LMLocal.Core.Models;
using LMLocal.Core.Models.Usage;
using LMLocal.Infrastructure.Tooling.BuiltInVs;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Scripting;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Implementations;
using Newtonsoft.Json;

namespace LMLocal.Infrastructure.Tooling.Scripts
{
    /// <summary>Answers <c>llm.ask</c> of one script run: holds the connection stored in <c>scripts.json</c>, the call counter and the usage of all calls; each call goes through the sub-agent service, which owns the tool loop, the retries and the log.</summary>
    internal sealed class ScriptLlmService : IScriptCallHandler
    {
        internal const string AskCall = "llm.ask";

        /// <summary>Agent name the sub-agent service logs the calls under.</summary>
        internal const string AgentName = "script";

        /// <summary>Folder of the model call logs; separate from SubAgentsLogs, which holds only sub-agent runs.</summary>
        internal const string LogsFolderName = "ScriptLlmLogs";

        internal const string DisabledMessage = "Model calls are switched off in the C# Scripts settings.";

        internal const string ToolsDisabledMessage = "Tools are switched off for script models in the C# Scripts settings.";

        internal const int MaxRoundsLimit = 100;

        /// <summary>Read-only tools a script model may not call, with the reason the script gets.</summary>
        private static readonly Dictionary<string, string> RefusedTools = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["todo_write"] = "it changes the task list of the chat",
            ["get_active_document"] = "it reads the open document even when the file is outside the workspace"
        };

        /// <summary>Zero switches the time limit of a sub-agent run off; null would apply its default of two minutes.</summary>
        private const int NoTimeout = 0;

        private static readonly TimeSpan ProgressInterval = TimeSpan.FromSeconds(1);

        private readonly ScriptsConfigFile _config;
        private readonly Func<ISubAgentsService> _subAgents;
        private readonly Func<IBuiltInVsToolProvider> _builtInTools;
        private readonly IUsageRecorder _usageRecorder;
        private readonly string _chatFolder;
        private readonly IProgress<ToolActivityEvent> _progress;
        private readonly UsageAccumulator _usage = new UsageAccumulator();
        private readonly DateTime _startedUtc = DateTime.UtcNow;
        private readonly Stopwatch _elapsed = Stopwatch.StartNew();
        private int _calls;
        private string _firstError;
        private string _lastProgress;
        private long _lastReportMs = -1;

        public ScriptLlmService(
            ScriptsConfigFile config,
            Func<ISubAgentsService> subAgents,
            Func<IBuiltInVsToolProvider> builtInTools,
            IUsageRecorder usageRecorder,
            string chatFolder,
            IProgress<ToolActivityEvent> progress = null)
        {
            _config = config ?? throw new ArgumentNullException(nameof(config));
            _subAgents = subAgents;
            _builtInTools = builtInTools;
            _usageRecorder = usageRecorder;
            _chatFolder = chatFolder;
            _progress = progress;
        }

        /// <summary>Model calls this run has sent so far.</summary>
        internal int Calls => Volatile.Read(ref _calls);

        /// <summary>Tokens of all calls of the run.</summary>
        internal UsageAccumulator Usage => _usage;

        public async Task<ScriptReplyMessage> HandleAsync(ScriptCallMessage call, CancellationToken stop)
        {
            if (call == null || !string.Equals(call.Call, AskCall, StringComparison.Ordinal))
                return ScriptReplyMessage.Failure(call?.Id ?? 0, "Unknown call '" + call?.Call + "'.");

            try
            {
                return await AskAsync(call, stop).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                return Fail(call.Id, ex.Message);
            }
        }

        /// <summary>Writes the one Usage record of the script run; <paramref name="interruption"/> is null when the script finished, and a run that never asked a model writes nothing.</summary>
        internal async Task RecordUsageAsync(UsageOutcome? interruption)
        {
            if (_usageRecorder == null || Volatile.Read(ref _calls) == 0)
                return;

            try
            {
                UsageCallContext scope = UsageRequestScope.Current;
                ScriptsModelConfig model = _config.Model;
                UsageOutcome outcome = interruption ?? (_firstError != null ? UsageOutcome.Error : UsageOutcome.Ok);

                var record = new UsageRecord
                {
                    Timestamp = _startedUtc,
                    SessionId = scope?.SessionId,
                    RequestId = scope?.RequestId,
                    Source = UsageSource.Script,
                    Origin = scope?.EffectiveOrigin ?? UsageOrigins.Chat,
                    Provider = model?.ProviderType,
                    BaseUrl = model?.BaseUrl,
                    Model = model?.ModelId,
                    DurationMs = _elapsed.ElapsedMilliseconds,
                    Outcome = outcome,
                    Error = outcome == UsageOutcome.Error && _firstError != null ? UsageOutcomeMapper.FirstLine(_firstError) : null
                };

                _usage.ApplyTo(record);

                await _usageRecorder.AppendAsync(record, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                InternalLogger.Warn("ScriptLlmService: failed to record the usage of a script run", ex);
            }
        }

        private async Task<ScriptReplyMessage> AskAsync(ScriptCallMessage call, CancellationToken stop)
        {
            if (!_config.EnableModelCalls)
                return Fail(call.Id, DisabledMessage);

            ScriptsModelConfig model = _config.Model;
            if (model == null || string.IsNullOrWhiteSpace(model.ProviderType) || string.IsNullOrWhiteSpace(model.BaseUrl))
                return Fail(call.Id, "The script model connection is not configured in the C# Scripts settings: provider type and address are required.");

            if (string.IsNullOrWhiteSpace(model.ModelId))
                return Fail(call.Id, "The script model is not chosen in the C# Scripts settings.");

            List<string> args = call.Arguments ?? new List<string>();
            string system = Arg(args, 0);
            string text = Arg(args, 1);
            List<string> toolNames = ReadToolNames(args);

            if (string.IsNullOrWhiteSpace(system))
                return Fail(call.Id, "Llm.Ask needs a system prompt: an empty one would use the prompt of the main chat.");

            int limit = _config.MaxModelCalls > 0 ? _config.MaxModelCalls : ScriptsConfigFile.DefaultMaxModelCalls;
            if (_calls >= limit)
                return Fail(call.Id, $"The script reached the limit of {limit} model calls per run (C# Scripts settings).");

            string toolProblem = ValidateTools(toolNames);
            if (toolProblem != null)
                return Fail(call.Id, toolProblem);

            if (!TryParseOptions(Arg(args, 2), out ScriptLlmOptions options, out string optionsProblem))
                return Fail(call.Id, optionsProblem);

            Interlocked.Increment(ref _calls);
            ReportProgress();

            var request = new SubAgentRunRequest
            {
                AgentName = AgentName,
                Prompt = text,
                System = system,
                ProviderType = model.ProviderType,
                BaseUrl = model.BaseUrl,
                ApiKey = model.ApiKey ?? string.Empty,
                Headers = model.Headers,
                Model = model.ModelId,
                Temperature = options?.Temperature,
                ReasoningEffort = options?.ReasoningEffort,
                MaxTokens = options?.MaxTokens,
                MaxRounds = options?.MaxRounds,
                TimeoutSeconds = options?.TimeoutSeconds ?? NoTimeout,
                AllowedTools = toolNames,
                Usage = _usage,
                LogsFolder = string.IsNullOrWhiteSpace(_chatFolder) ? null : Path.Combine(_chatFolder, LogsFolderName),
                SkipModelProfile = true
            };

            UsageCallContext scope = UsageRequestScope.Current;
            if (scope != null)
            {
                request.ParentSessionId = scope.SessionId;
                request.RequestId = scope.RequestId;
                request.Origin = scope.Origin;
            }

            ISubAgentsService service = _subAgents?.Invoke();
            if (service == null)
                return Fail(call.Id, "The model calls are not available in this run.");

            SubAgentsRunResponse response = await service.ExecutePromptAsync(request, stop).ConfigureAwait(false);

            if (response == null)
                return Fail(call.Id, "The model returned no answer.");

            if (!response.Success)
                return Fail(call.Id, string.IsNullOrWhiteSpace(response.Error) ? "The model call failed." : response.Error);

            return new ScriptReplyMessage { Id = call.Id, Ok = true, Value = response.Content ?? string.Empty };
        }

        /// <summary>Every name must be an enabled read-only built-in tool that is not one of <see cref="RefusedTools"/>.</summary>
        private string ValidateTools(List<string> toolNames)
        {
            if (toolNames.Count == 0)
                return null;

            if (!string.Equals(ScriptsModelToolAccess.Normalize(_config.ModelToolAccess), ScriptsModelToolAccess.Read, StringComparison.Ordinal))
                return ToolsDisabledMessage;

            IBuiltInVsToolProvider provider = _builtInTools?.Invoke();
            if (provider == null)
                return "The built-in tools are not available in this run, so a script model cannot call any.";

            IReadOnlyList<ToolDefinition> offered = provider.GetAllToolDefinitions();

            foreach (string name in toolNames)
            {
                if (RefusedTools.TryGetValue(name, out string reason))
                    return $"Tool '{name}' is not allowed for script models: {reason}.";

                if (!provider.ToolExists(name) || provider.GetToolAccessLevel(name) != ToolAccessLevel.ReadOnly)
                    return $"Tool '{name}' is not allowed for script models: only read-only built-in tools can be called.";

                if (!offered.Any(def => def != null && string.Equals(def.Name, name, StringComparison.OrdinalIgnoreCase)))
                    return $"Tool '{name}' is switched off or not available in this workspace, so a script model cannot call it.";
            }

            return null;
        }

        private ScriptReplyMessage Fail(int id, string error)
        {
            if (_firstError == null)
                _firstError = error;

            return ScriptReplyMessage.Failure(id, error);
        }

        /// <summary>Reports the call counter at most once a second, so the chat shows <c>Model calls: 120</c> without flooding it.</summary>
        private void ReportProgress()
        {
            if (_progress == null)
                return;

            long now = _elapsed.ElapsedMilliseconds;
            if (_lastReportMs >= 0 && now - _lastReportMs < ProgressInterval.TotalMilliseconds)
                return;

            string message = "Model calls: " + Volatile.Read(ref _calls).ToString(CultureInfo.InvariantCulture);
            _lastReportMs = now;

            if (string.Equals(message, _lastProgress, StringComparison.Ordinal))
                return;

            _lastProgress = message;
            _progress.Report(new ToolActivityEvent { ToolName = RunCSharpScript.Name, Message = message });
        }

        private static string Arg(List<string> args, int index)
        {
            return index >= 0 && index < args.Count ? args[index] ?? string.Empty : string.Empty;
        }

        private static List<string> ReadToolNames(List<string> args)
        {
            var names = new List<string>();
            for (int i = 3; i < args.Count; i++)
            {
                string name = args[i]?.Trim();
                if (!string.IsNullOrEmpty(name))
                    names.Add(name);
            }

            return names;
        }

        private static bool TryParseOptions(string json, out ScriptLlmOptions options, out string problem)
        {
            options = null;
            problem = null;

            if (string.IsNullOrWhiteSpace(json) || string.Equals(json.Trim(), "{}", StringComparison.Ordinal))
                return true;

            try
            {
                options = JsonConvert.DeserializeObject<ScriptLlmOptions>(json);
                problem = RangeProblem("MaxRounds", options?.MaxRounds, MaxRoundsLimit)
                    ?? RangeProblem("TimeoutSeconds", options?.TimeoutSeconds, ScriptsConfigFile.MaxTimeoutSeconds);
                return problem == null;
            }
            catch (JsonException ex)
            {
                problem = "Llm.Ask options are not valid JSON: " + ex.Message;
                return false;
            }
        }

        private static string RangeProblem(string name, int? value, int max)
        {
            return value == null || (value >= 1 && value <= max)
                ? null
                : $"LlmOptions.{name} must be from 1 to {max.ToString(CultureInfo.InvariantCulture)}, not {value.Value.ToString(CultureInfo.InvariantCulture)}.";
        }

        /// <summary>Options of one call, as <c>LlmOptions</c> of the script host serializes them.</summary>
        private sealed class ScriptLlmOptions
        {
            public double? Temperature { get; set; }

            public string ReasoningEffort { get; set; }

            public int? MaxTokens { get; set; }

            public int? MaxRounds { get; set; }

            public int? TimeoutSeconds { get; set; }
        }
    }
}
