using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;

namespace Wiaoj.Extensions.DependencyInjection;

/// <summary>
/// Convenience extensions for setting service lifetimes in a fluent way.
/// </summary>
public static class IAssemblyScanBuilderExtensions {
    /// <summary>
    /// Sets the lifetime to <see cref="ServiceLifetime.Singleton"/>.
    /// </summary>
    public static IAssemblyScanBuilder WithSingletonLifetime(this IAssemblyScanBuilder builder) {
        return builder.WithLifetime(ServiceLifetime.Singleton);
    }

    /// <summary>
    /// Sets the lifetime to <see cref="ServiceLifetime.Scoped"/>.
    /// </summary>
    public static IAssemblyScanBuilder WithScopedLifetime(this IAssemblyScanBuilder builder) {
        return builder.WithLifetime(ServiceLifetime.Scoped);
    }

    /// <summary>
    /// Sets the lifetime to <see cref="ServiceLifetime.Transient"/>.
    /// </summary>
    public static IAssemblyScanBuilder WithTransientLifetime(this IAssemblyScanBuilder builder) {
        return builder.WithLifetime(ServiceLifetime.Transient);
    }
}
