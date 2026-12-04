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
        RegisterExecutor(builder, null, operation, maxConcurrentKeys, timeout, contextFactory);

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
        return RegisterExecutor(builder, serviceKey, operation, maxConcurrentKeys, timeout, contextFactory);
    }

    private static ILoadBalancingBuilder RegisterExecutor<TKey, TEndpoint, TResult>(
        ILoadBalancingBuilder builder,
        object? serviceKey,
        Func<TEndpoint, TKey, CancellationToken, ValueTask<TResult>> operation,
        int maxConcurrentKeys,
        TimeSpan timeout,
        Func<TKey, LoadBalancingContext> contextFactory)
        where TKey : notnull {
        Preca.ThrowIfNull(builder);
        IServiceCollection services = builder.Services;
        if(serviceKey is not null)
            RequireExactKeyedSelector<TEndpoint>(services, serviceKey);
        if(HasCompleteRegistration<ICoalescingExecutor<TKey, TResult>>(services, serviceKey, typeof(TEndpoint)))
            return builder;

        Preca.ThrowIfNull(operation);
        Preca.ThrowIfNull(contextFactory);
        AddRegistration<ICoalescingExecutor<TKey, TResult>>(services, serviceKey, typeof(TEndpoint),
            Singleton<ICoalescingExecutor<TKey, TResult>>(serviceKey, provider => new CoalescingExecutor<TKey, TEndpoint, TResult>(
                GetRequired<ILoadBalancer<TEndpoint>>(provider, serviceKey), operation, maxConcurrentKeys, timeout,
                TimeProvider.System, contextFactory, LoadBalancingInstrumentation.Logger(provider.GetService<ILoggerFactory>()))));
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
