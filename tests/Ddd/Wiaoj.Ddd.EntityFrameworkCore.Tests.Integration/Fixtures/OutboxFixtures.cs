using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wiaoj.Ddd.DomainEvents;
using Wiaoj.Ddd.EntityFrameworkCore.Internal;
using Wiaoj.Ddd.EntityFrameworkCore.Outbox;
using Wiaoj.Ddd.ValueObjects;
using Wiaoj.Serialization;
using Wiaoj.Serialization.SystemTextJson;

namespace Wiaoj.Ddd.EntityFrameworkCore.Tests.Integration.Fixtures;

public readonly record struct InvoiceId(long Value) : IId;

[DomainEventAlias("invoices.raised.v1")]
public sealed record InvoiceRaised(Guid Id, long InvoiceId, DateTimeOffset OccurredAt) : IDomainEvent;

public sealed class Invoice : Aggregate<InvoiceId> {
    private Invoice() { }

    public Invoice(InvoiceId id, string reference) : base(id) {
        this.Reference = reference;
    }

    public string Reference { get; private set; } = string.Empty;

    public void Raise(DateTimeOffset at) => RaiseDomainEvent(new InvoiceRaised(Guid.CreateVersion7(), this.Id.Value, at));

    public void RaiseRetryEvent(DateTimeOffset at, bool child = false) =>
        RaiseDomainEvent(new InvoiceRetryEvent(Guid.CreateVersion7(), this.Id.Value, at, child));
}

/// <summary>Records what ran, so a test can assert a failing handler did not replay its siblings.</summary>
public sealed class HandlerLog {
    private readonly Lock _gate = new();
    private readonly List<string> _calls = [];

    public IReadOnlyList<string> Calls {
        get {
            lock(this._gate) {
                return [.. this._calls];
            }
        }
    }

    public int CountOf(string handler) => this.Calls.Count(c => c == handler);

    public void Record(string handler) {
        lock(this._gate) {
            this._calls.Add(handler);
        }
    }

    /// <summary>When set, the named handler throws on every call.</summary>
    public string? AlwaysFailing { get; set; }
}

[DomainEventHandlerAlias("invoices.ledger")]
public sealed class LedgerHandler(HandlerLog log) : IPostDomainEventHandler<InvoiceRaised> {
    public ValueTask Handle(InvoiceRaised @event, CancellationToken cancellationToken = default) {
        log.Record("ledger");
        return Fail.IfConfigured(log, "ledger");
    }
}

[DomainEventHandlerAlias("invoices.notify")]
public sealed class NotifyHandler(HandlerLog log) : IPostDomainEventHandler<InvoiceRaised> {
    public ValueTask Handle(InvoiceRaised @event, CancellationToken cancellationToken = default) {
        log.Record("notify");
        return Fail.IfConfigured(log, "notify");
    }
}

internal static class Fail {
    public static ValueTask IfConfigured(HandlerLog log, string handler) {
        return log.AlwaysFailing == handler
            ? ValueTask.FromException(new InvalidOperationException($"'{handler}' is configured to fail."))
            : ValueTask.CompletedTask;
    }
}

public sealed class OutboxTestContext(DbContextOptions<OutboxTestContext> options) : DbContext(options) {
    public DbSet<Invoice> Invoices => Set<Invoice>();

    protected override void OnModelCreating(ModelBuilder modelBuilder) {
        base.OnModelCreating(modelBuilder);

        modelBuilder.Entity<Invoice>(entity => {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).HasConversion(v => v.Value, v => new InvoiceId(v));
            entity.Property(x => x.Reference).IsRequired();
            entity.Ignore(x => x.DomainEvents);
            entity.Ignore(x => x.Version);
        });

        // No DbSet<OutboxMessage> anywhere: the entity reaches the model through this call alone.
        modelBuilder.ApplyDddOutbox();
    }
}

/// <summary>Builds a provider on either SQLite or the in-memory provider, wired the same way.</summary>
public sealed class OutboxHarness : IAsyncDisposable {
    private readonly SqliteConnection? _connection;

    public ServiceProvider Services { get; }
    public HandlerLog Log { get; } = new();

    private OutboxHarness(ServiceProvider services, HandlerLog log, SqliteConnection? connection) {
        this.Services = services;
        this.Log = log;
        this._connection = connection;
    }

    public static OutboxHarness Sqlite(TimeProvider timeProvider, Action<IServiceCollection>? configure = null,
        bool pooled = false) {
        SqliteConnection connection = new("DataSource=:memory:");
        connection.Open();

        return Build(timeProvider, connection, options => options.UseSqlite(connection), ensureCreated: true, configure, pooled);
    }

    public static OutboxHarness InMemory(TimeProvider timeProvider) {
        string databaseName = Guid.NewGuid().ToString();
        return Build(timeProvider, null, options => options.UseInMemoryDatabase(databaseName), ensureCreated: false);
    }

    private static OutboxHarness Build(
        TimeProvider timeProvider,
        SqliteConnection? connection,
        Action<DbContextOptionsBuilder> configureProvider,
        bool ensureCreated, Action<IServiceCollection>? configure = null, bool pooled = false) {

        HandlerLog log = new();

        ServiceCollection services = new();
        services.AddSingleton(timeProvider);
        services.AddSingleton(log);
        services.AddLogging();
        services.AddSingleton<ISerializer<DddEfCoreOutboxSerializerKey>>(
            _ => new SystemTextJsonSerializer<DddEfCoreOutboxSerializerKey>(new()));
        services.AddSingleton<IOutboxAliasRegistry, OutboxAliasRegistry>();
        services.AddSingleton<OutboxHandlerCatalog>();
        services.AddScoped<IPostDomainEventHandler<InvoiceRaised>, LedgerHandler>();
        services.AddScoped<IPostDomainEventHandler<InvoiceRaised>, NotifyHandler>();

        services.AddOptions();
        services.Configure<OutboxOptions>(options => options.InitialDelay = TimeSpan.Zero);
        services.AddSingleton(new OutboxContextConfiguration<OutboxTestContext>());
        services.AddSingleton<IOutboxContextRuntime<OutboxTestContext>, OutboxContextRuntime<OutboxTestContext>>();

        services.AddSingleton<IDomainEventDispatcher, NoOpPreCommitDispatcher>();
        services.AddSingleton<OutboxSignal<OutboxTestContext>>();
        services.AddSingleton<DomainEventDispatcherInterceptor<OutboxTestContext>>();

        configure?.Invoke(services);
        void ConfigureContext(IServiceProvider sp, DbContextOptionsBuilder options) {
            configureProvider(options);
            options.AddInterceptors(sp.GetRequiredService<DomainEventDispatcherInterceptor<OutboxTestContext>>());
        }

        if(pooled) {
            services.AddDbContextPool<OutboxTestContext>(ConfigureContext, poolSize: 1);
        } else {
            services.AddDbContext<OutboxTestContext>(ConfigureContext);
        }

        ServiceProvider provider = services.BuildServiceProvider();

        if(ensureCreated) {
            using IServiceScope scope = provider.CreateScope();
            scope.ServiceProvider.GetRequiredService<OutboxTestContext>().Database.EnsureCreated();
        }

        return new OutboxHarness(provider, log, connection);
    }

    public async ValueTask DisposeAsync() {
        await this.Services.DisposeAsync();

        if(this._connection is not null) {
            await this._connection.DisposeAsync();
        }
    }
}

/// <summary>
/// Pre-commit dispatch is not what these tests are about; this keeps the interceptor satisfied without
/// pulling in the full DDD registration.
/// </summary>
public sealed class NoOpPreCommitDispatcher : IDomainEventDispatcher {
    public ValueTask DispatchPreCommitAsync<TDomainEvent>(TDomainEvent @event, CancellationToken cancellationToken = default)
        where TDomainEvent : IDomainEvent => ValueTask.CompletedTask;

    public ValueTask DispatchPostCommitAsync<TDomainEvent>(TDomainEvent @event, CancellationToken cancellationToken = default)
        where TDomainEvent : IDomainEvent => ValueTask.CompletedTask;
}

/// <summary>
/// The same model, but with every column renamed the way a snake_case naming convention would rename it.
/// The claim statement must read those names from the model instead of assuming a column is called after its
/// property.
/// </summary>
public sealed class SnakeCaseOutboxContext(DbContextOptions<SnakeCaseOutboxContext> options) : DbContext(options) {
    protected override void OnModelCreating(ModelBuilder modelBuilder) {
        base.OnModelCreating(modelBuilder);

        modelBuilder.ApplyDddOutbox(o => o.TableName = "outbox_messages");

        modelBuilder.Entity<OutboxMessage>(entity => {
            entity.Property(x => x.Id).HasColumnName("id");
            entity.Property(x => x.EventAlias).HasColumnName("event_alias");
            entity.Property(x => x.HandlerAlias).HasColumnName("handler_alias");
            entity.Property(x => x.Payload).HasColumnName("payload");
            entity.Property(x => x.PartitionKey).HasColumnName("partition_key");
            entity.Property(x => x.OccurredAtTicks).HasColumnName("occurred_at_ticks");
            entity.Property(x => x.NextAttemptAtTicks).HasColumnName("next_attempt_at_ticks");
            entity.Property(x => x.ProcessedAtTicks).HasColumnName("processed_at_ticks");
            entity.Property(x => x.DeadLetteredAtTicks).HasColumnName("dead_lettered_at_ticks");
            entity.Property(x => x.ProcessedBy).HasColumnName("processed_by");
            entity.Property(x => x.Attempts).HasColumnName("attempts");
            entity.Property(x => x.LastError).HasColumnName("last_error");
            entity.Property(x => x.LockId).HasColumnName("lock_id");
            entity.Property(x => x.LockExpiresAtTicks).HasColumnName("lock_expires_at_ticks");
        });
    }
}
