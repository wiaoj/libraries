using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Wiaoj.Ddd.DomainEvents;
using Wiaoj.Ddd.EntityFrameworkCore.Internal;
using Wiaoj.Ddd.EntityFrameworkCore.Outbox;
using Wiaoj.Ddd.EntityFrameworkCore.Tests.Integration.Fixtures;

namespace Wiaoj.Ddd.EntityFrameworkCore.Tests.Integration;

[Trait("Category", "Integration")]
[Trait("Feature", "Ddd")]
[Trait("Component", "Outbox")]
public sealed class ContextOutboxOptionsTests {
    private static readonly DateTimeOffset Origin = new(2026, 3, 1, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Contexts_keep_independent_batch_sizes_over_the_host_base() {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using TwoContextHarness harness = await TwoContextHarness.CreateAsync(services => {
            services.Configure<OutboxOptions>(options => options.BatchSize = 11);
            services.AddDdd(ddd => {
                ddd.AddEntityFrameworkCore<FirstOutboxContext>(options =>
                    options.ConfigureOutbox(outbox => outbox.BatchSize = 3));
                ddd.AddEntityFrameworkCore<SecondOutboxContext>();
            });
        }, ct);

        await EnqueueAsync<FirstOutboxContext>(harness.Services, 1, 5, ct);
        await EnqueueAsync<SecondOutboxContext>(harness.Services, 100, 8, ct);

        Assert.Equal(3, await GetProcessor<FirstOutboxContext>(harness.Services).ProcessBatchAsync(ct));
        Assert.Equal(11, await GetProcessor<SecondOutboxContext>(harness.Services).ProcessBatchAsync(ct));
    }

    [Fact]
    public async Task Contexts_keep_independent_json_serializers() {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using TwoContextHarness harness = await TwoContextHarness.CreateAsync(services => {
            services.AddDdd(ddd => {
                ddd.AddEntityFrameworkCore<FirstOutboxContext>(options => options
                    .DisableOutboxProcessor()
                    .UseSystemTextJson(json => json.PropertyNamingPolicy = JsonNamingPolicy.CamelCase));
                ddd.AddEntityFrameworkCore<SecondOutboxContext>(options => options
                    .DisableOutboxProcessor()
                    .UseSystemTextJson(json => json.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower));
            });
        }, ct);

        await EnqueueAsync<FirstOutboxContext>(harness.Services, 1, 1, ct);
        await EnqueueAsync<SecondOutboxContext>(harness.Services, 2, 1, ct);

        List<OutboxMessage> firstRows = await ReadRowsAsync<FirstOutboxContext>(harness.Services, ct);
        List<OutboxMessage> secondRows = await ReadRowsAsync<SecondOutboxContext>(harness.Services, ct);

        Assert.NotEmpty(firstRows);
        Assert.NotEmpty(secondRows);
        Assert.All(firstRows, row => Assert.Contains("\"invoiceId\":", row.Payload, StringComparison.Ordinal));
        Assert.All(secondRows, row => Assert.Contains("\"invoice_id\":", row.Payload, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Contexts_keep_independent_instance_ids() {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using TwoContextHarness harness = await TwoContextHarness.CreateAsync(services => {
            services.AddDdd(ddd => {
                ddd.AddEntityFrameworkCore<FirstOutboxContext>(options => options.UseInstanceId("context-a"));
                ddd.AddEntityFrameworkCore<SecondOutboxContext>(options => options.UseInstanceId("context-b"));
            });
        }, ct);

        await EnqueueAsync<SecondOutboxContext>(harness.Services, 1, 1, ct);

        Assert.Equal(2, await GetProcessor<SecondOutboxContext>(harness.Services).ProcessBatchAsync(ct));
        Assert.All(await ReadRowsAsync<SecondOutboxContext>(harness.Services, ct),
            row => Assert.Equal("context-b", row.ProcessedBy));
    }

    [Fact]
    public void Context_actions_do_not_mutate_host_or_other_context_retry_policy() {
        ServiceCollection services = new();
        services.Configure<OutboxOptions>(options => options.RetryPolicy.MaxAttempts = 5);
        services.AddDdd(ddd => {
            ddd.AddEntityFrameworkCore<FirstOutboxContext>(options => options
                .DisableOutboxProcessor()
                .ConfigureOutbox(outbox => outbox.RetryPolicy.MaxAttempts = 2));
            ddd.AddEntityFrameworkCore<SecondOutboxContext>(options => options.DisableOutboxProcessor());
        });

        using ServiceProvider provider = services.BuildServiceProvider();
        OutboxOptions first = provider.GetRequiredService<IOutboxContextRuntime<FirstOutboxContext>>().CurrentOptions;
        OutboxOptions second = provider.GetRequiredService<IOutboxContextRuntime<SecondOutboxContext>>().CurrentOptions;
        OutboxOptions host = provider.GetRequiredService<IOptionsMonitor<OutboxOptions>>().CurrentValue;

        Assert.Equal(2, first.RetryPolicy.MaxAttempts);
        Assert.Equal(5, second.RetryPolicy.MaxAttempts);
        Assert.Equal(5, host.RetryPolicy.MaxAttempts);
    }

    [Fact]
    public async Task Invalid_effective_options_fail_host_startup() {
        CancellationToken ct = TestContext.Current.CancellationToken;
        ServiceCollection services = new();
        services.AddDdd(ddd => ddd.AddEntityFrameworkCore<FirstOutboxContext>(options => {
            options.DisableOutboxProcessor();
            options.ConfigureOutbox(outbox => outbox.BatchSize = 0);
        }));

        await using ServiceProvider provider = services.BuildServiceProvider();
        IHostedLifecycleService validator = Assert.IsAssignableFrom<IHostedLifecycleService>(
            Assert.Single(provider.GetServices<IHostedService>()));

        await Assert.ThrowsAsync<Wiaoj.Preconditions.Exceptions.PrecaArgumentOutOfRangeException>(
            () => validator.StartingAsync(ct));
    }

    private static async Task EnqueueAsync<TContext>(
        IServiceProvider services, long firstId, int count, CancellationToken cancellationToken) where TContext : DbContext {
        using IServiceScope scope = services.CreateScope();
        TContext context = scope.ServiceProvider.GetRequiredService<TContext>();

        for(long id = firstId; id < firstId + count; id++) {
            Invoice invoice = new(new InvoiceId(id), $"INV-{id}");
            invoice.Raise(Origin);
            context.Set<Invoice>().Add(invoice);
        }

        await context.SaveChangesAsync(cancellationToken);
    }

    private static OutboxProcessor<TContext> GetProcessor<TContext>(IServiceProvider services) where TContext : DbContext =>
        Assert.Single(services.GetServices<IHostedService>().OfType<OutboxProcessor<TContext>>());

    private static async Task<List<OutboxMessage>> ReadRowsAsync<TContext>(
        IServiceProvider services, CancellationToken cancellationToken) where TContext : DbContext {
        using IServiceScope scope = services.CreateScope();
        TContext context = scope.ServiceProvider.GetRequiredService<TContext>();
        return await context.Set<OutboxMessage>().AsNoTracking().ToListAsync(cancellationToken);
    }

    private sealed class TwoContextHarness : IAsyncDisposable {
        private readonly SqliteConnection _firstConnection;
        private readonly SqliteConnection _secondConnection;

        private TwoContextHarness(ServiceProvider services, SqliteConnection firstConnection, SqliteConnection secondConnection) {
            this.Services = services;
            this._firstConnection = firstConnection;
            this._secondConnection = secondConnection;
        }

        public ServiceProvider Services { get; }

        public static async Task<TwoContextHarness> CreateAsync(Action<IServiceCollection> configure, CancellationToken cancellationToken) {
            SqliteConnection firstConnection = new("Data Source=:memory:");
            SqliteConnection secondConnection = new("Data Source=:memory:");
            await firstConnection.OpenAsync(cancellationToken);
            await secondConnection.OpenAsync(cancellationToken);

            ServiceCollection services = new();
            services.AddLogging();
            services.AddSingleton<TimeProvider>(TimeProvider.System);
            services.AddSingleton<HandlerLog>();
            services.AddScoped<IPostDomainEventHandler<InvoiceRaised>, LedgerHandler>();
            services.AddScoped<IPostDomainEventHandler<InvoiceRaised>, NotifyHandler>();

            configure(services);

            services.AddDbContext<FirstOutboxContext>((provider, options) =>
                options.UseSqlite(firstConnection).UseDddInterceptors<FirstOutboxContext>(provider));
            services.AddDbContext<SecondOutboxContext>((provider, options) =>
                options.UseSqlite(secondConnection).UseDddInterceptors<SecondOutboxContext>(provider));

            ServiceProvider provider = services.BuildServiceProvider(validateScopes: true);
            TwoContextHarness harness = new(provider, firstConnection, secondConnection);

            using(IServiceScope scope = provider.CreateScope()) {
                await scope.ServiceProvider.GetRequiredService<FirstOutboxContext>().Database.EnsureCreatedAsync(cancellationToken);
                await scope.ServiceProvider.GetRequiredService<SecondOutboxContext>().Database.EnsureCreatedAsync(cancellationToken);
            }

            return harness;
        }

        public async ValueTask DisposeAsync() {
            await this.Services.DisposeAsync();
            await this._firstConnection.DisposeAsync();
            await this._secondConnection.DisposeAsync();
        }
    }
}

public sealed class FirstOutboxContext(DbContextOptions<FirstOutboxContext> options) : DbContext(options) {
    protected override void OnModelCreating(ModelBuilder modelBuilder) {
        base.OnModelCreating(modelBuilder);
        ContextOutboxModel.Configure(modelBuilder);
    }
}

public sealed class SecondOutboxContext(DbContextOptions<SecondOutboxContext> options) : DbContext(options) {
    protected override void OnModelCreating(ModelBuilder modelBuilder) {
        base.OnModelCreating(modelBuilder);
        ContextOutboxModel.Configure(modelBuilder);
    }
}

internal static class ContextOutboxModel {
    public static void Configure(ModelBuilder modelBuilder) {
        modelBuilder.Entity<Invoice>(entity => {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).HasConversion(v => v.Value, v => new InvoiceId(v));
            entity.Property(x => x.Reference).IsRequired();
            entity.Ignore(x => x.DomainEvents);
            entity.Ignore(x => x.Version);
        });

        modelBuilder.ApplyDddOutbox();
    }
}
