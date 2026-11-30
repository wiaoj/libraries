using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Wiaoj.Resilience.Internal;

namespace Wiaoj.Resilience;

/// <summary>
/// Extension methods for registering retry policies on <see cref="IResilienceBuilder"/>.
/// </summary>
public static class RetryResilienceBuilderExtensions {
    /// <summary>Registers a named custom retry policy factory.</summary>
    public static IResilienceBuilder AddRetryPolicy(
        this IResilienceBuilder builder,
        string policyName,
        Func<IServiceProvider, IRetryStrategy> factory) {
        Preca.ThrowIfNull(builder);
        Preca.ThrowIfNullOrWhiteSpace(policyName);
        Preca.ThrowIfNull(factory);

        EnsureRetryServices(builder.Services);

        builder.Services.Configure<RetryResilienceOptions>(opt => {
            opt.Policies[policyName] = factory;
        });

        return builder;
    }

    /// <summary>Registers a strongly-typed custom retry policy factory.</summary>
    public static IResilienceBuilder AddRetryPolicy<TPolicy>(
        this IResilienceBuilder builder,
        Func<IServiceProvider, IRetryStrategy> factory) where TPolicy : notnull {
        Preca.ThrowIfNull(builder);
        Preca.ThrowIfNull(factory);

        EnsureRetryServices(builder.Services);

        builder.Services.Configure<RetryResilienceOptions>(opt => {
            opt.TypedPolicies[typeof(TPolicy)] = factory;
        });

        return builder;
    }

    /// <summary>Configures the default fallback custom retry policy factory.</summary>
    public static IResilienceBuilder UseDefaultRetryPolicy(
        this IResilienceBuilder builder,
        Func<IServiceProvider, IRetryStrategy> factory) {
        Preca.ThrowIfNull(builder);
        Preca.ThrowIfNull(factory);

        EnsureRetryServices(builder.Services);

        builder.Services.Configure<RetryResilienceOptions>(opt => {
            opt.DefaultPolicy = factory;
        });

        return builder;
    }

    /// <summary>Registers a retry policy by name using default <see cref="RetryOptions"/>.</summary>
    public static IResilienceBuilder AddRetry(this IResilienceBuilder builder, string policyName) {
        Preca.ThrowIfNull(builder);
        Preca.ThrowIfNullOrWhiteSpace(policyName);

        return builder.AddRetryPolicy(policyName, sp => CreateStrategy(sp, new RetryOptions()));
    }

    /// <summary>Registers a retry policy by name.</summary>
    public static IResilienceBuilder AddRetry(
        this IResilienceBuilder builder,
        string policyName,
        Action<RetryOptions> configure) {
        Preca.ThrowIfNull(builder);
        Preca.ThrowIfNullOrWhiteSpace(policyName);
        Preca.ThrowIfNull(configure);

        RetryOptions options = new();
        configure(options);
        options.Validate();

        return builder.AddRetryPolicy(policyName, sp => CreateStrategy(sp, options));
    }

    /// <summary>Registers a retry policy by name with service-provider-aware configuration.</summary>
    public static IResilienceBuilder AddRetry(
        this IResilienceBuilder builder,
        string policyName,
        Action<IServiceProvider, RetryOptions> configure) {
        Preca.ThrowIfNull(builder);
        Preca.ThrowIfNullOrWhiteSpace(policyName);
        Preca.ThrowIfNull(configure);

        return builder.AddRetryPolicy(policyName, sp => {
            RetryOptions options = new();
            configure(sp, options);
            options.Validate();
            return CreateStrategy(sp, options);
        });
    }

    /// <summary>Registers a retry policy with a strongly-typed policy tag using default <see cref="RetryOptions"/>.</summary>
    public static IResilienceBuilder AddRetry<TPolicy>(this IResilienceBuilder builder) where TPolicy : notnull {
        Preca.ThrowIfNull(builder);
        return builder.AddRetryPolicy<TPolicy>(sp => CreateStrategy(sp, new RetryOptions()));
    }

    /// <summary>Registers a retry policy with a strongly-typed policy tag.</summary>
    public static IResilienceBuilder AddRetry<TPolicy>(
        this IResilienceBuilder builder,
        Action<RetryOptions> configure) where TPolicy : notnull {
        Preca.ThrowIfNull(builder);
        Preca.ThrowIfNull(configure);

        RetryOptions options = new();
        configure(options);
        options.Validate();

        return builder.AddRetryPolicy<TPolicy>(sp => CreateStrategy(sp, options));
    }

    /// <summary>Registers a retry policy with a strongly-typed policy tag and service-provider-aware configuration.</summary>
    public static IResilienceBuilder AddRetry<TPolicy>(
        this IResilienceBuilder builder,
        Action<IServiceProvider, RetryOptions> configure) where TPolicy : notnull {
        Preca.ThrowIfNull(builder);
        Preca.ThrowIfNull(configure);

        return builder.AddRetryPolicy<TPolicy>(sp => {
            RetryOptions options = new();
            configure(sp, options);
            options.Validate();
            return CreateStrategy(sp, options);
        });
    }

    /// <summary>Configures the default fallback retry policy using default <see cref="RetryOptions"/>.</summary>
    public static IResilienceBuilder UseDefaultRetry(this IResilienceBuilder builder) {
        Preca.ThrowIfNull(builder);
        return builder.UseDefaultRetryPolicy(sp => CreateStrategy(sp, new RetryOptions()));
    }

    /// <summary>Configures the default fallback retry policy.</summary>
    public static IResilienceBuilder UseDefaultRetry(this IResilienceBuilder builder, Action<RetryOptions> configure) {
        Preca.ThrowIfNull(builder);
        Preca.ThrowIfNull(configure);

        RetryOptions options = new();
        configure(options);
        options.Validate();

        return builder.UseDefaultRetryPolicy(sp => CreateStrategy(sp, options));
    }

    /// <summary>Configures the default fallback retry policy with service-provider-aware configuration.</summary>
    public static IResilienceBuilder UseDefaultRetry(
        this IResilienceBuilder builder,
        Action<IServiceProvider, RetryOptions> configure) {
        Preca.ThrowIfNull(builder);
        Preca.ThrowIfNull(configure);

        return builder.UseDefaultRetryPolicy(sp => {
            RetryOptions options = new();
            configure(sp, options);
            options.Validate();
            return CreateStrategy(sp, options);
        });
    }

    private static RetryStrategy CreateStrategy(IServiceProvider sp, RetryOptions options) {
        TimeProvider timeProvider = sp.GetService<TimeProvider>() ?? TimeProvider.System;
        ILogger<RetryStrategy> logger = sp.GetService<ILogger<RetryStrategy>>()
            ?? NullLogger<RetryStrategy>.Instance;
        return new RetryStrategy(options, timeProvider, logger);
    }

    private static void EnsureRetryServices(IServiceCollection services) {
        services.AddOptions<RetryResilienceOptions>();
        services.TryAddSingleton<IRetryStrategyFactory, DefaultRetryStrategyFactory>();
        services.TryAddSingleton(typeof(IRetryStrategy<>), typeof(TypedRetryStrategyWrapper<>));
    }
}