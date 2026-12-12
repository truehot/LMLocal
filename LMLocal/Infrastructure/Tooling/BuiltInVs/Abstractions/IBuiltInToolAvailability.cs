namespace LMLocal.Infrastructure.Tooling.BuiltInVs.Abstractions
{
    /// <summary>
    /// Optional contract for a built-in tool that is offered only while it can run; the properties are asked on every build
    /// of the tool list.
    /// </summary>
    internal interface IBuiltInToolAvailability
    {
        bool IsAvailable { get; }

        /// <summary>True when the settings make every call wait for a confirmation card; such a tool is not given to SubAgents.</summary>
        bool RequiresConfirmation { get; }
    }
}
