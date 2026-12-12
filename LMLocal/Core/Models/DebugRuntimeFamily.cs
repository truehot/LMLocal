namespace LMLocal.Core.Models
{
    /// <summary>Family of the runtime a frame belongs to; C++/CLI and mixed mode are reported as native, because the automation model does not separate them.</summary>
    public enum DebugRuntimeFamily
    {
        /// <summary>No language or an unrecognized one: name and type only, no value is evaluated.</summary>
        Unknown = 0,

        /// <summary>Managed .NET runtime: the DTE exception reader and the managed value rules apply.</summary>
        Managed,

        /// <summary>Python runtime: no .NET expression is evaluated on its frames.</summary>
        Python,

        /// <summary>Native C++ runtime: built-in numeric types only.</summary>
        Native
    }
}
