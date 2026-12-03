using System.Threading;
using System.Threading.Tasks;

namespace LMLocal.Application.Abstractions.Ports
{
    /// <summary>Clears the state a new chat session must not inherit from the previous one.</summary>
    public interface ISessionResetter
    {
        /// <summary>Resets the tool state of the previous session; called before the new session runs.</summary>
        Task ResetForNewSessionAsync(CancellationToken cancellationToken);
    }
}
