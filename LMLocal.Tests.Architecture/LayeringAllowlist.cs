using System.Collections.Generic;

namespace LMLocal.Tests.Architecture
{
    /// <summary>
    /// Known layering violations.
    /// </summary>
    internal static class LayeringAllowlist
    {
        /// <summary>Application type → the only Infrastructure types it may use; any other one fails the tests.</summary>
        public static readonly Dictionary<string, string[]> ApplicationToInfrastructure = new Dictionary<string, string[]>
        {
            ["LMLocal.Application.Autocompletions.AutocompletionsService"] = new[]
            {
                "LMLocal.Infrastructure.Autocompletions.IAutocompletionsConfigManager",
                "LMLocal.Infrastructure.LlmApi.IOpenApiAdapter",
                "LMLocal.Infrastructure.Providers.IProvidersConfigManager",
            },
            ["LMLocal.Application.Chat.HistoryCompactor"] = new[]
            {
                "LMLocal.Infrastructure.LlmApi.IOpenApiAdapter",
                "LMLocal.Infrastructure.LlmApi.Responses.AssistantMessage",
                "LMLocal.Infrastructure.LlmApi.Responses.ChatChoice",
                "LMLocal.Infrastructure.LlmApi.Responses.CompletionDetails",
                "LMLocal.Infrastructure.LlmApi.Responses.CompletionUsage",
                "LMLocal.Infrastructure.LlmApi.Responses.PromptDetails",
                "LMLocal.Infrastructure.LlmApi.Responses.SendChatResponse",
                "LMLocal.Infrastructure.ModelsConfig.IModelsConfigManager",
            },
            ["LMLocal.Application.ChatSession.ChatToolRoundRunner"] = new[]
            {
                "LMLocal.Infrastructure.Tooling.BuiltInVs.Snapshot.ISnapshotManager",
                "LMLocal.Infrastructure.Tooling.BuiltInVs.Snapshot.SnapshotFileChange",
            },
            ["LMLocal.Application.ChatSession.SessionManager"] = new[]
            {
                "LMLocal.Infrastructure.SubAgents.ISubAgentsConfigManager",
                "LMLocal.Infrastructure.Tooling.BuiltInVs.Common.ISearchResultCache",
                "LMLocal.Infrastructure.Tooling.BuiltInVs.Implementations.ITodoTool",
            },
            ["LMLocal.Application.ChatSessionStream.StreamingRoundService"] = new[]
            {
                "LMLocal.Infrastructure.LlmApi.IOpenApiAdapter",
                "LMLocal.Infrastructure.LlmApi.ProviderContext",
                "LMLocal.Infrastructure.LlmApi.Responses.StreamingResponse",
                "LMLocal.Infrastructure.ModelsConfig.IModelsConfigManager",
            },
            ["LMLocal.Application.ChatSessionStream.StreamRoundRequest"] = new[]
            {
                "LMLocal.Infrastructure.LlmApi.ProviderContext",
            },
            ["LMLocal.Application.ModelsList.IModelsListService"] = new[]
            {
                "LMLocal.Infrastructure.LlmApi.Responses.UnifiedListModelsResponse",
            },
            ["LMLocal.Application.ModelsList.ModelsListService"] = new[]
            {
                "LMLocal.Infrastructure.LlmApi.Converter.ModelResponseConverter",
                "LMLocal.Infrastructure.LlmApi.IOpenApiAdapter",
                "LMLocal.Infrastructure.LlmApi.Provider.ModelProvider",
                "LMLocal.Infrastructure.LlmApi.Provider.ProviderResolver",
                "LMLocal.Infrastructure.LlmApi.Responses.UnifiedListModelsResponse",
                "LMLocal.Infrastructure.LlmApi.Responses.UnifiedModelInfo",
                "LMLocal.Infrastructure.ModelsConfig.IModelsConfigManager",
            },
            ["LMLocal.Application.ModelsList.TestConnectionService"] = new[]
            {
                "LMLocal.Infrastructure.LlmApi.IOpenApiAdapter",
                "LMLocal.Infrastructure.LlmApi.Provider.ModelProvider",
                "LMLocal.Infrastructure.LlmApi.Provider.ProviderResolver",
                "LMLocal.Infrastructure.Security.ITestConnectionErrorClassifier",
            },
            ["LMLocal.Application.SubAgents.ReadRefs.ReadRefExpander"] = new[]
            {
                "LMLocal.Infrastructure.Persistence.IFileSystem",
            },
            ["LMLocal.Application.SubAgents.ReadRefs.ReadResultRecorder"] = new[]
            {
                "LMLocal.Infrastructure.Tooling.BuiltInVs.Implementations.ReadFileLines",
            },
            ["LMLocal.Application.SubAgents.ReadRefs.SearchResultRecorder"] = new[]
            {
                "LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Search.SearchMatch",
                "LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Search.SearchMultiTermResponse",
                "LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Search.SearchResult",
                "LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Search.SearchResultsResponse",
                "LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Search.SearchTextGroupFileInfo",
                "LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Search.SearchTextGroupResponse",
                "LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Search.SearchTextGroupResult",
            },
            ["LMLocal.Application.SubAgents.ReadRefs.SubAgentRunEvidence"] = new[]
            {
                "LMLocal.Infrastructure.Persistence.IFileSystem",
            },
            ["LMLocal.Application.SubAgents.ReadRefs.SymbolReferenceRecorder"] = new[]
            {
                "LMLocal.Infrastructure.Tooling.BuiltInVs.Implementations.GetSymbolInfo",
                "LMLocal.Infrastructure.Tooling.BuiltInVs.Implementations.GetSymbolInfoJs",
            },
            ["LMLocal.Application.SubAgents.SubAgentsService"] = new[]
            {
                "LMLocal.Infrastructure.LlmApi.ProviderContext",
                "LMLocal.Infrastructure.Persistence.IFileSystem",
            },
        };

        /// <summary>
        /// Commands → Infrastructure.DependencyInjection.
        /// </summary>
        public static readonly string[] CommandsToDependencyInjection = new string[0];
    }
}
