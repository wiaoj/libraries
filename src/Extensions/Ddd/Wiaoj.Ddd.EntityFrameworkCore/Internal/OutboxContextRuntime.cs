using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Wiaoj.Ddd.EntityFrameworkCore.Outbox;
using Wiaoj.Serialization;
using Wiaoj.Serialization.SystemTextJson;

namespace Wiaoj.Ddd.EntityFrameworkCore.Internal;

/// <summary>
/// The per-context outbox settings consumed by the dispatcher and processor. Host-global
/// <see cref="OutboxOptions"/> are the base layer; this context's configure actions are applied
/// in registration order to a fresh clone of that base.
/// </summary>
internal interface IOutboxContextRuntime<TContext> where TContext : DbContext {
    OutboxOptions CurrentOptions { get; }
    ISerializer<DddEfCoreOutboxSerializerKey> Serializer { get; }
    string InstanceId { get; }
}

internal sealed class OutboxContextRuntime<TContext> : IOutboxContextRuntime<TContext>, IDisposable where TContext : DbContext {
    private readonly OutboxContextConfiguration<TContext> _configuration;
    private readonly IOptionsMonitor<OutboxOptions> _hostOptions;
    private readonly IServiceProvider _serviceProvider;
    private readonly object _gate = new();
    private readonly OutboxInstanceInfo _instanceInfo;
    private readonly Lazy<ISerializer<DddEfCoreOutboxSerializerKey>> _serializer;
    private readonly IDisposable? _changeSubscription;
    private OutboxOptions? _currentOptions;

    public OutboxContextRuntime(
        OutboxContextConfiguration<TContext> configuration,
        IOptionsMonitor<OutboxOptions> hostOptions,
        IServiceProvider serviceProvider) {
        this._configuration = configuration;
        this._hostOptions = hostOptions;
        this._serviceProvider = serviceProvider;
        this._instanceInfo = new OutboxInstanceInfo(configuration.InstanceId);
        this._serializer = new Lazy<ISerializer<DddEfCoreOutboxSerializerKey>>(
            () => ResolveSerializer(this._configuration, this._serviceProvider),
            LazyThreadSafetyMode.ExecutionAndPublication);
        this._changeSubscription = this._hostOptions.OnChange((_, _) => this.InvalidateOptions());
    }

    public OutboxOptions CurrentOptions {
        get {
            OutboxOptions? current = Volatile.Read(ref this._currentOptions);
            if(current is not null) {
                return current;
            }

            lock(this._gate) {
                current = this._currentOptions;
                if(current is null) {
                    OutboxOptions effective = Clone(this._hostOptions.CurrentValue);
                    foreach(Action<OutboxOptions> configure in this._configuration.ConfigureActions) {
                        configure(effective);
                    }

                    effective.Validate();
                    Volatile.Write(ref this._currentOptions, effective);
                    current = effective;
                }

                return current;
            }
        }
    }

    public ISerializer<DddEfCoreOutboxSerializerKey> Serializer => this._serializer.Value;

    public string InstanceId => this._instanceInfo.InstanceId;

    public void Dispose() => this._changeSubscription?.Dispose();

    private void InvalidateOptions() => Volatile.Write(ref this._currentOptions, null);

    private static OutboxOptions Clone(OutboxOptions source) => new() {
        PollingInterval = source.PollingInterval,
        BatchSize = source.BatchSize,
        RetryPolicy = source.RetryPolicy is null ? null! : new OutboxRetryPolicy {
            InitialDelay = source.RetryPolicy.InitialDelay,
            BackoffFactor = source.RetryPolicy.BackoffFactor,
            MaxDelay = source.RetryPolicy.MaxDelay,
            MaxAttempts = source.RetryPolicy.MaxAttempts
        },
        MaxDomainEventDispatchAttempts = source.MaxDomainEventDispatchAttempts,
        PartitionKey = source.PartitionKey,
        LockDuration = source.LockDuration,
        InitialDelay = source.InitialDelay
    };

    private static ISerializer<DddEfCoreOutboxSerializerKey> ResolveSerializer(
        OutboxContextConfiguration<TContext> configuration,
        IServiceProvider serviceProvider) {
        if(configuration.SerializerFactory is { } factory) {
            return factory(serviceProvider);
        }

        return serviceProvider.GetService<ISerializer<DddEfCoreOutboxSerializerKey>>()
            ?? new SystemTextJsonSerializer<DddEfCoreOutboxSerializerKey>(
                OutboxJsonContract.Configure(new JsonSerializerOptions()));
    }
}
