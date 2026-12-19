using Microsoft.Extensions.DependencyInjection.Extensions;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using Wiaoj.Extensions.DependencyInjection;
using Wiaoj.Extensions.DependencyInjection.Registration;

#pragma warning disable IDE0130 // Namespace does not match folder structure
namespace Microsoft.Extensions.DependencyInjection;
#pragma warning restore IDE0130

/// <summary>
/// Extension methods for assembly scanning capabilities.
/// </summary>
public static class AssemblyScanningExtensions {
    internal const string ScanTrimmingMessage =
        "Assembly scanning can miss exported types, interfaces, or constructors removed by trimming. Register services explicitly.";

    /// <summary>
    /// Scans assemblies and registers types based on the conventions defined in the configuration action.
    /// </summary>
    /// <param name="services">The <see cref="IServiceCollection"/> to add services to.</param>
    /// <param name="action">A delegate to configure the assembly scanning options.</param>
    /// <returns>The service collection for chaining.</returns>
    /// <remarks>Use explicit service registration in trimmed or Native AOT applications.</remarks>
    [RequiresUnreferencedCode(ScanTrimmingMessage)]
    public static IServiceCollection Scan(this IServiceCollection services, Action<IAssemblyScanBuilder> action) {
        AssemblyScanBuilder builder = new(services);

        // Configure the builder
        action(builder);

        // Execute the registration logic after configuration is complete
        builder.Register();

        return services;
    }
}
