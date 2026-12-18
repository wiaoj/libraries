using Microsoft.Extensions.DependencyInjection;
using System.Security.Cryptography;
using System.Text;
using Wiaoj.DistributedCounter;
using Wiaoj.RateLimiting.DependencyInjection;
using Wiaoj.RateLimiting.Internal;

namespace Wiaoj.RateLimiting;

/// <summary>Registers request policies with time quotas, local concurrency limits or both.</summary>
public static class RequestPolicyBuilderExtensions {
    private const string DefaultPrefix = "__request:";

    /// <summary>Starts the unkeyed request policy. Resolve IRequestLimiter&lt;TRequest&gt; directly.</summary>
    public static IRequestPolicyBuilder<TRequest> AddPolicy<TRequest>(this IRateLimitingBuilder builder) where TRequest : notnull {
        RequestPolicyBuilder<TRequest> policy = new();
        Register<TRequest>(builder, DefaultName<TRequest>(builder), _ => policy.Compile(), keyed: false);
        return policy;
    }

    /// <summary>Configures and validates the default policy for this request type immediately.</summary>
    public static IRateLimitingBuilder AddPolicy<TRequest>(this IRateLimitingBuilder builder,
        Action<IRequestPolicyBuilder<TRequest>> configure) where TRequest : notnull {
        ArgumentNullException.ThrowIfNull(configure);
        return Configure(builder, DefaultName<TRequest>(builder), configure, keyed: false);
    }

    /// <summary>Configures the unkeyed request policy once from singleton-safe dependencies.</summary>
    public static IRateLimitingBuilder AddPolicy<TRequest>(this IRateLimitingBuilder builder,
        Action<IServiceProvider, IRequestPolicyBuilder<TRequest>> configure) where TRequest : notnull {
        ArgumentNullException.ThrowIfNull(configure);
        Register<TRequest>(builder, DefaultName<TRequest>(builder), provider => Compile(provider, configure), keyed: false);
        return builder;
    }

    /// <summary>Starts a fluent policy. Configuration is finalized at first resolution.</summary>
    public static IRequestPolicyBuilder<TRequest> AddPolicy<TRequest>(
        this IRateLimitingBuilder builder, string name) where TRequest : notnull {
        Validate(builder, name);
        RequestPolicyBuilder<TRequest> policy = new();
        Register<TRequest>(builder, name, _ => policy.Compile());
        return policy;
    }

    /// <summary>Validates the structure immediately. Named algorithms resolve at singleton activation.</summary>
    public static IRateLimitingBuilder AddPolicy<TRequest>(this IRateLimitingBuilder builder, string name,
        Action<IRequestPolicyBuilder<TRequest>> configure) where TRequest : notnull {
        ArgumentNullException.ThrowIfNull(configure);
        Validate(builder, name);
        return Configure(builder, name, configure, keyed: true);
    }

    private static IRateLimitingBuilder Configure<TRequest>(IRateLimitingBuilder builder, string name,
        Action<IRequestPolicyBuilder<TRequest>> configure, bool keyed) where TRequest : notnull {
        RequestPolicyBuilder<TRequest> policy = new();
        // Reserve the shared counter path while user code can re-enter any registration overload.
        var reservation = ServiceDescriptor.KeyedSingleton(name, new PendingRequestPolicy());
        builder.Services.Add(reservation);
        try {
            configure(policy);
            var rules = policy.Compile();
            Register<TRequest>(builder, name, _ => rules, keyed);
        }
        finally {
            builder.Services.Remove(reservation);
        }
        return builder;
    }

    /// <summary>Configures once per singleton using the root provider. Use application-wide dependencies only.</summary>
    public static IRateLimitingBuilder AddPolicy<TRequest>(this IRateLimitingBuilder builder, string name,
        Action<IServiceProvider, IRequestPolicyBuilder<TRequest>> configure) where TRequest : notnull {
        ArgumentNullException.ThrowIfNull(configure);
        Validate(builder, name);
        Register<TRequest>(builder, name, provider => Compile(provider, configure));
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
        string identity = TypeIdentity(typeof(TRequest));
        string name = DefaultPrefix + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
        if(builder.Services.Any(d => (!d.IsKeyedService && d.ServiceType == typeof(IRequestLimiter<TRequest>))
            || (d.ServiceType == typeof(PendingRequestPolicy) && name.Equals(d.ServiceKey))))
            throw new InvalidOperationException("A default request policy already exists. Give additional policies a name.");
        return name;
    }

    // Type.ToString() omits the assembly of closed generic arguments. Include it recursively
    // without binding counter keys to assembly versions, cultures or public key tokens.
    private static string TypeIdentity(Type type) {
        if(type.IsArray)
            return TypeIdentity(type.GetElementType()!) + (type.IsSZArray ? "[]" : $"[rank={type.GetArrayRank()}]");
        if(!type.IsGenericType) return $"{type.Assembly.GetName().Name}:{type}";

        StringBuilder identity = new($"{type.Assembly.GetName().Name}:{type.GetGenericTypeDefinition().FullName}");
        foreach(Type argument in type.GetGenericArguments()) {
            string part = TypeIdentity(argument);
            identity.Append('[').Append(part.Length).Append(':').Append(part).Append(']');
        }
        return identity.ToString();
    }

    private sealed class PendingRequestPolicy;

    private static void Validate(IRateLimitingBuilder builder, string name) {
        ArgumentNullException.ThrowIfNull(builder);
        PartitionKey.ValidateName(name);
        if(name.StartsWith(DefaultPrefix, StringComparison.Ordinal))
            throw new ArgumentException("This prefix is reserved for unkeyed request policies.", nameof(name));
        // Policy names identify shared counter paths independently of CLR type names.
        if(builder.Services.Any(d => name.Equals(d.ServiceKey) && (d.ServiceType == typeof(PendingRequestPolicy)
            || d.ServiceType.IsGenericType && d.ServiceType.GetGenericTypeDefinition() == typeof(IRequestLimiter<>)))) {
            throw new InvalidOperationException("Request policy names must be unique across request types.");
        }
    }

    private static void Register<TRequest>(IRateLimitingBuilder builder, string name,
        Func<IServiceProvider, PartitionRule<TRequest, AdmissionSettings>[]> compile, bool keyed = true) where TRequest : notnull {
        // Deferred builders may select a window after the service collection becomes read-only.
        string counterName = "rq1_" + PartitionKey.Root(name);
        builder.Services.PostConfigure<DistributedCounterOptions>(options => options.AddImmediateCounter(counterName));
        IRequestLimiter<TRequest> Create(IServiceProvider provider) =>
            new AdmissionLimiter<TRequest>(name, compile(provider), provider, counterName);
        if(keyed) builder.Services.AddKeyedSingleton<IRequestLimiter<TRequest>>(name, (provider, _) => Create(provider));
        else builder.Services.AddSingleton<IRequestLimiter<TRequest>>(Create);
    }
}
