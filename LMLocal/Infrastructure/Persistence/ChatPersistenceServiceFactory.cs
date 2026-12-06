using System;
using LMLocal.Application.Abstractions.Ports;

namespace LMLocal.Infrastructure.Persistence
{
    /// <summary>
    /// Default <see cref="IChatPersistenceFactory"/> implementation.
    /// </summary>
    internal class ChatPersistenceServiceFactory : IChatPersistenceFactory
    {
        private readonly ISettingsManager _settingsManager;
        private readonly IFileSystem _fileSystem;

        /// <summary>
        /// Creates the factory of the services that write outside the chat history directory, such as the subagent logs, which keep the hourly files of the earlier layout.
        /// </summary>
        public ChatPersistenceServiceFactory(ISettingsManager settingsManager, IFileSystem fileSystem)
        {
            _settingsManager = settingsManager;
            _fileSystem = fileSystem;
        }

        public IChatPersistenceService Create(string explicitDirectory)
        {
            return new ChatPersistenceService(
                _settingsManager,
                _fileSystem,
                explicitDirectory,
                FileLockManager.Shared,
                hourlyLayout: true);
        }
    }
}
