using Microsoft.Extensions.DependencyInjection;
using Wiaoj.DistributedCounter;
using Wiaoj.RateLimiting.DependencyInjection;
using Wiaoj.RateLimiting.Internal;

#pragma warning disable IDE0130 // Namespace does not match folder structure - The public builder contract lives in the package root namespace; only its implementation is grouped under DependencyInjection.
namespace Wiaoj.RateLimiting;
#pragma warning restore IDE0130 // Namespace does not match folder structure

/// <summary>Registers request policies with time quotas, local concurrency limits or both.</summary>
public static class RequestPolicyBuilderExtensions {
    /// <summary>Starts the unkeyed request policy. Resolve IRequestLimiter&lt;TRequest&gt; directly.</summary>
    public static IRequestPolicyBuilder<TRequest> AddPolicy<TRequest>(this IRateLimitingBuilder builder) where TRequest : notnull {
        RequestPolicyBuilder<TRequest> policy = new();
        Register<TRequest>(builder, DefaultName<TRequest>(builder), _ => policy.Compile());
        return policy;
    }

    /// <summary>Configures and validates the default policy for this request type immediately.</summary>
    public static IRateLimitingBuilder AddPolicy<TRequest>(this IRateLimitingBuilder builder,
        Action<IRequestPolicyBuilder<TRequest>> configure) where TRequest : notnull {
        ArgumentNullException.ThrowIfNull(configure);
        return Configure(builder, DefaultName<TRequest>(builder), configure);
    }

    /// <summary>Configures the unkeyed request policy once from singleton-safe dependencies.</summary>
    public static IRateLimitingBuilder AddPolicy<TRequest>(this IRateLimitingBuilder builder,
        Action<IServiceProvider, IRequestPolicyBuilder<TRequest>> configure) where TRequest : notnull {
        ArgumentNullException.ThrowIfNull(configure);
        Register<TRequest>(builder, DefaultName<TRequest>(builder), provider => Compile(provider, configure));
        return builder;
    }

    private static IRateLimitingBuilder Configure<TRequest>(IRateLimitingBuilder builder, string name,
        Action<IRequestPolicyBuilder<TRequest>> configure) where TRequest : notnull {
        RequestPolicyBuilder<TRequest> policy = new();
        // Reserve the shared counter path while user code can re-enter any registration overload.
        var reservation = ServiceDescriptor.Singleton(new PendingRequestPolicy<TRequest>());
        builder.Services.Add(reservation);
        try {
            configure(policy);
            var rules = policy.Compile();
            Register<TRequest>(builder, name, _ => rules);
        }
        finally {
            builder.Services.Remove(reservation);
        }
        return builder;
    }

    private static PartitionRule<TRequest, AdmissionSettings>[] Compile<TRequest>(IServiceProvider provider,
        Action<IServiceProvider, IRequestPolicyBuilder<TRequest>> configure) where TRequest : notnull {
        RequestPolicyBuilder<TRequest> policy = new();
        configure(provider, policy);
        return policy.Compile();
    }

    private static string DefaultName<TRequest>(IRateLimitingBuilder builder) where TRequest : notnull {
        ArgumentNullException.ThrowIfNull(builder);
        string name = RequestType<TRequest>.StorageName;
        if(builder.Services.Any(d => (!d.IsKeyedService && d.ServiceType == typeof(IRequestLimiter<TRequest>))
            || (d.ServiceType == typeof(PendingRequestPolicy<TRequest>) && !d.IsKeyedService)))
            throw new InvalidOperationException("A default request policy already exists.");
        return name;
    }

    private sealed class PendingRequestPolicy<TRequest>;

    private static void Register<TRequest>(IRateLimitingBuilder builder, string name,
        Func<IServiceProvider, PartitionRule<TRequest, AdmissionSettings>[]> compile) where TRequest : notnull {
        // Post-configure so the request counter's immediate strategy is applied after every Configure,
        // including a user ConfigureCounters registration for the same namespaced counter.
        string counterName = "rq1_" + PartitionKey.Root(name);
        builder.Services.PostConfigure<DistributedCounterOptions>(options => options.AddImmediateCounter(counterName));
        IRequestLimiter<TRequest> Create(IServiceProvider provider) =>
            new AdmissionLimiter<TRequest>(name, compile(provider), provider, counterName, RequestType<TRequest>.ShortName);
        builder.Services.AddSingleton<IRequestLimiter<TRequest>>(Create);
    }
}
