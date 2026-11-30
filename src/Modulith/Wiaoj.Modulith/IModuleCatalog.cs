namespace Wiaoj.Modulith;

/// <summary>
/// The read-only list of active modules registered by <c>AddModulith</c>.
/// </summary>
public interface IModuleCatalog {
    /// <summary>Gets the active modules in dependency order.</summary>
    IReadOnlyList<IModule> Modules { get; }
}
