using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Time.Testing;
using Wiaoj.Ddd.DomainEvents;
using Wiaoj.Ddd.EntityFrameworkCore.Outbox;
using Wiaoj.Ddd.EntityFrameworkCore.Tests.Integration.Fixtures;

namespace Wiaoj.Ddd.EntityFrameworkCore.Tests.Integration;

public sealed class ContextRegistrationMatrixTests {
    private static readonly DateTimeOffset Now = new(2026, 12, 4, 8, 45, 0, TimeSpan.Zero);

    public enum Mode { Scoped, Pooled, Factory, PooledFactory, FactoryOnly, Manual }

    [Theory]
    [InlineData(Mode.Scoped)]
    [InlineData(Mode.Pooled)]
    [InlineData(Mode.Factory)]
    [InlineData(Mode.PooledFactory)]
    [InlineData(Mode.FactoryOnly)]
    [InlineData(Mode.Manual)]
    public async Task Public_registration_stamps_dispatches_rolls_back_and_processes_outbox(Mode mode) {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using SqliteConnection connection = new("Data Source=:memory:");
        await connection.OpenAsync(ct);

        HandlerLog log = new();
        ServiceCollection services = new();
        services.AddLogging();
        services.AddSingleton<TimeProvider>(new FakeTimeProvider(Now));
        services.AddSingleton(log);
        services.AddScoped<IPreDomainEventHandler<InvoiceRaised>, RegistrationPreCommitHandler>();
        services.AddScoped<IPostDomainEventHandler<InvoiceRaised>, LedgerHandler>();
        services.AddDdd(builder => builder.AddEntityFrameworkCore<OutboxTestContext>(options =>
            options.ConfigureOutbox(o => o.InitialDelay = TimeSpan.Zero)));

        void Configure(IServiceProvider sp, DbContextOptionsBuilder options) =>
            options.UseSqlite(connection).UseDddInterceptors<OutboxTestContext>(sp);

        switch(mode) {
            case Mode.Scoped:
                services.AddDbContext<OutboxTestContext>(Configure);
                break;
            case Mode.Pooled:
                services.AddDbContextPool<OutboxTestContext>(Configure, poolSize: 1);
                break;
            case Mode.Factory:
            case Mode.FactoryOnly:
                services.AddDbContextFactory<OutboxTestContext>(Configure);
                if(mode == Mode.FactoryOnly) {
                    services.RemoveAll<OutboxTestContext>();
                }
                break;
            case Mode.PooledFactory:
                services.AddPooledDbContextFactory<OutboxTestContext>(Configure, poolSize: 1);
                break;
            case Mode.Manual:
                services.AddSingleton<IDbContextFactory<OutboxTestContext>>(sp => new ManualFactory(() => {
                    var options = new DbContextOptionsBuilder<OutboxTestContext>();
                    Configure(sp, options);
                    return new OutboxTestContext(options.Options);
                }));
                break;
        }

        await using ServiceProvider provider = services.BuildServiceProvider(new ServiceProviderOptions {
            ValidateScopes = true, ValidateOnBuild = true
        });
        OutboxTestContext? previous = null;

        for(int round = 0; round < 2; round++) {
            await using AsyncServiceScope owner = provider.CreateAsyncScope();
            OutboxTestContext? fromScope = (mode is Mode.Scoped or Mode.Pooled)
                ? owner.ServiceProvider.GetRequiredService<OutboxTestContext>() : null;
            OutboxTestContext? manual = null;
            if(mode == Mode.Manual) {
                var options = new DbContextOptionsBuilder<OutboxTestContext>();
                Configure(owner.ServiceProvider, options);
                manual = new OutboxTestContext(options.Options);
            }
            await using OutboxTestContext? fromCaller = fromScope is null
                ? manual ?? await owner.ServiceProvider.GetRequiredService<IDbContextFactory<OutboxTestContext>>().CreateDbContextAsync(ct)
                : null;
            OutboxTestContext db = fromScope ?? fromCaller!;
            if(round == 0) {
                await db.Database.EnsureCreatedAsync(ct);
            } else if(mode is Mode.Pooled or Mode.PooledFactory) {
                Assert.Same(previous, db); // Pool size one and the previous lease was returned.
            }

            await using(var tx = await db.Database.BeginTransactionAsync(ct)) {
                Invoice invoice = new(new InvoiceId(20 + round), $"INV-{round}");
                invoice.Raise(Now);
                db.Invoices.Add(invoice);

                await db.SaveChangesAsync(ct);
                Assert.Equal(Now, invoice.CreatedAt);
                Assert.Equal(round + 1, log.CountOf("registration-precommit"));
                Assert.Equal(1, await db.Set<OutboxMessage>().CountAsync(ct));
                Assert.Equal(0, log.CountOf("ledger"));

                if(round == 0) {
                    await tx.RollbackAsync(ct);
                } else {
                    await tx.CommitAsync(ct);
                }
            }
            previous = db;
        }

        var processor = Assert.Single(provider.GetServices<IHostedService>().OfType<OutboxProcessor<OutboxTestContext>>());
        Assert.Equal(1, await processor.ProcessBatchAsync(ct));
        Assert.Equal(1, log.CountOf("ledger"));
        if(mode == Mode.Manual) {
            var factory = Assert.IsType<ManualFactory>(provider.GetRequiredService<IDbContextFactory<OutboxTestContext>>());
            OutboxTestContext ownedByWorker = Assert.IsType<OutboxTestContext>(factory.LastCreated);
            Assert.Throws<ObjectDisposedException>(() => ownedByWorker.Invoices.Any());
        }

        await using AsyncServiceScope readScope = provider.CreateAsyncScope();
        OutboxTestContext? scopedReader = readScope.ServiceProvider.GetService<OutboxTestContext>();
        await using OutboxTestContext? factoryReader = scopedReader is null
            ? await readScope.ServiceProvider.GetRequiredService<IDbContextFactory<OutboxTestContext>>().CreateDbContextAsync(ct)
            : null;
        OutboxTestContext readDb = scopedReader ?? factoryReader!;
        Assert.Equal(new InvoiceId(21), (await readDb.Invoices.AsNoTracking().SingleAsync(ct)).Id);
        Assert.NotNull((await readDb.Set<OutboxMessage>().AsNoTracking().SingleAsync(ct)).ProcessedAtTicks);
    }

    [Fact]
    public async Task Pool_does_not_attach_ddd_hooks_without_explicit_opt_in() {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using SqliteConnection connection = new("Data Source=:memory:");
        await connection.OpenAsync(ct);
        ServiceCollection services = new();
        services.AddLogging();
        services.AddDdd(builder => builder.AddEntityFrameworkCore<OutboxTestContext>(o => o.DisableOutboxProcessor()));
        services.AddDbContextPool<OutboxTestContext>(options => options.UseSqlite(connection), poolSize: 1);
        await using ServiceProvider provider = services.BuildServiceProvider(validateScopes: true);
        await using AsyncServiceScope owner = provider.CreateAsyncScope();
        OutboxTestContext db = owner.ServiceProvider.GetRequiredService<OutboxTestContext>();
        await db.Database.EnsureCreatedAsync(ct);

        Invoice invoice = new(new InvoiceId(20), "No hooks");
        invoice.Raise(Now);
        db.Invoices.Add(invoice);
        await db.SaveChangesAsync(ct);

        Assert.Equal(default, invoice.CreatedAt);
        Assert.Single(invoice.DomainEvents);
        Assert.False(await db.Set<OutboxMessage>().AnyAsync(ct));
    }

    private sealed class ManualFactory(Func<OutboxTestContext> make) : IDbContextFactory<OutboxTestContext> {
        public OutboxTestContext? LastCreated { get; private set; }

        public OutboxTestContext CreateDbContext() {
            OutboxTestContext created = make();
            this.LastCreated = created;
            return created;
        }
    }
}

public sealed class RegistrationPreCommitHandler(HandlerLog log) : IPreDomainEventHandler<InvoiceRaised> {
    public ValueTask Handle(InvoiceRaised @event, CancellationToken cancellationToken = default) {
        log.Record("registration-precommit");
        return ValueTask.CompletedTask;
    }
}
