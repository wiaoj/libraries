using Microsoft.AspNetCore.Builder;


namespace Wiaoj.Modulith.AspNetCore.Internal;
/// <summary>
/// Wraps <see cref="IModuleCatalog"/> and adds web-specific <see cref="IWebModule"/>
/// configuration orchestration.
/// Registered as a singleton by <c>AddModulithAspNetCore()</c>.
/// </summary>
internal sealed class WebModuleRegistry(IModuleCatalog catalog) {

    private readonly IReadOnlyList<IWebModule> _webModules = [.. catalog.Modules.OfType<IWebModule>()];

    /// <summary>
    /// Invokes <see cref="IWebModule.ConfigureAsync"/> on all web modules in boot order.
    /// Called by <c>UseModulithAsync()</c>.
    /// </summary>
    public async Task ConfigureAsync(IApplicationBuilder app) {
        foreach(IWebModule module in this._webModules)
           await module.ConfigureAsync(app);
    }
}