using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;

namespace Wiaoj.Extensions.DependencyInjection;

/// <summary>
/// Defines a builder for configuring assembly scanning and service registration.
/// </summary>
public interface IAssemblyScanBuilder {
    /// <summary>
    /// Adds the assembly containing the specified type <typeparamref name="T"/> to the scanning list.
    /// </summary>
    /// <typeparam name="T">The type used to locate the assembly.</typeparam>
    IAssemblyScanBuilder FromAssemblyOf<T>();

    /// <summary>
    /// Adds the specified assemblies to the scanning list.
    /// </summary>
    /// <param name="assemblies">The assemblies to scan.</param>
    IAssemblyScanBuilder FromAssemblies(params Assembly[] assemblies);

    /// <summary>
    /// Filters the types to be registered using a predicate.
    /// </summary>
    /// <param name="predicate">A function to test each type; if true, the type is included.</param>
    IAssemblyScanBuilder AddClasses(Func<Type, bool>? predicate = null);

    /// <summary>
    /// Registers the found types as their implemented interfaces.
    /// </summary>
    IAssemblyScanBuilder AsImplementedInterfaces();

    /// <summary>
    /// Registers the found types as themselves.
    /// </summary>
    IAssemblyScanBuilder AsSelf();

    /// <summary>
    /// Specifies the lifetime for the registered services.
    /// </summary>
    /// <param name="lifetime">The <see cref="ServiceLifetime"/> to use.</param>
    IAssemblyScanBuilder WithLifetime(ServiceLifetime lifetime);
}
