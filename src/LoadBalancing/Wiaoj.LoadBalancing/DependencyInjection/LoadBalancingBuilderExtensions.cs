using Microsoft.Extensions.Logging;
using Wiaoj.LoadBalancing.Internal;
using Microsoft.Extensions.DependencyInjection;
using Wiaoj.Preconditions;

namespace Wiaoj.LoadBalancing;

/// <summary>Explicit pool and executor registrations for a load balancing builder.</summary>
public static partial class LoadBalancingBuilderExtensions {
    /// <summary>
    /// Registers one unkeyed pool and selector per endpoint type as singletons in this provider.
    /// Consumers use IEndpointPool to manage the same registrations that ILoadBalancer selects from.
    /// ILoadBalancerDiagnostics resolves the same selector when detailed decisions are needed.
    /// </summary>
    /// <remarks>
    /// Repeating a complete registration is a no-op; the first configuration wins.
    /// A partial or competing unkeyed closed registration is rejected.
    /// This registration never starts a monitor or registers an HTTP handler.
    /// </remarks>
    public static ILoadBalancingBuilder AddPool<TEndpoint>(
        this ILoadBalancingBuilder builder,
        IEnumerable<EndpointDefinition<TEndpoint>> definitions,
        Func<IServiceProvider, ILoadBalancingPolicy<TEndpoint>> createPolicy) =>
        RegisterPool(builder, null, definitions, createPolicy, configure: null);

    /// <summary>Registers an unkeyed pool and selector with explicit settings.</summary>
    /// <remarks>The callback runs only for a new registration, before any descriptors are added.</remarks>
    public static ILoadBalancingBuilder AddPool<TEndpoint>(
        this ILoadBalancingBuilder builder,
        IEnumerable<EndpointDefinition<TEndpoint>> definitions,
        Func<IServiceProvider, ILoadBalancingPolicy<TEndpoint>> createPolicy,
        Action<LoadBalancingRegistrationOptions<TEndpoint>> configure) {
        Preca.ThrowIfNull(configure);
        return RegisterPool(builder, null, definitions, createPolicy, configure);
    }

    /// <summary>Registers a singleton pool and selector together under one exact DI key.</summary>
    /// <remarks>
    /// Distinct keys have separate registrations and lease accounting. A complete repeat for an equal key
    /// keeps the first configuration. The DI key is not an authorization or tenant-isolation boundary.
    /// </remarks>
    public static ILoadBalancingBuilder AddKeyedPool<TEndpoint>(
        this ILoadBalancingBuilder builder,
        object serviceKey,
        IEnumerable<EndpointDefinition<TEndpoint>> definitions,
        Func<IServiceProvider, ILoadBalancingPolicy<TEndpoint>> createPolicy) {
        ValidateServiceKey(serviceKey);
        return RegisterPool(builder, serviceKey, definitions, createPolicy, configure: null);
    }

    /// <summary>Registers a pool and selector under a specific DI key with explicit settings.</summary>
    /// <remarks>The callback runs only for a new registration of the key, before any descriptors are added.</remarks>
    public static ILoadBalancingBuilder AddKeyedPool<TEndpoint>(
        this ILoadBalancingBuilder builder,
        object serviceKey,
        IEnumerable<EndpointDefinition<TEndpoint>> definitions,
        Func<IServiceProvider, ILoadBalancingPolicy<TEndpoint>> createPolicy,
        Action<LoadBalancingRegistrationOptions<TEndpoint>> configure) {
        ValidateServiceKey(serviceKey);
        Preca.ThrowIfNull(configure);
        return RegisterPool(builder, serviceKey, definitions, createPolicy, configure);
    }

    private static ILoadBalancingBuilder RegisterPool<TEndpoint>(
        ILoadBalancingBuilder builder,
        object? serviceKey,
        IEnumerable<EndpointDefinition<TEndpoint>> definitions,
        Func<IServiceProvider, ILoadBalancingPolicy<TEndpoint>> createPolicy,
        Action<LoadBalancingRegistrationOptions<TEndpoint>>? configure) =>
        RegisterPool(builder, serviceKey, () => {
            Preca.ThrowIfNull(definitions);
            Preca.ThrowIfNull(createPolicy);
            EndpointDefinition<TEndpoint>[] snapshot = [.. definitions];
            return _ => snapshot;
        }, createPolicy, configure);

    private static ILoadBalancingBuilder RegisterPool<TEndpoint>(
        ILoadBalancingBuilder builder,
        object? serviceKey,
        Func<Func<IServiceProvider, EndpointDefinition<TEndpoint>[]>> prepareDefinitions,
        Func<IServiceProvider, ILoadBalancingPolicy<TEndpoint>> createPolicy,
        Action<LoadBalancingRegistrationOptions<TEndpoint>>? configure) {
        Preca.ThrowIfNull(builder);
        IServiceCollection services = builder.Services;
        if(IsAlreadyRegistered())
            return builder;

        var createSnapshot = prepareDefinitions();
        EndpointPoolOptions poolOptions = EndpointPoolOptions.Default;
        LoadBalancerOptions<TEndpoint> selectorOptions = LoadBalancerOptions<TEndpoint>.Default;
        if(configure is not null) {
            var registration = new LoadBalancingRegistrationOptions<TEndpoint>();
            configure(registration);
            // Application code may have registered the same contract while configuring it.
            if(IsAlreadyRegistered())
                return builder;
            poolOptions = registration.Pool;
            selectorOptions = registration.Selector;
        }
        AddRegistration<IEndpointPool<TEndpoint>>(services, serviceKey, typeof(TEndpoint),
            Singleton<EndpointPool<TEndpoint>>(serviceKey, provider => new(createSnapshot(provider), poolOptions,
                LoadBalancingInstrumentation.Logger(provider.GetService<ILoggerFactory>()))),
            Singleton<IEndpointPool<TEndpoint>>(serviceKey, provider => GetRequired<EndpointPool<TEndpoint>>(provider, serviceKey)),
            Singleton<ILoadBalancerDiagnostics<TEndpoint>>(serviceKey, provider => new LoadBalancer<TEndpoint>(
                GetRequired<EndpointPool<TEndpoint>>(provider, serviceKey), createPolicy(provider),
                selectorOptions)),
            Singleton<ILoadBalancer<TEndpoint>>(serviceKey,
                provider => GetRequired<ILoadBalancerDiagnostics<TEndpoint>>(provider, serviceKey)));
        return builder;

        bool IsAlreadyRegistered() => HasCompleteRegistration<IEndpointPool<TEndpoint>>(services, serviceKey,
            typeof(TEndpoint), typeof(EndpointPool<TEndpoint>), typeof(ILoadBalancer<TEndpoint>),
            typeof(ILoadBalancerDiagnostics<TEndpoint>));
    }
}
