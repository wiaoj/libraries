using Microsoft.Extensions.Logging;
using Wiaoj.LoadBalancing.Internal;
using Microsoft.Extensions.DependencyInjection;
using Wiaoj.Preconditions;

namespace Wiaoj.LoadBalancing;

public static partial class LoadBalancingBuilderExtensions {
    /// <summary>Registers one provider-owned unkeyed coalescing executor, using the default selection context.</summary>
    public static ILoadBalancingBuilder AddCoalescingExecutor<TKey, TEndpoint, TResult>(
        this ILoadBalancingBuilder builder,
        Func<TEndpoint, TKey, CancellationToken, ValueTask<TResult>> operation,
        int maxConcurrentKeys, TimeSpan timeout)
        where TKey : notnull =>
        builder.AddCoalescingExecutor(operation, maxConcurrentKeys, timeout, static _ => default);

    /// <summary>Registers one provider-owned unkeyed executor, deriving the selection context from each work key.</summary>
    /// <remarks>A complete repeated registration retains the first operation and context factory.</remarks>
    public static ILoadBalancingBuilder AddCoalescingExecutor<TKey, TEndpoint, TResult>(
        this ILoadBalancingBuilder builder,
        Func<TEndpoint, TKey, CancellationToken, ValueTask<TResult>> operation,
        int maxConcurrentKeys, TimeSpan timeout,
        Func<TKey, LoadBalancingContext> contextFactory)
        where TKey : notnull =>
        RegisterEndpointExecutor(builder, null, operation, maxConcurrentKeys, timeout, contextFactory);

    /// <summary>Registers an executor using the selector at the exact DI key and the default selection context.</summary>
    public static ILoadBalancingBuilder AddKeyedCoalescingExecutor<TKey, TEndpoint, TResult>(
        this ILoadBalancingBuilder builder, object serviceKey,
        Func<TEndpoint, TKey, CancellationToken, ValueTask<TResult>> operation,
        int maxConcurrentKeys, TimeSpan timeout)
        where TKey : notnull =>
        builder.AddKeyedCoalescingExecutor(serviceKey, operation, maxConcurrentKeys, timeout, static _ => default);

    /// <summary>Registers an executor at the exact DI key, deriving the selection context from each work key.</summary>
    /// <remarks>The service key identifies DI services; the work key identifies equivalent in-flight operations.</remarks>
    public static ILoadBalancingBuilder AddKeyedCoalescingExecutor<TKey, TEndpoint, TResult>(
        this ILoadBalancingBuilder builder, object serviceKey,
        Func<TEndpoint, TKey, CancellationToken, ValueTask<TResult>> operation,
        int maxConcurrentKeys, TimeSpan timeout,
        Func<TKey, LoadBalancingContext> contextFactory)
        where TKey : notnull {
        ValidateServiceKey(serviceKey);
        return RegisterEndpointExecutor(builder, serviceKey, operation, maxConcurrentKeys, timeout, contextFactory);
    }

    /// <summary>Registers a provider-owned executor whose operation receives the acquired lease.</summary>
    /// <remarks>The factory receives the root provider. The executor owns and releases the borrowed lease.</remarks>
    public static ILoadBalancingBuilder AddCoalescingExecutor<TKey, TEndpoint, TResult>(
        this ILoadBalancingBuilder builder,
        Func<IServiceProvider, Func<ILoadBalancerLease<TEndpoint>, TKey, CancellationToken, ValueTask<TResult>>> operationFactory,
        int maxConcurrentKeys, TimeSpan timeout)
        where TKey : notnull =>
        builder.AddCoalescingExecutor(operationFactory, maxConcurrentKeys, timeout, static _ => default);

    /// <summary>Registers a lease-aware executor that derives the selection context from each work key.</summary>
    /// <remarks>The factory runs once at singleton activation; never dispose or retain the borrowed lease.</remarks>
    public static ILoadBalancingBuilder AddCoalescingExecutor<TKey, TEndpoint, TResult>(
        this ILoadBalancingBuilder builder,
        Func<IServiceProvider, Func<ILoadBalancerLease<TEndpoint>, TKey, CancellationToken, ValueTask<TResult>>> operationFactory,
        int maxConcurrentKeys, TimeSpan timeout,
        Func<TKey, LoadBalancingContext> contextFactory)
        where TKey : notnull =>
        RegisterExecutor(builder, null, operationFactory, maxConcurrentKeys, timeout, contextFactory, nameof(operationFactory));

    /// <summary>Registers a lease-aware executor using the selector at the exact DI key.</summary>
    /// <remarks>The factory receives the root provider. The executor owns and releases the borrowed lease.</remarks>
    public static ILoadBalancingBuilder AddKeyedCoalescingExecutor<TKey, TEndpoint, TResult>(
        this ILoadBalancingBuilder builder, object serviceKey,
        Func<IServiceProvider, Func<ILoadBalancerLease<TEndpoint>, TKey, CancellationToken, ValueTask<TResult>>> operationFactory,
        int maxConcurrentKeys, TimeSpan timeout)
        where TKey : notnull =>
        builder.AddKeyedCoalescingExecutor(serviceKey, operationFactory, maxConcurrentKeys, timeout, static _ => default);

    /// <summary>Registers a lease-aware executor at the exact DI key with a work-key context factory.</summary>
    /// <remarks>The factory runs once at singleton activation; never dispose or retain the borrowed lease.</remarks>
    public static ILoadBalancingBuilder AddKeyedCoalescingExecutor<TKey, TEndpoint, TResult>(
        this ILoadBalancingBuilder builder, object serviceKey,
        Func<IServiceProvider, Func<ILoadBalancerLease<TEndpoint>, TKey, CancellationToken, ValueTask<TResult>>> operationFactory,
        int maxConcurrentKeys, TimeSpan timeout,
        Func<TKey, LoadBalancingContext> contextFactory)
        where TKey : notnull {
        ValidateServiceKey(serviceKey);
        return RegisterExecutor(builder, serviceKey, operationFactory, maxConcurrentKeys, timeout, contextFactory,
            nameof(operationFactory));
    }

    private static ILoadBalancingBuilder RegisterEndpointExecutor<TKey, TEndpoint, TResult>(
        ILoadBalancingBuilder builder,
        object? serviceKey,
        Func<TEndpoint, TKey, CancellationToken, ValueTask<TResult>> operation,
        int maxConcurrentKeys,
        TimeSpan timeout,
        Func<TKey, LoadBalancingContext> contextFactory)
        where TKey : notnull =>
        RegisterExecutor<TKey, TEndpoint, TResult>(builder, serviceKey,
            operation is null ? null : _ => CoalescingExecutor<TKey, TEndpoint, TResult>.AsLeaseOperation(operation),
            maxConcurrentKeys, timeout, contextFactory, nameof(operation));

    private static ILoadBalancingBuilder RegisterExecutor<TKey, TEndpoint, TResult>(
        ILoadBalancingBuilder builder,
        object? serviceKey,
        Func<IServiceProvider, Func<ILoadBalancerLease<TEndpoint>, TKey, CancellationToken, ValueTask<TResult>>>? operationFactory,
        int maxConcurrentKeys,
        TimeSpan timeout,
        Func<TKey, LoadBalancingContext> contextFactory,
        string operationParameter)
        where TKey : notnull {
        Preca.ThrowIfNull(builder);
        IServiceCollection services = builder.Services;
        if(serviceKey is not null)
            RequireExactKeyedSelector<TEndpoint>(services, serviceKey);
        if(HasCompleteRegistration<ICoalescingExecutor<TKey, TResult>>(services, serviceKey, typeof(TEndpoint)))
            return builder;

        Preca.ThrowIfNull(operationFactory, operationParameter, static parameter => new ArgumentNullException(parameter));
        Preca.ThrowIfNull(contextFactory);
        AddRegistration<ICoalescingExecutor<TKey, TResult>>(services, serviceKey, typeof(TEndpoint),
            Singleton<ICoalescingExecutor<TKey, TResult>>(serviceKey, provider => {
                var selector = GetRequired<ILoadBalancer<TEndpoint>>(provider, serviceKey);
                var operation = operationFactory(provider) ??
                    throw new InvalidOperationException("The coalescing operation factory returned null.");
                return CoalescingExecutor<TKey, TEndpoint, TResult>.CreateWithLease(selector, operation,
                    maxConcurrentKeys, timeout, provider.GetService<TimeProvider>() ?? TimeProvider.System,
                    contextFactory, LoadBalancingInstrumentation.Logger(provider.GetService<ILoggerFactory>()));
            }));
        return builder;
    }

    private static void RequireExactKeyedSelector<TEndpoint>(IServiceCollection services, object serviceKey) {
        Type selector = typeof(ILoadBalancer<TEndpoint>);
        if(services.Count(descriptor => descriptor.ServiceType == selector && MatchesKey(descriptor, serviceKey)) != 1) {
            throw new InvalidOperationException(
                $"A keyed executor requires exactly one closed keyed '{selector}' registration for the same service key.");
        }
    }
}
