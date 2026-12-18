using Microsoft.Extensions.DependencyInjection;
using Wiaoj.RateLimiting.DependencyInjection;
using Wiaoj.RateLimiting.Internal;

namespace Wiaoj.RateLimiting;

/// <summary>Registers named, request-based policies independently of marker policies.</summary>
public static class PartitionedRateLimitingBuilderExtensions {
    /// <summary>Returns the root scope. The tree is sealed at first resolution.</summary>
    public static IPartitionedRateLimitPolicyBuilder<TRequest> AddPartitionedPolicy<TRequest>(
        this IRateLimitingBuilder builder, string name) where TRequest : notnull {
        Validate<TRequest>(builder, name);
        PartitionedRateLimitPolicyBuilder<TRequest> root = new();
        Register(builder, name, _ => root.Build());
        return root;
    }

    /// <summary>Configures and validates the tree immediately.</summary>
    public static IRateLimitingBuilder AddPartitionedPolicy<TRequest>(
        this IRateLimitingBuilder builder, string name,
        Action<IPartitionedRateLimitPolicyBuilder<TRequest>> configure) where TRequest : notnull {
        ArgumentNullException.ThrowIfNull(configure);
        Validate<TRequest>(builder, name);
        PartitionedRateLimitPolicyBuilder<TRequest> root = new();
        configure(root);
        PartitionRule<TRequest, BucketSettings>[] rules = root.Build();
        Register(builder, name, _ => rules);
        return builder;
    }

    /// <summary>Configures the tree once at singleton activation using the root provider. Use singleton dependencies only.</summary>
    public static IRateLimitingBuilder AddPartitionedPolicy<TRequest>(
        this IRateLimitingBuilder builder, string name, Action<IServiceProvider, IPartitionedRateLimitPolicyBuilder<TRequest>> configure)
        where TRequest : notnull {
        ArgumentNullException.ThrowIfNull(configure);
        Validate<TRequest>(builder, name);
        Register<TRequest>(builder, name, sp => {
            PartitionedRateLimitPolicyBuilder<TRequest> root = new();
            configure(sp, root);
            return root.Build();
        });
        return builder;
    }

    private static void Validate<TRequest>(IRateLimitingBuilder builder, string name) where TRequest : notnull {
        ArgumentNullException.ThrowIfNull(builder);
        PartitionKey.ValidateName(name);
        if(builder.Services.Any(x => x.ServiceType == typeof(IPartitionedRateLimiter<TRequest>) && name.Equals(x.ServiceKey))) {
            throw new InvalidOperationException("A partitioned policy with this name and request type is already registered.");
        }
    }

    private static void Register<TRequest>(IRateLimitingBuilder builder, string name,
        Func<IServiceProvider, PartitionRule<TRequest, BucketSettings>[]> build) where TRequest : notnull {
        builder.Services.AddKeyedSingleton<IPartitionedRateLimiter<TRequest>>(name, (sp, _) =>
            new PartitionedRateLimiter<TRequest>(name, build(sp), sp.GetRequiredService<TimeProvider>()));
    }
}
