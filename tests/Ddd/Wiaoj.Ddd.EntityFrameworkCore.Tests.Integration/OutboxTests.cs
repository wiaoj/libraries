using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Wiaoj.Ddd;
using Wiaoj.Ddd.DomainEvents;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Wiaoj.Ddd.EntityFrameworkCore.DependencyInjection;
using Wiaoj.Ddd.EntityFrameworkCore.Internal;
using Wiaoj.Ddd.EntityFrameworkCore.Internal.Claim;
using Wiaoj.Ddd.EntityFrameworkCore.Outbox;
using Wiaoj.Ddd.EntityFrameworkCore.Tests.Integration.Fixtures;
using Wiaoj.Serialization;
using Wiaoj.Serialization.SystemTextJson;

namespace Wiaoj.Ddd.EntityFrameworkCore.Tests.Integration;

// -----------------------------------------------------------------------------------------------
// The outbox writes one row per (event, handler) so a failing handler is retried alone; timestamps are
// UTC ticks so the claim query translates on every provider; and the claim itself is one provider-specific
// statement, because it is the one query LINQ cannot express.
// -----------------------------------------------------------------------------------------------
[Trait("Category", "Integration")]
[Trait("Feature", "Ddd")]
[Trait("Component", "Outbox")]
public sealed class OutboxTests {

    private static readonly DateTimeOffset Origin = new(2026, 3, 1, 12, 0, 0, TimeSpan.Zero);

    public static TheoryData<string> Providers => ["sqlite", "inmemory"];

    private static OutboxHarness CreateHarness(string provider, TimeProvider timeProvider) {
        return provider == "sqlite" ? OutboxHarness.Sqlite(timeProvider) : OutboxHarness.InMemory(timeProvider);
    }

    private static OutboxProcessor<OutboxTestContext> CreateProcessor(OutboxHarness harness, OutboxOptions options) =>
        CreateProcessor(harness, options, new OutboxClaimStrategyFactory());

    private static OutboxProcessor<OutboxTestContext> CreateProcessor(
        OutboxHarness harness, OutboxOptions options, OutboxClaimStrategyFactory claimStrategyFactory) {
        return new OutboxProcessor<OutboxTestContext>(
            harness.Services,
            new StaticOutboxContextRuntime<OutboxTestContext>(
                options,
                harness.Services.GetRequiredService<IOutboxContextRuntime<OutboxTestContext>>().Serializer,
                "worker-1"),
            NullLogger<OutboxProcessor<OutboxTestContext>>.Instance,
            claimStrategyFactory,
            harness.Services.GetRequiredService<IOutboxAliasRegistry>(),
            harness.Services.GetRequiredService<OutboxHandlerCatalog>(),
            harness.Services.GetRequiredService<OutboxSignal<OutboxTestContext>>());
    }

    private static async Task RaiseInvoiceAsync(OutboxHarness harness, long id) {
        using IServiceScope scope = harness.Services.CreateScope();
        OutboxTestContext context = scope.ServiceProvider.GetRequiredService<OutboxTestContext>();

        Invoice invoice = new(new InvoiceId(id), $"INV-{id}");
        invoice.Raise(Origin);
        context.Invoices.Add(invoice);

        await context.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private static async Task<List<OutboxMessage>> ReadRowsAsync(OutboxHarness harness) {
        using IServiceScope scope = harness.Services.CreateScope();
        OutboxTestContext context = scope.ServiceProvider.GetRequiredService<OutboxTestContext>();

        return await context.Set<OutboxMessage>().AsNoTracking()
            .OrderBy(m => m.HandlerAlias)
            .ToListAsync(TestContext.Current.CancellationToken);
    }


    public sealed class TheClaimedBatchOrder {
        [Fact]
        public async Task Dispatches_the_same_claimed_rows_in_occurrence_order_despite_return_order() {
            FakeTimeProvider time = new(Origin.AddMinutes(5));
            DispatchOrder log = new();
            await using OutboxHarness harness = OutboxHarness.Sqlite(time, services => {
                services.RemoveAll<IPostDomainEventHandler<InvoiceRaised>>();
                services.AddSingleton(log);
                services.AddScoped<IPostDomainEventHandler<InvoiceRaised>, OrderedInvoiceHandler>();
            });
            using(IServiceScope scope = harness.Services.CreateScope()) {
                OutboxTestContext context = scope.ServiceProvider.GetRequiredService<OutboxTestContext>();
                foreach((long id, DateTimeOffset when) in new[] { (3L, Origin.AddMinutes(1)), (2L, Origin), (1L, Origin) }) {
                    Invoice invoice = new(new InvoiceId(id), $"INV-{id}");
                    invoice.Raise(when);
                    context.Invoices.Add(invoice);
                }

                await context.SaveChangesAsync(TestContext.Current.CancellationToken);
            }

            List<OutboxMessage> rows = await ReadRowsAsync(harness);
            Assert.Equal(3, rows.Count);
            ISerializer<DddEfCoreOutboxSerializerKey> serializer =
                harness.Services.GetRequiredService<ISerializer<DddEfCoreOutboxSerializerKey>>();
            long ReadInvoiceId(OutboxMessage row) =>
                Assert.IsType<InvoiceRaised>(serializer.DeserializeFromString(row.Payload, typeof(InvoiceRaised))).InvoiceId;
            long[] tiedById = rows.Where(row => row.OccurredAtTicks == Origin.UtcTicks)
                .OrderBy(row => row.Id).Select(ReadInvoiceId).ToArray();
            Assert.Equal(2, tiedById.Length);
            Assert.Single(rows, row => row.OccurredAtTicks == Origin.AddMinutes(1).UtcTicks);
            long[] expected = [.. tiedById, 3];

            ReverseSqliteClaim claim = new();
            OutboxProcessor<OutboxTestContext> processor =
                CreateProcessor(harness, new OutboxOptions(), new OutboxClaimStrategyFactory(claim));
            Assert.Equal(3, await processor.ProcessBatchAsync(TestContext.Current.CancellationToken));

            Assert.Equal(expected.Reverse(), claim.Returned.Select(ReadInvoiceId));
            Assert.Equal(expected, log.InvoiceIds);
            List<OutboxMessage> completed = await ReadRowsAsync(harness);
            Assert.Equal(rows.Select(row => row.Id).Order(), completed.Select(row => row.Id).Order());
            Assert.All(completed, row => Assert.NotNull(row.ProcessedAtTicks));
        }
    }

    public sealed class DispatchOrder {
        public List<long> InvoiceIds { get; } = [];
    }

    [DomainEventHandlerAlias("invoices.order")]
    public sealed class OrderedInvoiceHandler(DispatchOrder order) : IPostDomainEventHandler<InvoiceRaised> {
        public ValueTask Handle(InvoiceRaised @event, CancellationToken cancellationToken = default) {
            order.InvoiceIds.Add(@event.InvoiceId);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class ReverseSqliteClaim : IOutboxClaimStrategy {
        public IReadOnlyList<OutboxMessage> Returned { get; private set; } = [];

        public async Task<IReadOnlyList<OutboxMessage>> ClaimAsync(
            DbContext dbContext,
            int batchSize,
            string workerId,
            long nowTicks,
            long lockExpiresAtTicks,
            string? partitionKey,
            CancellationToken cancellationToken) {
            IReadOnlyList<OutboxMessage> claimed = await new SqliteOutboxClaimStrategy().ClaimAsync(
                dbContext, batchSize, workerId, nowTicks, lockExpiresAtTicks, partitionKey, cancellationToken);
            this.Returned = claimed.OrderByDescending(row => row.OccurredAtTicks).ThenByDescending(row => row.Id).ToArray();
            return this.Returned;
        }
    }

    public sealed class TheEventMetadata {
        [Fact]
        public void Existing_json_round_trips_unchanged_with_default_and_generated_metadata() {
            // This is the existing default JSON shape for a derived event with the original read-only base metadata.
            const string legacy = """{"InvoiceId":509,"Id":"019ca8e9-8a00-7654-8123-123456789abc","OccurredAt":"2026-03-01T15:00:00+03:00"}""";
            Guid originalId = Guid.Parse("019ca8e9-8a00-7654-8123-123456789abc");
            DateTimeOffset originalTime = Origin.ToOffset(TimeSpan.FromHours(3));
            static ISerializer<DddEfCoreOutboxSerializerKey> GetSerializer(ServiceProvider provider) =>
                provider.GetRequiredService<IOutboxContextRuntime<OutboxTestContext>>().Serializer;

            using ServiceProvider reflectionProvider = RegisterSerializer(configure: null);
            using ServiceProvider generatedProvider = RegisterSerializer(options =>
                options.TypeInfoResolver = OutboxOccurrenceJsonContext.Default);
            foreach(ServiceProvider provider in new[] { reflectionProvider, generatedProvider }) {
                ISerializer<DddEfCoreOutboxSerializerKey> serializer = GetSerializer(provider);
                InvoiceOccurrence evt = Assert.IsType<InvoiceOccurrence>(
                    serializer.DeserializeFromString(legacy, typeof(InvoiceOccurrence)));
                Assert.Equal(originalId, evt.Id);
                Assert.True(originalTime.EqualsExact(evt.OccurredAt));
                Assert.Equal(509L, evt.InvoiceId);
                AssertSameJson(legacy, serializer.SerializeToString(evt, typeof(InvoiceOccurrence)));
            }

            // Outside the keyed Outbox configuration the base members stay get-only.
            InvoiceOccurrence ordinary = Assert.IsType<InvoiceOccurrence>(JsonSerializer.Deserialize<InvoiceOccurrence>(legacy));
            Assert.NotEqual(originalId, ordinary.Id);
        }

        [Fact]
        public void Custom_naming_and_payload_constructor_keep_working() {
            using ServiceProvider provider = RegisterSerializer(options => {
                options.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
                options.TypeInfoResolver = OutboxOccurrenceJsonContext.Default;
            });
            ISerializer<DddEfCoreOutboxSerializerKey> serializer =
                provider.GetRequiredService<IOutboxContextRuntime<OutboxTestContext>>().Serializer;
            ParameterizedOccurrence original = new(509);
            string payload = serializer.SerializeToString(original, typeof(ParameterizedOccurrence));
            Assert.Contains("\"invoiceId\":509", payload, StringComparison.Ordinal);
            ParameterizedOccurrence restored = Assert.IsType<ParameterizedOccurrence>(
                serializer.DeserializeFromString(payload, typeof(ParameterizedOccurrence)));
            Assert.Equal(original.InvoiceId, restored.InvoiceId);
            Assert.Equal(original.Id, restored.Id);
            Assert.True(original.OccurredAt.EqualsExact(restored.OccurredAt));
        }

        [Fact]
        public void Custom_event_converter_and_read_only_omission_remain_in_charge() {
            using ServiceProvider custom = RegisterSerializer(options => options.Converters.Add(new OccurrenceConverter()));
            ISerializer<DddEfCoreOutboxSerializerKey> customSerializer =
                custom.GetRequiredService<IOutboxContextRuntime<OutboxTestContext>>().Serializer;
            InvoiceOccurrence converted = Assert.IsType<InvoiceOccurrence>(
                customSerializer.DeserializeFromString("509", typeof(InvoiceOccurrence)));
            Assert.Equal(509L, converted.InvoiceId);
            Assert.Equal(Origin, converted.OccurredAt);
            Assert.Equal("509", customSerializer.SerializeToString(converted, typeof(InvoiceOccurrence)));

            using ServiceProvider omission = RegisterSerializer(options => options.IgnoreReadOnlyProperties = true);
            ISerializer<DddEfCoreOutboxSerializerKey> omissionSerializer =
                omission.GetRequiredService<IOutboxContextRuntime<OutboxTestContext>>().Serializer;
            JsonSerializerOptions outside = new() { IgnoreReadOnlyProperties = true };
            AssertSameJson(JsonSerializer.Serialize(converted, outside),
                omissionSerializer.SerializeToString(converted, typeof(InvoiceOccurrence)));
        }

        [Fact]
        public void Explicit_event_constructor_and_custom_serializer_are_not_replaced() {
            const string legacy = """{"Id":"019ca8e9-8a00-7654-8123-123456789abc","OccurredAt":"2026-03-01T15:00:00+03:00"}""";
            Guid originalId = Guid.Parse("019ca8e9-8a00-7654-8123-123456789abc");
            using ServiceProvider provider = RegisterSerializer(configure: null);
            ISerializer<DddEfCoreOutboxSerializerKey> serializer =
                provider.GetRequiredService<IOutboxContextRuntime<OutboxTestContext>>().Serializer;
            ConstructorOwnedOccurrence restored = Assert.IsType<ConstructorOwnedOccurrence>(
                serializer.DeserializeFromString(legacy, typeof(ConstructorOwnedOccurrence)));
            Assert.Equal(originalId, restored.BoundId);
            Assert.NotEqual(originalId, restored.Id);
            Assert.True(Origin.ToOffset(TimeSpan.FromHours(3)).AddHours(1).EqualsExact(restored.OccurredAt));

            ServiceCollection services = new();
            SystemTextJsonSerializer<DddEfCoreOutboxSerializerKey> applicationSerializer = new();
            services.AddDdd(ddd => ddd.AddEntityFrameworkCore<OutboxTestContext>(options => {
                options.DisableOutboxProcessor();
                options.UseSerializer(_ => applicationSerializer);
            }));
            using ServiceProvider custom = services.BuildServiceProvider();
            Assert.Same(applicationSerializer,
                custom.GetRequiredService<IOutboxContextRuntime<OutboxTestContext>>().Serializer);
        }

        [Fact]
        public void A_legacy_payload_without_an_Id_still_reads_but_cannot_restore_it() {
            const string legacy = """{"InvoiceId":509,"OccurredAt":"2026-03-01T15:00:00+03:00"}""";
            using ServiceProvider provider = RegisterSerializer(configure: null);
            ISerializer<DddEfCoreOutboxSerializerKey> serializer =
                provider.GetRequiredService<IOutboxContextRuntime<OutboxTestContext>>().Serializer;
            InvoiceOccurrence restored = Assert.IsType<InvoiceOccurrence>(
                serializer.DeserializeFromString(legacy, typeof(InvoiceOccurrence)));
            Assert.Equal(509L, restored.InvoiceId);
            Assert.True(Origin.ToOffset(TimeSpan.FromHours(3)).EqualsExact(restored.OccurredAt));
            Assert.Equal(7, restored.Id.Version);
        }

        private static ServiceProvider RegisterSerializer(Action<JsonSerializerOptions>? configure) {
            ServiceCollection services = new();
            services.AddDdd(ddd => ddd.AddEntityFrameworkCore<OutboxTestContext>(options => {
                options.DisableOutboxProcessor();
                if(configure is null) {
                    options.UseSystemTextJson();
                } else {
                    options.UseSystemTextJson(configure);
                }
            }));
            return services.BuildServiceProvider();
        }

        private static void AssertSameJson(string expectedJson, string actualJson) {
            using JsonDocument expected = JsonDocument.Parse(expectedJson);
            using JsonDocument actual = JsonDocument.Parse(actualJson);
            Assert.True(JsonElement.DeepEquals(expected.RootElement, actual.RootElement), actualJson);
        }

        private sealed class OccurrenceConverter : JsonConverter<InvoiceOccurrence> {
            public override InvoiceOccurrence Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
                new(Origin) { InvoiceId = reader.GetInt64() };

            public override void Write(Utf8JsonWriter writer, InvoiceOccurrence value, JsonSerializerOptions options) =>
                writer.WriteNumberValue(value.InvoiceId);
        }

        [Fact]
        public async Task Preserves_the_occurrence_across_persisted_fan_out_and_a_real_retry() {
            FakeTimeProvider time = new(Origin.AddHours(2));
            OccurrenceLog log = new();
            await using OutboxHarness harness = OutboxHarness.Sqlite(time, services => {
                services.RemoveAll<ISerializer<DddEfCoreOutboxSerializerKey>>();
                services.AddSingleton(log);
                services.AddScoped<IPostDomainEventHandler<InvoiceOccurrence>, OccurrenceLedger>();
                services.AddScoped<IPostDomainEventHandler<InvoiceOccurrence>, OccurrenceNotify>();
            });
            InvoiceOccurrence original = new(Origin.ToOffset(TimeSpan.FromHours(3))) { InvoiceId = 509 };

            using(IServiceScope scope = harness.Services.CreateScope()) {
                OutboxTestContext context = scope.ServiceProvider.GetRequiredService<OutboxTestContext>();
                Invoice invoice = new(new InvoiceId(original.InvoiceId), "INV-509");
                invoice.RaiseDomainEvent(original);
                context.Invoices.Add(invoice);
                await context.SaveChangesAsync(TestContext.Current.CancellationToken);
            }

            List<OutboxMessage> originalRows = await ReadRowsAsync(harness);
            Assert.Equal(2, originalRows.Count);
            OutboxMessage ledger = Assert.Single(originalRows, row => row.HandlerAlias == "invoices.occurrence.ledger");
            OutboxMessage notify = Assert.Single(originalRows, row => row.HandlerAlias == "invoices.occurrence.notify");
            Assert.NotEqual(ledger.Id, notify.Id);
            Assert.All(originalRows, row => {
                Assert.NotEqual(original.Id, row.Id);
                Assert.Equal(Origin.UtcTicks, row.OccurredAtTicks);
            });

            OutboxProcessor<OutboxTestContext> processor = CreateProcessor(harness, new OutboxOptions());
            Assert.Equal(2, await processor.ProcessBatchAsync(TestContext.Current.CancellationToken));

            List<OutboxMessage> rowsAfterFailure = await ReadRowsAsync(harness);
            Assert.NotNull(Assert.Single(rowsAfterFailure, row => row.Id == ledger.Id).ProcessedAtTicks);
            OutboxMessage retry = Assert.Single(rowsAfterFailure, row => row.Id == notify.Id);
            Assert.Equal(1, retry.Attempts);
            Assert.Null(retry.ProcessedAtTicks);
            Assert.True(retry.NextAttemptAtTicks > time.GetUtcNow().UtcTicks);

            time.SetUtcNow(new DateTimeOffset(retry.NextAttemptAtTicks, TimeSpan.Zero).AddSeconds(1));
            Assert.Equal(1, await processor.ProcessBatchAsync(TestContext.Current.CancellationToken));
            List<OutboxMessage> completedRows = await ReadRowsAsync(harness);
            Assert.Equal(2, completedRows.Count);
            Assert.All(completedRows, row => Assert.NotNull(row.ProcessedAtTicks));

            Assert.Single(log.Events, call => call.Handler == "ledger");
            Assert.Equal(2, log.Events.Count(call => call.Handler == "notify"));
            Assert.All(log.Events, call => {
                Assert.NotSame(original, call.Event);
                Assert.Equal(original.Id, call.Event.Id);
                Assert.True(original.OccurredAt.EqualsExact(call.Event.OccurredAt));
                Assert.Equal(original.InvoiceId, call.Event.InvoiceId);
            });
        }
    }

    [DomainEventAlias("invoices.occurrence.v1")]
    public sealed record InvoiceOccurrence : DomainEvent {
        public InvoiceOccurrence() { }
        public InvoiceOccurrence(DateTimeOffset occurredAt) : base(occurredAt) { }
        public long InvoiceId { get; init; }
    }

    public sealed record ParameterizedOccurrence(long InvoiceId) : DomainEvent;

    public sealed record ConstructorOwnedOccurrence : DomainEvent {
        [JsonConstructor]
        public ConstructorOwnedOccurrence(Guid id, DateTimeOffset occurredAt) : base(occurredAt.AddHours(1)) {
            this.BoundId = id;
        }

        [JsonIgnore]
        public Guid BoundId { get; }
    }

    public sealed class OccurrenceLog {
        public List<(string Handler, InvoiceOccurrence Event)> Events { get; } = [];
    }

    [DomainEventHandlerAlias("invoices.occurrence.ledger")]
    public sealed class OccurrenceLedger(OccurrenceLog log) : IPostDomainEventHandler<InvoiceOccurrence> {
        public ValueTask Handle(InvoiceOccurrence @event, CancellationToken cancellationToken = default) {
            log.Events.Add(("ledger", @event));
            return ValueTask.CompletedTask;
        }
    }

    [DomainEventHandlerAlias("invoices.occurrence.notify")]
    public sealed class OccurrenceNotify(OccurrenceLog log) : IPostDomainEventHandler<InvoiceOccurrence> {
        public ValueTask Handle(InvoiceOccurrence @event, CancellationToken cancellationToken = default) {
            bool firstAttempt = !log.Events.Any(call => call.Handler == "notify");
            log.Events.Add(("notify", @event));
            return firstAttempt
                ? ValueTask.FromException(new InvalidOperationException("One controlled notification retry."))
                : ValueTask.CompletedTask;
        }
    }

    public sealed class TheFailedPreCommitRetry {
        [Theory]
        [InlineData(false, false, false)]
        [InlineData(true, false, false)]
        [InlineData(true, true, false)]
        [InlineData(true, false, true)]
        public async Task Reject_same_lease_and_allow_a_fresh_relational_scope(
            bool failOnChild, bool cancel, bool pooled) {
            CancellationToken ct = TestContext.Current.CancellationToken;
            using CancellationTokenSource firstSave = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var gate = new PreCommitRetryGate(failOnChild, cancel ? firstSave : null);

            await using OutboxHarness harness = OutboxHarness.Sqlite(new FakeTimeProvider(Origin), services => {
                services.RemoveAll<IDomainEventDispatcher>();
                services.AddDdd();
                services.AddSingleton(gate);
                services.AddScoped<IPreDomainEventHandler<InvoiceRetryEvent>, RetryPreCommitHandler>();
                services.AddScoped<IPostDomainEventHandler<InvoiceRetryEvent>, RetryPostCommitHandler>();
            }, pooled);

            OutboxTestContext first;
            using(IServiceScope scope = harness.Services.CreateScope()) {
                first = scope.ServiceProvider.GetRequiredService<OutboxTestContext>();
                await using(var transaction = await first.Database.BeginTransactionAsync(ct)) {
                    Stage(first, gate);
                    if(cancel) {
                        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first.SaveChangesAsync(firstSave.Token));
                    } else {
                        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => first.SaveChangesAsync(firstSave.Token));
                        Assert.Equal("Controlled pre-commit failure.", failure.Message);
                    }
                    await transaction.RollbackAsync(ct);
                }

                Assert.False(await first.Invoices.AsNoTracking().AnyAsync(ct));
                Assert.False(await first.Set<OutboxMessage>().AsNoTracking().AnyAsync(ct));

                Exception? retryFailure = await Record.ExceptionAsync(() => first.SaveChangesAsync(ct));
                // Query the database, never the change tracker, even when running against old code.
                bool aggregateCommitted = await first.Invoices.AsNoTracking().AnyAsync(ct);
                int outboxRows = await first.Set<OutboxMessage>().AsNoTracking().CountAsync(ct);
                Assert.False(aggregateCommitted,
                    $"A retry of the same context silently persisted an aggregate with {outboxRows} outbox rows.");
                Assert.Equal(0, outboxRows);
                Assert.Contains("fresh DbContext", Assert.IsType<InvalidOperationException>(retryFailure).Message);
                Assert.Contains("fresh DbContext", Assert.Throws<InvalidOperationException>(() => first.SaveChanges()).Message);
                Assert.False(await first.Set<OutboxMessage>().AsNoTracking().AnyAsync(ct));
            }

            using(IServiceScope newScope = harness.Services.CreateScope()) {
                OutboxTestContext fresh = newScope.ServiceProvider.GetRequiredService<OutboxTestContext>();
                if(pooled) {
                    Assert.Same(first, fresh); // Same object, new EF context lease.
                } else {
                    Assert.NotSame(first, fresh);
                }

                Stage(fresh, gate);
                await fresh.SaveChangesAsync(ct);
                Assert.True(await fresh.Invoices.AsNoTracking().AnyAsync(ct));
            }

            Assert.Equal(2, (await ReadRowsAsync(harness)).Count);
            Assert.Equal(2, await CreateProcessor(harness, new OutboxOptions()).ProcessBatchAsync(ct));
            Assert.Equal(1, harness.Log.CountOf("retry-root"));
            Assert.Equal(1, harness.Log.CountOf("retry-child"));
        }

        private static void Stage(OutboxTestContext context, PreCommitRetryGate gate) {
            Invoice invoice = new(new InvoiceId(41), "INV-RETRY");
            gate.Invoice = invoice;
            invoice.RaiseRetryEvent(Origin);
            context.Invoices.Add(invoice);
        }
    }

    public sealed class TheFanOut {
        [Theory]
        [MemberData(nameof(Providers), MemberType = typeof(OutboxTests))]
        public async Task Should_Write_One_Row_Per_Handler(string provider) {
            FakeTimeProvider time = new(Origin);
            await using OutboxHarness harness = CreateHarness(provider, time);

            await RaiseInvoiceAsync(harness, 1);

            List<OutboxMessage> rows = await ReadRowsAsync(harness);

            Assert.Equal(2, rows.Count);
            Assert.Equal(["invoices.ledger", "invoices.notify"], rows.Select(r => r.HandlerAlias));
            Assert.All(rows, r => Assert.Equal("invoices.raised.v1", r.EventAlias));
            Assert.All(rows, r => Assert.Null(r.ProcessedAtTicks));
        }

        [Theory]
        [MemberData(nameof(Providers), MemberType = typeof(OutboxTests))]
        public async Task Should_Persist_The_Rows_In_The_Same_Transaction_As_The_Aggregate(string provider) {
            FakeTimeProvider time = new(Origin);
            await using OutboxHarness harness = CreateHarness(provider, time);

            using(IServiceScope scope = harness.Services.CreateScope()) {
                OutboxTestContext context = scope.ServiceProvider.GetRequiredService<OutboxTestContext>();

                Invoice invoice = new(new InvoiceId(1), "INV-1");
                invoice.Raise(Origin);
                context.Invoices.Add(invoice);

                // Rows exist only after the save that also wrote the aggregate.
                Assert.Empty(await ReadRowsAsync(harness));
                await context.SaveChangesAsync(TestContext.Current.CancellationToken);
            }

            Assert.Equal(2, (await ReadRowsAsync(harness)).Count);
        }
    }

    public sealed class TheDispatch {
        [Theory]
        [MemberData(nameof(Providers), MemberType = typeof(OutboxTests))]
        public async Task Should_Run_Every_Handler_And_Mark_Each_Row_Processed(string provider) {
            FakeTimeProvider time = new(Origin);
            await using OutboxHarness harness = CreateHarness(provider, time);
            await RaiseInvoiceAsync(harness, 1);

            OutboxProcessor<OutboxTestContext> processor = CreateProcessor(harness, new OutboxOptions());
            int claimed = await processor.ProcessBatchAsync(TestContext.Current.CancellationToken);

            Assert.Equal(2, claimed);
            Assert.Equal(1, harness.Log.CountOf("ledger"));
            Assert.Equal(1, harness.Log.CountOf("notify"));
            Assert.All(await ReadRowsAsync(harness), r => Assert.NotNull(r.ProcessedAtTicks));
        }

        [Theory]
        [MemberData(nameof(Providers), MemberType = typeof(OutboxTests))]
        public async Task Should_Not_Replay_A_Succeeding_Handler_When_A_Sibling_Fails(string provider) {
            FakeTimeProvider time = new(Origin);
            await using OutboxHarness harness = CreateHarness(provider, time);
            harness.Log.AlwaysFailing = "notify";

            await RaiseInvoiceAsync(harness, 1);

            OutboxOptions options = new();
            OutboxProcessor<OutboxTestContext> processor = CreateProcessor(harness, options);

            await processor.ProcessBatchAsync(TestContext.Current.CancellationToken);

            // Second pass, after the backoff has elapsed: only the failing row is claimable.
            time.Advance(options.RetryPolicy.MaxDelay);
            await processor.ProcessBatchAsync(TestContext.Current.CancellationToken);

            // This is the whole point of a row per handler.
            Assert.Equal(1, harness.Log.CountOf("ledger"));
            Assert.Equal(2, harness.Log.CountOf("notify"));

            List<OutboxMessage> rows = await ReadRowsAsync(harness);
            Assert.NotNull(rows.Single(r => r.HandlerAlias == "invoices.ledger").ProcessedAtTicks);
            Assert.Null(rows.Single(r => r.HandlerAlias == "invoices.notify").ProcessedAtTicks);
        }
    }

    public sealed class TheRetryAndDeadLetter {
        [Theory]
        [MemberData(nameof(Providers), MemberType = typeof(OutboxTests))]
        public async Task Should_Not_Reclaim_A_Failed_Row_Before_Its_Backoff_Elapses(string provider) {
            FakeTimeProvider time = new(Origin);
            await using OutboxHarness harness = CreateHarness(provider, time);
            harness.Log.AlwaysFailing = "notify";

            await RaiseInvoiceAsync(harness, 1);

            OutboxProcessor<OutboxTestContext> processor = CreateProcessor(harness, new OutboxOptions());
            await processor.ProcessBatchAsync(TestContext.Current.CancellationToken);

            Assert.Equal(1, harness.Log.CountOf("notify"));

            // No time has passed, so the row is still serving its backoff.
            int claimed = await processor.ProcessBatchAsync(TestContext.Current.CancellationToken);

            Assert.Equal(0, claimed);
            Assert.Equal(1, harness.Log.CountOf("notify"));
        }

        [Theory]
        [MemberData(nameof(Providers), MemberType = typeof(OutboxTests))]
        public async Task Should_Dead_Letter_A_Row_Once_Its_Attempts_Run_Out(string provider) {
            FakeTimeProvider time = new(Origin);
            await using OutboxHarness harness = CreateHarness(provider, time);
            harness.Log.AlwaysFailing = "notify";

            OutboxOptions options = new() { RetryPolicy = new OutboxRetryPolicy { MaxAttempts = 3 } };
            await RaiseInvoiceAsync(harness, 1);

            OutboxProcessor<OutboxTestContext> processor = CreateProcessor(harness, options);

            for(int attempt = 0; attempt < 3; attempt++) {
                await processor.ProcessBatchAsync(TestContext.Current.CancellationToken);
                time.Advance(options.RetryPolicy.MaxDelay);
            }

            OutboxMessage failed = (await ReadRowsAsync(harness)).Single(r => r.HandlerAlias == "invoices.notify");

            Assert.NotNull(failed.DeadLetteredAtTicks);
            Assert.Equal(3, failed.Attempts);
            Assert.NotNull(failed.LastError);

            // Terminal means terminal: no further claim, however long we wait.
            time.Advance(TimeSpan.FromDays(1));
            Assert.Equal(0, await processor.ProcessBatchAsync(TestContext.Current.CancellationToken));
            Assert.Equal(3, harness.Log.CountOf("notify"));
        }

        [Theory]
        [MemberData(nameof(Providers), MemberType = typeof(OutboxTests))]
        public async Task Should_Dead_Letter_Rather_Than_Retry_When_The_Handler_No_Longer_Exists(string provider) {
            FakeTimeProvider time = new(Origin);
            await using OutboxHarness harness = CreateHarness(provider, time);

            await RaiseInvoiceAsync(harness, 1);

            // Rewrite one row to name a handler nothing registers, as a removed handler would leave behind.
            using(IServiceScope scope = harness.Services.CreateScope()) {
                OutboxTestContext context = scope.ServiceProvider.GetRequiredService<OutboxTestContext>();
                OutboxMessage row = await context.Set<OutboxMessage>()
                    .FirstAsync(m => m.HandlerAlias == "invoices.notify", TestContext.Current.CancellationToken);

                context.Entry(row).Property(nameof(OutboxMessage.HandlerAlias)).CurrentValue = "invoices.deleted-handler";
                await context.SaveChangesAsync(TestContext.Current.CancellationToken);
            }

            OutboxProcessor<OutboxTestContext> processor = CreateProcessor(harness, new OutboxOptions());
            await processor.ProcessBatchAsync(TestContext.Current.CancellationToken);

            OutboxMessage orphan = (await ReadRowsAsync(harness)).Single(r => r.HandlerAlias == "invoices.deleted-handler");

            Assert.NotNull(orphan.DeadLetteredAtTicks);
            Assert.Contains("no longer registered", orphan.LastError, StringComparison.Ordinal);
        }
    }

    public sealed class TheClaim {
        [Theory]
        [MemberData(nameof(Providers), MemberType = typeof(OutboxTests))]
        public async Task Should_Respect_The_Batch_Size(string provider) {
            FakeTimeProvider time = new(Origin);
            await using OutboxHarness harness = CreateHarness(provider, time);

            for(long id = 1; id <= 5; id++) {
                await RaiseInvoiceAsync(harness, id);
            }

            // 5 invoices x 2 handlers = 10 rows; a batch of 3 must claim exactly 3.
            OutboxProcessor<OutboxTestContext> processor = CreateProcessor(harness, new OutboxOptions { BatchSize = 3 });

            Assert.Equal(3, await processor.ProcessBatchAsync(TestContext.Current.CancellationToken));
            Assert.Equal(3, harness.Log.Calls.Count);
        }

        [Theory]
        [MemberData(nameof(Providers), MemberType = typeof(OutboxTests))]
        public async Task Should_Claim_Nothing_When_The_Outbox_Is_Empty(string provider) {
            FakeTimeProvider time = new(Origin);
            await using OutboxHarness harness = CreateHarness(provider, time);

            OutboxProcessor<OutboxTestContext> processor = CreateProcessor(harness, new OutboxOptions());

            Assert.Equal(0, await processor.ProcessBatchAsync(TestContext.Current.CancellationToken));
        }

        [Fact]
        public async Task Should_Refuse_A_Provider_It_Has_No_Claim_Statement_For() {
            IOutboxClaimStrategy strategy = new UnsupportedOutboxClaimStrategy("Some.Exotic.Provider");

            NotSupportedException failure = await Assert.ThrowsAsync<NotSupportedException>(() =>
                strategy.ClaimAsync(null!, 1, "w", 0, 0, null, TestContext.Current.CancellationToken));

            Assert.Contains("Some.Exotic.Provider", failure.Message, StringComparison.Ordinal);
        }

        [Fact]
        public async Task Should_Throw_When_OutboxMessage_Is_Not_In_Model_For_InMemory() {
            DbContextOptions<ContextWithoutOutbox> options = new DbContextOptionsBuilder<ContextWithoutOutbox>()
                .UseInMemoryDatabase(Guid.NewGuid().ToString())
                .Options;

            await using ContextWithoutOutbox context = new(options);
            InMemoryOutboxClaimStrategy strategy = new();

            InvalidOperationException failure = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                strategy.ClaimAsync(context, 10, "worker", 0, 0, null, TestContext.Current.CancellationToken));

            Assert.Contains("Call modelBuilder.ApplyDddOutbox() from OnModelCreating", failure.Message, StringComparison.Ordinal);
        }

        [Fact]
        public void Should_Not_Register_OutboxProcessor_When_Disabled() {
            ServiceCollection services = new();
            services.AddDdd(ddd => {
                ddd.AddEntityFrameworkCore<OutboxTestContext>(options => {
                    options.DisableOutboxProcessor();
                });
            });

            Assert.DoesNotContain(services, d => d.ImplementationType == typeof(OutboxProcessor<OutboxTestContext>));
        }

        private sealed class ContextWithoutOutbox(DbContextOptions<ContextWithoutOutbox> options) : DbContext(options);
    }
}

internal sealed class StaticOutboxContextRuntime<TContext>(
    OutboxOptions options,
    ISerializer<DddEfCoreOutboxSerializerKey> serializer,
    string instanceId) : IOutboxContextRuntime<TContext> where TContext : DbContext {
    public OutboxOptions CurrentOptions => options;
    public ISerializer<DddEfCoreOutboxSerializerKey> Serializer => serializer;
    public string InstanceId => instanceId;
}

[JsonSerializable(typeof(OutboxTests.InvoiceOccurrence))]
[JsonSerializable(typeof(OutboxTests.ParameterizedOccurrence))]
internal partial class OutboxOccurrenceJsonContext : JsonSerializerContext;
