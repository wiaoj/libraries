using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using System.Text.Json;
using Wiaoj.Ddd.EntityFrameworkCore.Internal;
using Wiaoj.Ddd.EntityFrameworkCore.Outbox;
using Wiaoj.Preconditions;
using Wiaoj.Primitives;
using Wiaoj.Serialization;
using Wiaoj.Serialization.SystemTextJson;

namespace Wiaoj.Ddd.EntityFrameworkCore.DependencyInjection;

internal sealed class DddEfCoreOptionsBuilder(IServiceCollection services) : IDddEfCoreOptionsBuilder {
    private readonly OutboxOptions _outboxOptions = new();
    private bool _isSerializerConfigured;
    private string _instanceId = $"{Environment.MachineName}_{NanoId.NewId(8)}";
    private bool _enableOutboxProcessor = true;

    public bool IsOutboxProcessorEnabled => this._enableOutboxProcessor;

    public IDddEfCoreOptionsBuilder DisableOutboxProcessor() {
        this._enableOutboxProcessor = false;
        return this;
    }

    public IDddEfCoreOptionsBuilder ConfigureOutbox(Action<OutboxOptions> configure) {
        Preca.ThrowIfNull(configure);
        configure(this._outboxOptions);
        return this;
    }

    public IDddEfCoreOptionsBuilder UseInstanceId(string instanceId) {
        Preca.ThrowIfNullOrWhiteSpace(instanceId);
        this._instanceId = instanceId;
        return this;
    }

    public IDddEfCoreOptionsBuilder UseSystemTextJson(Action<JsonSerializerOptions> configure) {
        Preca.ThrowIfNull(configure);

        JsonSerializerOptions options = new();
        configure(options);
        JsonSerializerOptions outboxOptions = OutboxJsonContract.Configure(options);

        services.TryAddSingleton<ISerializer<DddEfCoreOutboxSerializerKey>>(
            _ => new SystemTextJsonSerializer<DddEfCoreOutboxSerializerKey>(outboxOptions));

        this._isSerializerConfigured = true;
        return this;
    }

    public IDddEfCoreOptionsBuilder UseSerializer(
        Func<IServiceProvider, ISerializer<DddEfCoreOutboxSerializerKey>> factory) {
        Preca.ThrowIfNull(factory);

        services.TryAddSingleton<ISerializer<DddEfCoreOutboxSerializerKey>>(factory);

        this._isSerializerConfigured = true;
        return this;
    }

    /// <summary>
    /// Applies the accumulated configuration to the service collection.
    /// </summary>
    internal void Build() {
        services.Configure<OutboxOptions>(options => {
            options.BatchSize = this._outboxOptions.BatchSize;
            options.PollingInterval = this._outboxOptions.PollingInterval;
            options.RetryPolicy = this._outboxOptions.RetryPolicy;
            options.MaxDomainEventDispatchAttempts = this._outboxOptions.MaxDomainEventDispatchAttempts;
            options.PartitionKey = this._outboxOptions.PartitionKey;
            options.LockDuration = this._outboxOptions.LockDuration;
            options.InitialDelay = this._outboxOptions.InitialDelay;
        });

        if(!this._isSerializerConfigured) {
            UseSystemTextJson(_ => { });
        }

        services.TryAddSingleton(new OutboxInstanceInfo(this._instanceId));
    }
}
