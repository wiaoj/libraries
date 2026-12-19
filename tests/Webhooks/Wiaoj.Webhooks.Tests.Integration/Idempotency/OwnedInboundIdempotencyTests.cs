using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Wiaoj.Idempotency;
using Wiaoj.Security;
using Wiaoj.Security.Testing;
using Wiaoj.Serialization;
using Wiaoj.Serialization.SystemTextJson;
using Wiaoj.Webhooks.AspNetCore;
using Wiaoj.Webhooks.AspNetCore.Context;
using Wiaoj.Webhooks.AspNetCore.Filters;
using Wiaoj.Webhooks.AspNetCore.Metadata;
using Xunit;

namespace Wiaoj.Webhooks.Tests.Integration.Idempotency;

public sealed class OwnedInboundIdempotencyTests {
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(1);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Confirmed_delivery_and_duplicate_acknowledge_once(bool hub) {
        CancellationToken ct = TestContext.Current.CancellationToken;
        ProbeStore store = new();
        Handler handler = new();
        await using WebApplication app = await StartAsync(hub, store, handler, ct);
        using HttpClient client = app.GetTestClient();

        using HttpResponseMessage first = await SendAsync(client, ct);
        using HttpResponseMessage duplicate = await SendAsync(client, ct);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, duplicate.StatusCode);
        Assert.Equal(1, handler.Calls);
        Assert.Equal(1, store.Completions);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Missing_pending_or_unavailable_store_never_dispatches(bool hub) {
        CancellationToken ct = TestContext.Current.CancellationToken;
        Handler handler = new();
        await using (WebApplication missing = await StartAsync(hub, null, handler, ct)) {
            using HttpClient client = missing.GetTestClient();
            await AssertUnavailableAsync(client, ct);
        }
        ProbeStore store = new() { FailAdmission = true };
        await using WebApplication app = await StartAsync(hub, store, handler, ct);
        using HttpClient ownedClient = app.GetTestClient();
        await AssertUnavailableAsync(ownedClient, ct);
        Assert.Equal(0, handler.Calls);

        store.FailAdmission = false;
        (IdempotencyKey key, Guid owner) = await store.ReserveForFixtureAsync(ScopedKey, ct);
        await AssertUnavailableAsync(ownedClient, ct);
        Assert.Equal(0, handler.Calls);
        Assert.Null(store.Released);
        Assert.True(await store.Inner.TryCompleteAsync(key, owner, ct));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Cancellation_after_admission_does_not_release_newer_claim(bool hub) {
        using CancellationTokenSource watchdog = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        watchdog.CancelAfter(TimeSpan.FromSeconds(15));
        CancellationToken ct = watchdog.Token;
        using CancellationTokenSource request = new();
        ProbeStore store = new() { AfterAcquired = request.Cancel };
        Handler handler = new();
        store.BeforeRelease = async (key, token) => {
            (IdempotencyKey storedKey, Guid newer) = await store.ReserveForFixtureAsync(key, token);
            store.Replacement = (storedKey, newer);
        };
        // Expiring the old lease must not also advance the receiver's cleanup budget.
        await using WebApplication app = await StartAsync(hub, store, handler, ct, request.Token,
            requestClock: new FakeTimeProvider());
        using HttpClient client = app.GetTestClient();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => SendAsync(client, ct));
        // TestServer can observe the request cancellation before server-side cleanup completes.
        await store.ReleaseFinished.Task.WaitAsync(ct);
        Assert.Equal(0, handler.Calls);
        var first = Assert.IsType<(IdempotencyKey Key, Guid Owner)>(store.Released);
        var successor = Assert.IsType<(IdempotencyKey Key, Guid Owner)>(store.Replacement);
        Assert.Equal(first.Key, successor.Key);
        Assert.Equal(store.FirstOwner, first.Owner);
        Assert.NotEqual(first.Owner, successor.Owner);
        Assert.False(store.ReleaseSucceeded);
        Assert.True(await store.Inner.TryCompleteAsync(successor.Key, successor.Owner, ct));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Unconfirmed_completion_is_not_acknowledged_or_reexecuted(bool hub) {
        CancellationToken ct = TestContext.Current.CancellationToken;
        ProbeStore store = new() { IgnoreCompletion = true };
        Handler handler = new();
        await using WebApplication app = await StartAsync(hub, store, handler, ct);
        using HttpClient client = app.GetTestClient();
        await AssertUnavailableAsync(client, ct);
        await AssertUnavailableAsync(client, ct);
        Assert.Equal(1, handler.Calls);
        Assert.Equal(1, store.Completions);
        Assert.Null(store.Released);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Late_admission_does_not_detach_or_dispatch(bool hub) {
        using CancellationTokenSource watchdog = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        watchdog.CancelAfter(TimeSpan.FromSeconds(15));
        CancellationToken ct = watchdog.Token;
        ProbeStore store = new() { GateAdmission = true };
        Handler handler = new();
        await using WebApplication app = await StartAsync(hub, store, handler, ct);
        using HttpClient client = app.GetTestClient();
        Task<HttpResponseMessage> pending = SendAsync(client, ct);
        RequestLifetime? scope = null;
        try {
            await store.Entered.Task.WaitAsync(ct);
            store.Clock.Advance(TimeSpan.FromSeconds(2));
            await store.Canceled.Task.WaitAsync(ct);
            Assert.False(pending.IsCompleted);
            scope = Assert.IsType<RequestLifetime>(store.RequestScope);
            Assert.False(scope.Disposed.Task.IsCompleted);
            Assert.Equal(0, handler.Calls);
        }
        finally {
            store.Proceed.TrySetResult();
        }
        using HttpResponseMessage response = await pending;
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal(0, handler.Calls);
        Assert.Equal(store.FirstOwner, store.Released?.Item2);
        Assert.True(store.ReleaseSucceeded);
        Assert.Equal(0, store.Completions);
        await Assert.IsType<RequestLifetime>(scope).Disposed.Task.WaitAsync(ct);
    }

    [Fact]
    public async Task Elapsed_budget_rejects_admission_even_before_timer_callback() {
        using CancellationTokenSource watchdog = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        watchdog.CancelAfter(TimeSpan.FromSeconds(15));
        CancellationToken ct = watchdog.Token;
        ProbeStore store = new() { GateAdmission = true };
        Handler handler = new();
        DelayedTimerClock clock = new();
        await using WebApplication app = await StartAsync(true, store, handler, ct, requestClock: clock);
        using HttpClient client = app.GetTestClient();
        Task<HttpResponseMessage> pending = SendAsync(client, ct);
        try {
            await store.Entered.Task.WaitAsync(ct);
            clock.Advance(TimeSpan.FromSeconds(2));
            Assert.False(store.Canceled.Task.IsCompleted);
        }
        finally {
            store.Proceed.TrySetResult();
        }
        using HttpResponseMessage response = await pending;
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal(0, handler.Calls);
        Assert.True(store.ReleaseSucceeded);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Route_materialization_rejects_inline_handlers_in_either_order(bool configureFirst) {
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        await using WebApplication app = builder.Build();
        RouteHandlerBuilder route = app.MapWebhook("/receiver");
        if(configureFirst) route.RequireOwnedIdempotency("receiver:fixture", Window);
        route.On<FixtureEvent>("fixture.event", static () => Results.Ok());
        if(!configureFirst) route.RequireOwnedIdempotency("receiver:fixture", Window);
        Assert.Throws<InvalidOperationException>(() => ((IEndpointRouteBuilder)app).DataSources.SelectMany(source => source.Endpoints).ToArray());
    }

    [Fact]
    public async Task Same_wire_id_is_independent_between_scopes() {
        CancellationToken ct = TestContext.Current.CancellationToken;
        ProbeStore store = new();
        Handler handler = new();
        await using WebApplication first = await StartAsync(true, store, handler, ct);
        await using WebApplication other = await StartAsync(true, store, handler, ct, scope: "receiver:other");
        using HttpClient firstClient = first.GetTestClient();
        using HttpClient otherClient = other.GetTestClient();
        using HttpResponseMessage firstReply = await SendAsync(firstClient, ct);
        IdempotencyKey firstKey = store.LastKey;
        using HttpResponseMessage otherReply = await SendAsync(otherClient, ct);
        Assert.Equal(HttpStatusCode.OK, firstReply.StatusCode);
        Assert.Equal(HttpStatusCode.OK, otherReply.StatusCode);
        Assert.Equal(ScopedKey, firstKey);
        Assert.NotEqual(firstKey, store.LastKey);
        Assert.Equal(2, handler.Calls);
    }

    [Fact]
    public async Task Stale_completion_cannot_acknowledge_or_consume_a_successor_claim() {
        CancellationToken ct = TestContext.Current.CancellationToken;
        ProbeStore store = new();
        Handler handler = new() {
            AfterInvocation = async token => {
                store.Replacement = await store.ReserveForFixtureAsync(store.LastKey, token);
            }
        };
        await using WebApplication app = await StartAsync(true, store, handler, ct);
        using HttpClient client = app.GetTestClient();
        await AssertUnavailableAsync(client, ct);
        await AssertUnavailableAsync(client, ct);
        Assert.Equal(1, handler.Calls);
        Assert.Null(store.Released);
        var successor = Assert.IsType<(IdempotencyKey Key, Guid Owner)>(store.Replacement);
        Assert.True(await store.Inner.TryCompleteAsync(successor.Key, successor.Owner, ct));
    }

    private static async Task<WebApplication> StartAsync(bool hub, ProbeStore? store, Handler handler,
        CancellationToken ct, CancellationToken requestToken = default, string scope = "receiver:fixture",
        TimeProvider? requestClock = null) {
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton<ISerializer<WebhookSerializerKey>, SystemTextJsonSerializer<WebhookSerializerKey>>();
        builder.Services.AddSingleton<ISecretProtector<WebhookSigningContext>, FakeSecretProtector<WebhookSigningContext>>();
        builder.Services.AddSingleton<IWebhookReceiverHandler<FixtureEvent>>(handler);
        builder.Services.AddScoped<RequestLifetime>();
        builder.Services.AddWiaojWebhooks(webhooks => {
            webhooks.UseInMemoryTransport().AllowPrivateNetworks();
            webhooks.RegisterEvent<FixtureEvent>("fixture.event");
            webhooks.AddInboundReceiver(inbound => inbound.AddPolicy("fixture", policy => policy.WithEventFromHeader("X-Fixture-Event")));
        });
        if(store is not null) {
            builder.Services.AddSingleton<IIdempotencyStore>(store);
            builder.Services.AddSingleton<TimeProvider>(requestClock ?? store.Clock);
        }
        var app = builder.Build();
        app.Use(async (context, next) => {
            if(requestToken.CanBeCanceled) context.RequestAborted = requestToken;
            if(store is not null) store.RequestScope = context.RequestServices.GetRequiredService<RequestLifetime>();
            await next(context);
        });
        RouteHandlerBuilder route;
        if(hub) {
            route = app.MapWebhook("/receiver").MapHandler<FixtureEvent>("fixture.event");
        }
        else {
            var metadata = new WebhookReceiverEndpointMetadata();
            route = app.MapPost("/receiver", static () => Results.Ok()).WithMetadata(metadata)
                .AddEndpointFilter(new WebhookReceiverEndpointFilter<FixtureEvent>(metadata));
        }
        route.UsePolicy("fixture").AllowUnsigned().RequireOwnedIdempotency(scope, Window);
        await app.StartAsync(ct);
        return app;
    }

    private static async Task<HttpResponseMessage> SendAsync(HttpClient client, CancellationToken ct) {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/receiver") {
            // Match the case-sensitive default serializer registered by this fixture.
            Content = new StringContent("""{"Name":"verified"}""", Encoding.UTF8, "application/json")
        };
        request.Headers.Add("X-Fixture-Event", "fixture.event");
        request.Headers.Add("Webhook-Id", "fixture-1");
        return await client.SendAsync(request, ct);
    }

    private static async Task AssertUnavailableAsync(HttpClient client, CancellationToken ct) {
        using HttpResponseMessage response = await SendAsync(client, ct);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct));
        Assert.Equal("urn:wiaoj:webhooks:inbound-idempotency-unavailable", body.RootElement.GetProperty("type").GetString());
    }

    // Known SHA-256 of the documented scope framing and the fixture's delivery header.
    private static IdempotencyKey ScopedKey => new("webhooks:inbound:owned:C09925348C5B84AE9655207987DA2386AE570BDE43F0CAE343D89692F17FEC71");

    public sealed record FixtureEvent(string Name) : IWebhookEvent;

    private sealed class Handler : IWebhookReceiverHandler<FixtureEvent> {
        public int Calls { get; private set; }
        public Func<CancellationToken, Task>? AfterInvocation { get; init; }

        public Task HandleAsync(WebhookReceiverContext<FixtureEvent> context, CancellationToken cancellationToken) {
            Assert.Equal("verified", context.Payload.Name);
            Assert.Equal("inbound:id:fixture-1", context.IdempotencyKey?.Value);
            this.Calls++;
            return this.AfterInvocation?.Invoke(cancellationToken) ?? Task.CompletedTask;
        }
    }

    // Advance monotonic time independently of dispatching the budget timer callback.
    private sealed class DelayedTimerClock : FakeTimeProvider {
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
            base.CreateTimer(callback, state, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    private sealed class RequestLifetime : IDisposable {
        public RequestLifetime() { }

        public TaskCompletionSource Disposed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Dispose() => this.Disposed.TrySetResult();
    }

    private sealed class ProbeStore : IOwnedIdempotencyStore {
        public FakeTimeProvider Clock { get; } = new();
        public bool GateAdmission { get; init; }
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Canceled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Proceed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ReleaseFinished { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public RequestLifetime? RequestScope { get; set; }
        public IdempotencyKey LastKey { get; private set; }
        public InMemoryIdempotencyStore Inner { get; }
        public bool FailAdmission { get; set; }
        public bool IgnoreCompletion { get; init; }
        public int Completions { get; private set; }
        public Action? AfterAcquired { get; init; }
        public Func<IdempotencyKey, CancellationToken, Task>? BeforeRelease { get; set; }
        public (IdempotencyKey, Guid)? Released { get; private set; }
        public (IdempotencyKey, Guid)? Replacement { get; set; }
        public Guid FirstOwner { get; private set; }
        public bool ReleaseSucceeded { get; private set; }

        public ProbeStore() => this.Inner = new(this.Clock);

        public async Task<(IdempotencyKey, Guid)> ReserveForFixtureAsync(IdempotencyKey key, CancellationToken cancellationToken) {
            this.Clock.Advance(Window + TimeSpan.FromTicks(1));
            Guid owner = Guid.NewGuid();
            Assert.Equal(IdempotencyReservationStatus.Acquired, await this.Inner.TryReserveAsync(key, owner, Window, cancellationToken));
            return (key, owner);
        }

        public async ValueTask<IdempotencyReservationStatus> TryReserveAsync(IdempotencyKey key, Guid owner, TimeSpan window, CancellationToken cancellationToken) {
            if(this.FailAdmission) throw new IOException("Fixture store unavailable.");
            this.LastKey = key;
            Assert.Equal(Window, window);
            if(this.GateAdmission) {
                using CancellationTokenRegistration notify = cancellationToken.Register(() => this.Canceled.TrySetResult());
                this.Entered.TrySetResult();
                await this.Proceed.Task;
            }
            IdempotencyReservationStatus outcome = await this.Inner.TryReserveAsync(key, owner, window,
                this.GateAdmission ? CancellationToken.None : cancellationToken);
            if(outcome == IdempotencyReservationStatus.Acquired) {
                this.FirstOwner = owner;
                this.AfterAcquired?.Invoke();
            }
            return outcome;
        }

        public ValueTask<bool> TryCompleteAsync(IdempotencyKey key, Guid owner, CancellationToken cancellationToken) {
            this.Completions++;
            return this.IgnoreCompletion ? ValueTask.FromResult(false) : this.Inner.TryCompleteAsync(key, owner, cancellationToken);
        }

        public async ValueTask<bool> TryReleaseAsync(IdempotencyKey key, Guid owner, CancellationToken cancellationToken) {
            try {
                this.Released = (key, owner);
                if(this.BeforeRelease is not null) await this.BeforeRelease(key, cancellationToken);
                this.ReleaseSucceeded = await this.Inner.TryReleaseAsync(key, owner, cancellationToken);
                return this.ReleaseSucceeded;
            }
            finally {
                this.ReleaseFinished.TrySetResult();
            }
        }

        public ValueTask<bool> ContainsAsync(IdempotencyKey key, CancellationToken cancellationToken = default) => throw new InvalidOperationException();
        public ValueTask MarkProcessedAsync(IdempotencyKey key, TimeSpan window, CancellationToken cancellationToken = default) => throw new InvalidOperationException();
        public ValueTask<bool> TryMarkProcessedAsync(IdempotencyKey key, TimeSpan window, CancellationToken cancellationToken = default) => throw new InvalidOperationException();
        public ValueTask RemoveAsync(IdempotencyKey key, CancellationToken cancellationToken = default) => throw new InvalidOperationException();
    }
}
