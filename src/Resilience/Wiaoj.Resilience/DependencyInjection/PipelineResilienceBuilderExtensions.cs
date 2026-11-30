using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Wiaoj.Resilience.Internal;

namespace Wiaoj.Resilience;

/// <summary>
/// Extension methods for registering composite resilience pipelines on <see cref="IResilienceBuilder"/>.
/// </summary>
public static class PipelineResilienceBuilderExtensions {
    /// <summary>Registers a named custom resilience pipeline factory.</summary>
    public static IResilienceBuilder AddPipelinePolicy(
        this IResilienceBuilder builder,
        string policyName,
        Func<IServiceProvider, IResiliencePipeline> factory) {
        Preca.ThrowIfNull(builder);
        Preca.ThrowIfNullOrWhiteSpace(policyName);
        Preca.ThrowIfNull(factory);

        EnsurePipelineServices(builder.Services);

        builder.Services.Configure<PipelineResilienceOptions>(opt => {
            opt.Policies[policyName] = factory;
        });

        return builder;
    }

    /// <summary>Registers a strongly-typed custom resilience pipeline factory.</summary>
    public static IResilienceBuilder AddPipelinePolicy<TPolicy>(
        this IResilienceBuilder builder,
        Func<IServiceProvider, IResiliencePipeline> factory) where TPolicy : notnull {
        Preca.ThrowIfNull(builder);
        Preca.ThrowIfNull(factory);

        EnsurePipelineServices(builder.Services);

        builder.Services.Configure<PipelineResilienceOptions>(opt => {
            opt.TypedPolicies[typeof(TPolicy)] = factory;
        });

        return builder;
    }

    /// <summary>Configures the default fallback custom resilience pipeline factory.</summary>
    public static IResilienceBuilder UseDefaultPipelinePolicy(
        this IResilienceBuilder builder,
        Func<IServiceProvider, IResiliencePipeline> factory) {
        Preca.ThrowIfNull(builder);
        Preca.ThrowIfNull(factory);

        EnsurePipelineServices(builder.Services);

        builder.Services.Configure<PipelineResilienceOptions>(opt => {
            opt.DefaultPolicy = factory;
        });

        return builder;
    }

    /// <summary>Registers a composite resilience pipeline by name.</summary>
    public static IResilienceBuilder AddPipeline(
        this IResilienceBuilder builder,
        string policyName,
        Action<IResiliencePipelineBuilder> configure) {
        Preca.ThrowIfNull(builder);
        Preca.ThrowIfNullOrWhiteSpace(policyName);
        Preca.ThrowIfNull(configure);

        return builder.AddPipelinePolicy(policyName, sp => {
            ResiliencePipelineBuilder pipelineBuilder = new(sp);
            configure(pipelineBuilder);
            return pipelineBuilder.Build();
        });
    }

    /// <summary>Registers a composite resilience pipeline with a strongly-typed policy tag.</summary>
    public static IResilienceBuilder AddPipeline<TPolicy>(
        this IResilienceBuilder builder,
        Action<IResiliencePipelineBuilder> configure) where TPolicy : notnull {
        Preca.ThrowIfNull(builder);
        Preca.ThrowIfNull(configure);

        return builder.AddPipelinePolicy<TPolicy>(sp => {
            ResiliencePipelineBuilder pipelineBuilder = new(sp);
            configure(pipelineBuilder);
            return pipelineBuilder.Build();
        });
    }

    /// <summary>Configures the default fallback composite resilience pipeline.</summary>
    public static IResilienceBuilder UseDefaultPipeline(
        this IResilienceBuilder builder,
        Action<IResiliencePipelineBuilder> configure) {
        Preca.ThrowIfNull(builder);
        Preca.ThrowIfNull(configure);

        return builder.UseDefaultPipelinePolicy(sp => {
            ResiliencePipelineBuilder pipelineBuilder = new(sp);
            configure(pipelineBuilder);
            return pipelineBuilder.Build();
        });
    }

    private static void EnsurePipelineServices(IServiceCollection services) {
        services.AddOptions<PipelineResilienceOptions>();
        services.TryAddSingleton<IResiliencePipelineFactory, DefaultResiliencePipelineFactory>();
        services.TryAddSingleton(typeof(IResiliencePipeline<>), typeof(TypedResiliencePipelineWrapper<>));
    }
}