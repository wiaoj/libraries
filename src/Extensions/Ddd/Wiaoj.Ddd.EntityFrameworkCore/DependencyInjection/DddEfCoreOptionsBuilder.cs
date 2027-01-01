using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using Wiaoj.Ddd.EntityFrameworkCore.Internal;
using Wiaoj.Ddd.EntityFrameworkCore.Outbox;
using Wiaoj.Preconditions;
using Wiaoj.Serialization;
using Wiaoj.Serialization.SystemTextJson;

namespace Wiaoj.Ddd.EntityFrameworkCore.DependencyInjection;

internal sealed class DddEfCoreOptionsBuilder<TContext>(
    OutboxContextConfiguration<TContext> configuration) : IDddEfCoreOptionsBuilder where TContext : DbContext {
    private bool _enableOutboxProcessor = true;

    public bool IsOutboxProcessorEnabled => this._enableOutboxProcessor;

    public IDddEfCoreOptionsBuilder DisableOutboxProcessor() {
        this._enableOutboxProcessor = false;
        return this;
    }

    public IDddEfCoreOptionsBuilder ConfigureOutbox(Action<OutboxOptions> configure) {
        Preca.ThrowIfNull(configure);
        configuration.AddConfigure(configure);
        return this;
    }

    public IDddEfCoreOptionsBuilder UseInstanceId(string instanceId) {
        Preca.ThrowIfNullOrWhiteSpace(instanceId);
        configuration.SetInstanceId(instanceId);
        return this;
    }

    public IDddEfCoreOptionsBuilder UseSystemTextJson(Action<JsonSerializerOptions> configure) {
        Preca.ThrowIfNull(configure);

        JsonSerializerOptions options = new();
        configure(options);
        JsonSerializerOptions outboxOptions = OutboxJsonContract.Configure(options);

        configuration.SetSerializer(
            _ => new SystemTextJsonSerializer<DddEfCoreOutboxSerializerKey>(outboxOptions));
        return this;
    }

    public IDddEfCoreOptionsBuilder UseSerializer(
        Func<IServiceProvider, ISerializer<DddEfCoreOutboxSerializerKey>> factory) {
        Preca.ThrowIfNull(factory);
        configuration.SetSerializer(factory);
        return this;
    }
}
