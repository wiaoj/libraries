using Microsoft.EntityFrameworkCore;
using Wiaoj.Ddd.EntityFrameworkCore.Outbox;
using Wiaoj.Serialization;
using Wiaoj.Primitives;

namespace Wiaoj.Ddd.EntityFrameworkCore.Internal;

/// <summary>
/// Registration-time state for one <typeparamref name="TContext"/>. Every
/// <c>AddEntityFrameworkCore&lt;TContext&gt;</c> call appends to this state so configuration
/// stays scoped to the context instead of leaking through a host-global registration.
/// </summary>
internal sealed class OutboxContextConfiguration<TContext> where TContext : DbContext {
    private readonly List<Action<OutboxOptions>> _configureActions = [];
    private string _instanceId = $"{Environment.MachineName}_{NanoId.NewId(8)}";

    public IReadOnlyList<Action<OutboxOptions>> ConfigureActions => this._configureActions;

    public string InstanceId => this._instanceId;

    public Func<IServiceProvider, ISerializer<DddEfCoreOutboxSerializerKey>>? SerializerFactory { get; private set; }

    public void AddConfigure(Action<OutboxOptions> configure) => this._configureActions.Add(configure);

    public void SetInstanceId(string instanceId) => this._instanceId = instanceId;

    public void SetSerializer(Func<IServiceProvider, ISerializer<DddEfCoreOutboxSerializerKey>> factory) =>
        this.SerializerFactory = factory;
}
