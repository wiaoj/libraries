using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Wiaoj.Primitives;
using Wiaoj.Security;
using Wiaoj.Security.Testing;
using Wiaoj.Webhooks.AspNetCore;
using Wiaoj.Webhooks.Internal;
using Xunit;

namespace Wiaoj.Webhooks.Tests.Integration;

[Trait("Category", "Integration")]
public sealed class WebhookOAuthTests : IAsyncLifetime {
    private const string SigningSecret = "integration-signing-secret-not-real";
    private const string ClientSecret = "synthetic-client-value";
    private readonly FakeSecretProtector<WebhookSigningContext> _protector = new();
    private readonly FakeTimeProvider _clock = new(DateTimeOffset.UtcNow);
    private readonly SymmetricSecurityKey _key = new(RandomNumberGenerator.GetBytes(32));
    private readonly Capture _logs = new();
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly ConcurrentQueue<string> _audiences = new();
    private WebApplication _issuer = null!;
    private WebApplication _receiver = null!;
    private ServiceProvider _host = null!;
    private IWebhookDeliveryPipeline _pipeline = null!;
    private string _jwt = "";
    private int _calls, _handled, _issuerError, _receiverError;
    private long _version = 1;
    private int _vaultReads;
    private bool _vaultUnavailable;
    private string? _grantedScope;
    private string? _challenge;
    private TaskCompletionSource? _hold;
    private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public sealed record Ping(string Text) : IWebhookEvent;

    public async ValueTask InitializeAsync() {
        var issuer = WebApplication.CreateBuilder();
        issuer.WebHost.UseTestServer();
        this._issuer = issuer.Build();
        this._issuer.MapPost("/token", async (HttpRequest request) => {
            if(this._issuerError == -1) throw new TaskCanceledException(ClientSecret);
            var form = await request.ReadFormAsync(request.HttpContext.RequestAborted);
            string basic = Convert.ToBase64String(Encoding.ASCII.GetBytes("client:" + ClientSecret));
            if(request.Headers.Authorization != "Basic " + basic || form["grant_type"] != "client_credentials"
                || form["scope"] != "push") return Results.BadRequest();
            this._audiences.Enqueue(form["audience"].ToString());
            this._started.TrySetResult();
            if(this._hold is not null) await this._hold.Task;
            if(this._issuerError == 302) return Results.Redirect("https://other.invalid/leak");
            if(this._issuerError != 0) return Results.Text(ClientSecret, statusCode: this._issuerError);
            this._jwt = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor {
                SigningCredentials = new SigningCredentials(this._key, SecurityAlgorithms.HmacSha256),
                Issuer = "https://issuer.invalid", Audience = "hooks",
                Claims = new Dictionary<string, object> { ["scope"] = "push" }
            });
            return this._grantedScope is null
                ? Results.Json(new { access_token = this._jwt, token_type = "Bearer", expires_in = 100 })
                : Results.Json(new { access_token = this._jwt, token_type = "Bearer", expires_in = 100, scope = this._grantedScope });
        });
        await this._issuer.StartAsync(this._ct);

        var receiver = WebApplication.CreateBuilder();
        receiver.WebHost.UseTestServer();
        receiver.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(o => {
            o.TokenValidationParameters = new() {
                ValidIssuer = "https://issuer.invalid", ValidAudience = "hooks", IssuerSigningKey = this._key
            };
        });
        receiver.Services.AddAuthorizationBuilder().AddPolicy("sender", p => p.RequireClaim("scope", "push"));
        receiver.Services.AddSingleton<ISecretProtector<WebhookSigningContext>>(this._protector);
        receiver.Services.AddWiaojWebhooks(w => {
            w.UseInMemoryTransport();
            w.AddInboundReceiver(i => i.AddPolicy("signed", policy =>
                policy.WithEventFromHeader("X-Event").UseSecret(Secret.From(SigningSecret))));
        });
        this._receiver = receiver.Build();
        this._receiver.Use(async (context, next) => {
            Interlocked.Increment(ref this._calls);
            if(this._receiverError == 0) await next(context);
            else {
                context.Response.StatusCode = this._receiverError;
                if(this._challenge is not null) context.Response.Headers.WWWAuthenticate = this._challenge;
                if(this._receiverError == 302) context.Response.Headers.Location = "https://other.invalid/leak";
            }
        });
        this._receiver.MapWebhook("/hook").UsePolicy("signed")
            .On<Ping>("ping", (Ping _) => {
                Interlocked.Increment(ref this._handled);
                return Results.Ok(this._jwt); // even echoes must not enter the delivery result
            }).RequireAuthorization("sender");
        await this._receiver.StartAsync(this._ct);

        ServiceCollection services = new();
        services.AddLogging(b => b.SetMinimumLevel(LogLevel.Trace).AddProvider(this._logs));
        services.AddSingleton<ISecretProtector<WebhookSigningContext>>(this._protector);
        services.AddSingleton<TimeProvider>(this._clock);
        services.AddWiaojWebhooks(w => OAuthConsumer.Configure(w.UseInMemoryTransport(),
            new("https://issuer.invalid/token"), new("https://receiver.invalid"),
            cancellationToken => {
                cancellationToken.ThrowIfCancellationRequested();
                Interlocked.Increment(ref this._vaultReads);
                if(this._vaultUnavailable) throw new InvalidOperationException(ClientSecret);
                return ValueTask.FromResult(new WebhookOAuthClientCredential("client", ClientSecret, this._version));
            }));
        // Synthetic transports only; the profile, endpoint bindings and provider use the normal builder.
        services.AddHttpClient(nameof(WebhookOAuth)).ConfigurePrimaryHttpMessageHandler(() => this._issuer.GetTestServer().CreateHandler());
        services.AddHttpClient<HttpWebhookSender>().ConfigurePrimaryHttpMessageHandler(() => this._receiver.GetTestServer().CreateHandler());
        this._host = services.BuildServiceProvider();
        this._pipeline = this._host.GetRequiredService<IWebhookDeliveryPipeline>();
    }

    public async ValueTask DisposeAsync() {
        this._hold?.TrySetResult();
        await this._host.DisposeAsync();
        await this._receiver.DisposeAsync();
        await this._issuer.DisposeAsync();
    }

    private WebhookDeliveryContext Context(string id = "a", string target = "https://receiver.invalid/hook") {
        WebhookEndpointId endpoint = new(id);
        var ping = new Ping(Guid.NewGuid().ToString());
        WebhookDeliveryContext context = new() {
            JobId = WebhookJobId.New(), PartitionKey = WebhookPartitionKey.From(endpoint),
            Endpoint = new(endpoint, new Uri(target), this._protector.Protect(SigningSecret)),
            Event = ping, EventType = "ping", AttemptHistory = [],
            SerializedPayload = JsonSerializer.Serialize(ping)
        };
        context.SetHeader("X-Event", "ping");
        return context;
    }

    [Fact]
    public async Task Authorization_and_signature_are_both_required_and_secrets_do_not_escape() {
        var context = this.Context();
        var job = new WebhookDeliveryJob(context.JobId, context.Endpoint.Id, context.PartitionKey, context.EventType, context.Event);
        var success = await this._pipeline.RunAsync(context, this._ct);
        Assert.True(success.IsSuccess, success.Result.ToString());
        Assert.Equal(1, this._handled);
        string observed = JsonSerializer.Serialize(job) + string.Join("|", this._logs.Messages)
            + JsonSerializer.Serialize(context.DeepClone().Items) + success.Result.ToString();
        Assert.DoesNotContain(this._jwt, observed);
        Assert.DoesNotContain(ClientSecret, observed);
        Assert.DoesNotContain(Convert.ToBase64String(Encoding.ASCII.GetBytes("client:" + ClientSecret)), observed);
        Assert.False((await this._pipeline.RunAsync(this.Context("unsigned-token"), this._ct)).IsSuccess);
        using var client = this._receiver.GetTestClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", this._jwt);
        client.DefaultRequestHeaders.Add("X-Event", "ping");
        using var unsigned = await client.PostAsync("/hook", new StringContent("{}", Encoding.UTF8, "application/json"), this._ct);
        Assert.Equal(HttpStatusCode.Unauthorized, unsigned.StatusCode);
        Assert.Equal(1, this._handled);
    }

    [Fact]
    public async Task Refresh_is_shared_but_cancellation_expiry_rotation_and_tenant_are_isolated() {
        this._hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(this._ct);
        var first = this._pipeline.RunAsync(this.Context(), cancel.Token);
        await this._started.Task.WaitAsync(TimeSpan.FromSeconds(5), this._ct);
        var others = Enumerable.Range(0, 8).Select(_ => this._pipeline.RunAsync(this.Context(), this._ct)).ToArray();
        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        this._hold.SetResult();
        Assert.All(await Task.WhenAll(others), a => Assert.True(a.IsSuccess));
        Assert.Single(this._audiences);
        Assert.Equal(1, this._vaultReads);
        this._clock.Advance(TimeSpan.FromSeconds(91));
        await this._pipeline.RunAsync(this.Context(), this._ct);
        this._version++;
        this._clock.Advance(TimeSpan.FromSeconds(31));
        await this._pipeline.RunAsync(this.Context(), this._ct);
        await this._pipeline.RunAsync(this.Context("b"), this._ct);
        Assert.Equal(["a", "a", "a", "b"], this._audiences.ToArray());
    }

    [Theory]
    [InlineData(400, false)]
    [InlineData(401, false)]
    [InlineData(302, false)]
    [InlineData(-1, true)]
    [InlineData(408, true)]
    [InlineData(429, true)]
    [InlineData(503, true)]
    public async Task Issuer_failure_is_not_a_receiver_attempt(int status, bool retryable) {
        this._issuerError = status;
        var original = this.Context();
        var result = (await this._pipeline.RunAsync(original.DeepClone(), this._ct)).Result;
        if(retryable) Assert.Equal(TransientFailureReason.AuthorizationUnavailable,
            Assert.IsType<WebhookDeliveryResult.TransientFailure>(result).Reason);
        else Assert.Equal(PermanentFailureReason.SecurityValidationFailed,
            Assert.IsType<WebhookDeliveryResult.PermanentFailure>(result).Reason);
        Assert.DoesNotContain(ClientSecret, result.ToString());
        Assert.Equal(0, this._calls);
        this._issuerError = 0;
        Assert.True((await this._pipeline.RunAsync(original, this._ct)).IsSuccess);
        Assert.Equal(1, this._calls);
    }

    [Theory]
    [InlineData(401, "Bearer error=\"invalid_token\"", 2)]
    [InlineData(401, "Bearer realm=\"example, realm\", error=\"invalid_token\"", 2)]
    [InlineData(401, "Bearer realm=\"example, error=invalid_token, test\"", 1)]
    [InlineData(401, "Bearer realm=\"test\"", 1)]
    [InlineData(403, "Bearer error=\"invalid_token\"", 1)]
    [InlineData(302, null, 1)]
    public async Task Challenge_is_not_a_replay(int status, string? challenge, int acquisitions) {
        this._receiverError = status;
        this._challenge = challenge;
        Assert.False((await this._pipeline.RunAsync(this.Context(), this._ct)).IsSuccess);
        Assert.Equal(1, this._calls);
        this._receiverError = 0;
        Assert.True((await this._pipeline.RunAsync(this.Context(), this._ct)).IsSuccess);
        Assert.Equal(acquisitions, this._audiences.Count);
    }

    [Fact]
    public async Task Configuration_errors_never_contact_either_server() {
        var conflicting = this.Context();
        conflicting.SetHeader("AUTHORIZATION", "Basic synthetic");
        foreach(var context in new[] { conflicting, this.Context("missing"), this.Context(target: "https://receiver.invalid:444/hook"),
            this.Context(target: "http://receiver.invalid/hook") }) {
            Assert.False((await this._pipeline.RunAsync(context, this._ct)).IsSuccess);
        }
        Assert.Empty(this._audiences);
        Assert.Equal(0, this._calls);
    }

    [Fact]
    public async Task Cached_token_survives_only_the_credential_recheck_window() {
        Assert.True((await this._pipeline.RunAsync(this.Context(), this._ct)).IsSuccess);
        this._vaultUnavailable = true;
        Assert.True((await this._pipeline.RunAsync(this.Context(), this._ct)).IsSuccess);
        Assert.Equal(1, this._vaultReads);
        this._clock.Advance(TimeSpan.FromSeconds(31));
        var failure = (await this._pipeline.RunAsync(this.Context(), this._ct)).Result;
        Assert.IsType<WebhookDeliveryResult.TransientFailure>(failure);
        Assert.DoesNotContain(ClientSecret, failure.ToString());
        Assert.Equal(2, this._calls);
        this._vaultUnavailable = false;
        Assert.True((await this._pipeline.RunAsync(this.Context(), this._ct)).IsSuccess);
        Assert.Single(this._audiences);
    }

    [Fact]
    public async Task Reduced_scope_is_neither_sent_nor_cached() {
        this._grantedScope = "other";
        Assert.False((await this._pipeline.RunAsync(this.Context(), this._ct)).IsSuccess);
        Assert.Equal(0, this._calls);
        this._grantedScope = "other push";
        Assert.True((await this._pipeline.RunAsync(this.Context(), this._ct)).IsSuccess);
        Assert.Equal(2, this._audiences.Count);
    }

    [Fact]
    public async Task Late_invalid_token_does_not_evict_replacement() {
        var provider = this._host.GetRequiredService<WebhookOAuth>();
        var previous = await provider.PrepareAsync(this.Context(), this._ct);
        this._version++;
        this._clock.Advance(TimeSpan.FromSeconds(31));
        var current = await provider.PrepareAsync(this.Context(), this._ct);
        using HttpResponseMessage stale = new(HttpStatusCode.Unauthorized);
        stale.Headers.WwwAuthenticate.ParseAdd("Bearer error=\"invalid_token\"");
        Assert.NotNull(previous.Lease);
        previous.Lease.Observe(stale);
        Assert.NotNull(current.Lease);
        Assert.Same(current.Lease, (await provider.PrepareAsync(this.Context(), this._ct)).Lease);
        Assert.Equal(2, this._audiences.Count);
    }

    [Fact]
    public async Task Production_handlers_disable_redirects_on_both_clients() {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddWiaojWebhooks().UseOAuthClientCredentials(_ => { });
        await using var host = services.BuildServiceProvider();
        var factory = host.GetRequiredService<IHttpMessageHandlerFactory>();
        foreach(string name in new[] { nameof(WebhookOAuth), nameof(HttpWebhookSender) }) {
            using HttpMessageHandler root = factory.CreateHandler(name);
            HttpMessageHandler handler = root;
            while(handler is DelegatingHandler wrapper) handler = wrapper.InnerHandler!;
            Assert.False(Assert.IsType<SocketsHttpHandler>(handler).AllowAutoRedirect);
        }
    }

    [Fact]
    public async Task Default_builder_does_not_register_the_OAuth_provider() {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddWiaojWebhooks();
        await using var host = services.BuildServiceProvider();
        Assert.Null(host.GetService<WebhookOAuth>());
        Assert.NotNull(host.GetRequiredService<IWebhookDeliveryPipeline>());
    }

    [Fact]
    public async Task Same_pipeline_supports_legacy_custom_transport_but_never_sends_a_bound_endpoint_unauthenticated() {
        var transport = new LegacyTransport();
        var pipeline = new WebhookPipelineRunner([], transport, this._clock,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<WebhookPipelineRunner>.Instance,
            this._host.GetRequiredService<IWebhookAuthorizationPreparation>());
        Assert.True((await pipeline.RunAsync(this.Context("unbound"), this._ct)).IsSuccess);
        Assert.False((await pipeline.RunAsync(this.Context(), this._ct)).IsSuccess);
        Assert.Equal(1, transport.Calls);
        Assert.Equal(0, this._vaultReads);
        Assert.Empty(this._audiences);
    }

    [Fact]
    public async Task Direct_http_deliverer_rejects_bound_endpoints_without_accessing_the_issuer() {
        var transport = this._host.GetRequiredService<IWebhookDeliverer>();
        var refused = await transport.DeliverAsync(this.Context(), this._ct);
        Assert.Equal(PermanentFailureReason.SecurityValidationFailed,
            Assert.IsType<WebhookDeliveryResult.PermanentFailure>(refused).Reason);
        Assert.Equal(0, this._vaultReads);
        Assert.Empty(this._audiences);
        Assert.Equal(0, this._calls);

        // The legacy direct call still POSTs unbound endpoints; this receiver
        // expects a bearer and signature, so it rejects the request itself.
        var unbound = await transport.DeliverAsync(this.Context("unbound"), this._ct);
        var rejection = Assert.IsType<WebhookDeliveryResult.PermanentFailure>(unbound);
        Assert.Equal(PermanentFailureReason.DestinationRejected, rejection.Reason);
        Assert.Equal(401, rejection.StatusCode);
        Assert.Empty(this._audiences);
    }

    [Fact]
    public async Task Prepared_credential_cannot_be_attached_to_the_wrong_request_or_reused_after_expiry() {
        var provider = this._host.GetRequiredService<IWebhookAuthorizationPreparation>();
        var prepared = await provider.PrepareAsync(this.Context(), this._ct);
        Assert.Null(prepared.Failure);
        using var wrong = new HttpRequestMessage(HttpMethod.Post, "https://other.invalid/hook");
        Assert.Throws<InvalidOperationException>(() => prepared.Lease.Attach(wrong));
        Assert.Null(wrong.Headers.Authorization);

        this._clock.Advance(TimeSpan.FromSeconds(110));
        using var expired = new HttpRequestMessage(HttpMethod.Post, "https://receiver.invalid/hook");
        Assert.Throws<InvalidOperationException>(() => prepared.Lease.Attach(expired));
        Assert.Null(expired.Headers.Authorization);
    }

    private sealed class LegacyTransport : IWebhookDeliverer {
        public int Calls { get; private set; }
        public Task<WebhookDeliveryResult> DeliverAsync(WebhookDeliveryContext context, CancellationToken cancellationToken = default) {
            this.Calls++;
            return Task.FromResult(WebhookDeliveryResult.Success());
        }
    }

    [Theory]
    [InlineData("http://issuer.invalid/token", "https://receiver.invalid", "tokenEndpoint")]
    [InlineData("https://issuer.invalid/token#fragment", "https://receiver.invalid", "tokenEndpoint")]
    [InlineData("https://issuer.invalid/token", "https://receiver.invalid/hook", "receiverOrigin")]
    [InlineData("https://issuer.invalid/token", "https://receiver.invalid/?q=x", "receiverOrigin")]
    [InlineData("https://issuer.invalid/token", "https://user@receiver.invalid", "receiverOrigin")]
    public void Consumer_rejects_invalid_profile_uris_at_registration(string issuer, string receiver, string parameter) {
        var services = new ServiceCollection();
        var builder = services.AddWiaojWebhooks();
        Assert.Throws<ArgumentException>(parameter, () =>
            OAuthConsumer.Configure(builder, new(issuer), new(receiver), _ => throw new InvalidOperationException()));
    }

    private sealed class Capture : ILoggerProvider, ILogger {
        internal ConcurrentQueue<string> Messages { get; } = new();
        public ILogger CreateLogger(string categoryName) => this;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? error, Func<TState, Exception?, string> format) =>
            this.Messages.Enqueue(format(state, error));
        public void Dispose() { }
    }
}
