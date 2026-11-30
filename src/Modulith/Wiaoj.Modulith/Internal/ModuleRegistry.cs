namespace Wiaoj.Modulith.Internal;

internal sealed class ModuleRegistry : IModuleCatalog {
    public IReadOnlyList<IModule> Modules { get; }
    internal IReadOnlyList<IModuleLifecycle> LifecycleModules { get; }
    internal IReadOnlyList<SkippedModuleInfo> SkippedModules { get; }

    internal ModuleRegistry(IReadOnlyList<IModule> modules, IReadOnlyList<SkippedModuleInfo> skippedModules) {
        this.Modules = Array.AsReadOnly(modules.ToArray());
        this.LifecycleModules = modules.OfType<IModuleLifecycle>().ToList();
        this.SkippedModules = skippedModules;
    }
}
