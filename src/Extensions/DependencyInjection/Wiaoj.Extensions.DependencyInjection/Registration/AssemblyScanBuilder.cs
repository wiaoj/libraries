using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using Wiaoj.Extensions.DependencyInjection;

namespace Wiaoj.Extensions.DependencyInjection.Registration;

internal sealed class AssemblyScanBuilder : IAssemblyScanBuilder {
    private readonly IServiceCollection _services;
    private readonly List<Assembly> _assemblies = [];
    private Func<Type, bool> _predicate = _ => true;
    private bool _asImplementedInterfaces = false;
    private ServiceLifetime _lifetime = ServiceLifetime.Scoped;

    public AssemblyScanBuilder(IServiceCollection services) {
        this._services = services;
    }

    public IAssemblyScanBuilder FromAssemblyOf<T>() {
        this._assemblies.Add(typeof(T).Assembly);
        return this;
    }

    public IAssemblyScanBuilder FromAssemblies(params Assembly[] assemblies) {
        this._assemblies.AddRange(assemblies);
        return this;
    }

    public IAssemblyScanBuilder AddClasses(Func<Type, bool>? predicate = null) {
        if(predicate != null) this._predicate = predicate;
        return this;
    }

    public IAssemblyScanBuilder AsImplementedInterfaces() {
        this._asImplementedInterfaces = true;
        return this;
    }

    public IAssemblyScanBuilder AsSelf() {
        this._asImplementedInterfaces = false;
        return this;
    }

    public IAssemblyScanBuilder WithLifetime(ServiceLifetime lifetime) {
        this._lifetime = lifetime;
        return this;
    }

    /// <summary>
    /// Executes the scanning and registration logic.
    /// </summary>
    [RequiresUnreferencedCode(AssemblyScanningExtensions.ScanTrimmingMessage)]
    internal void Register() {
        foreach(Assembly assembly in this._assemblies) {
            foreach(Type implementationType in assembly.GetExportedTypes()) {
                if(!implementationType.IsClass || implementationType.IsAbstract || !this._predicate(implementationType)) {
                    continue;
                }

                if(this._asImplementedInterfaces) {
                    foreach(Type interfaceType in implementationType.GetInterfaces()) {
                        this._services.TryAdd(new ServiceDescriptor(interfaceType, implementationType, this._lifetime));
                    }
                }
                else {
                    this._services.TryAdd(new ServiceDescriptor(implementationType, implementationType, this._lifetime));
                }
            }
        }
    }
}
