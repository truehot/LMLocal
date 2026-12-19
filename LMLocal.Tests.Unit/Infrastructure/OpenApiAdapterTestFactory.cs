using System.Collections.Generic;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.HttpWrapper;
using LMLocal.Infrastructure.LlmApi;
using LMLocal.Infrastructure.Providers;
using LMLocal.Infrastructure.Tooling;
using Moq;

namespace LMLocal.Tests.Unit.Infrastructure
{
    /// <summary>Builds an adapter with test doubles for the dependencies a test does not care about.</summary>
    internal static class OpenApiAdapterTestFactory
    {
        /// <summary>Creates an adapter; an empty tool queue provider and a non-functional temporary client factory stand in when none is given.</summary>
        public static OpenApiAdapter Create(
            IHttpClientWrapper httpClientWrapper,
            ISettingsManager settingsManager,
            ITemporaryHttpClientFactory temporaryHttpClientFactory = null,
            IToolQueueProvider toolQueueProvider = null,
            IProvidersConfigManager providersConfigManager = null,
            IChatPersistenceService chatPersistenceService = null)
        {
            return new OpenApiAdapter(
                httpClientWrapper,
                settingsManager,
                toolQueueProvider ?? EmptyToolQueueProvider(),
                temporaryHttpClientFactory ?? new Mock<ITemporaryHttpClientFactory>().Object,
                providersConfigManager,
                chatPersistenceService);
        }

        /// <summary>Returns a queue provider whose main chat queue holds no tools.</summary>
        public static IToolQueueProvider EmptyToolQueueProvider()
        {
            var mock = new Mock<IToolQueueProvider>();
            mock.Setup(p => p.GetMainQueue()).Returns(ToolQueue.Main(new List<ToolDefinition>()));
            return mock.Object;
        }
    }
}
