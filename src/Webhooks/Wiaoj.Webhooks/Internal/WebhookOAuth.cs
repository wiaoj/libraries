using Microsoft.Extensions.DependencyInjection;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Wiaoj.Net;
using DnsResolver = Wiaoj.Net.DnsResolver;

namespace Wiaoj.Webhooks.Internal;

// Host contracts remain internal pending validation with a first receiver (#506).
// Endpoint IDs are host-global. A profile belongs to one tenant and one immutable
// issuer, origin and scope tuple. Never select credentials from a job payload.
internal sealed record OAuthBinding(WebhookEndpointId Endpoint, string Profile);
internal sealed record OAuthProfile(string Name, Uri Issuer, Uri Origin,
    Func<CancellationToken, ValueTask<ClientCredential>> Resolve,
    string? Scope = null, string? Audience = null, string? Resource = null);

internal sealed class ClientCredential(string id, string secret, long generation) {
    internal string Id => id;
    internal string Secret => secret;
    internal long Generation => generation;
}

internal sealed class BearerLease(string token, DateTimeOffset refreshAt, Action<BearerLease> invalidate, Func<BearerLease, Uri, bool> permits) : PreparedRequestAuthorization {
    internal DateTimeOffset RefreshAt => refreshAt;
    internal override bool IsAuthenticated => true;
    internal override bool Permits(Uri target) => permits(this, target);
    internal override void Attach(HttpRequestMessage request) {
        if(request.RequestUri is not { } target || !this.Permits(target)
            || request.Headers.Contains("Authorization") || request.Headers.Contains("Host"))
            throw new InvalidOperationException("Prepared request authorization no longer applies.");
        request.Headers.Authorization = new("Bearer", token);
    }

    internal override void Observe(HttpResponseMessage response) {
        if(response.StatusCode != HttpStatusCode.Unauthorized) return;
        foreach(AuthenticationHeaderValue challenge in response.Headers.WwwAuthenticate) {
            if(!challenge.Scheme.Equals("Bearer", StringComparison.OrdinalIgnoreCase)
                || challenge.Parameter is not string parameters) continue;

            // Do not match an error embedded in a quoted realm or description.
            foreach(string field in ChallengeFields(parameters)) {
                if(!NameValueHeaderValue.TryParse(field.Trim(), out var pair)) break;
                if(pair.Name.Equals("error", StringComparison.OrdinalIgnoreCase)
                    && pair.Value is "invalid_token" or "\"invalid_token\"") {
                    invalidate(this);
                    return;
                }
            }
        }
    }

    private static IEnumerable<string> ChallengeFields(string parameters) {
        int start = 0;
        bool quoted = false;
        for(int i = 0; i < parameters.Length; i++) {
            switch(parameters[i]) {
                case '\\' when quoted: i++; break;
                case '"': quoted = !quoted; break;
                case ',' when !quoted:
                    yield return parameters[start..i];
                    start = i + 1;
                    break;
            }
        }
        if(!quoted) yield return parameters[start..];
    }
}

internal sealed class WebhookOAuth : IWebhookAuthorizationPreparation {
    private static readonly TimeSpan IssuerTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan IssuerConnectTimeout = TimeSpan.FromSeconds(5);
    private const int MaxIssuerResponseBytes = 16 * 1024;
    private readonly Dictionary<WebhookEndpointId, string> _bindings;
    private readonly Dictionary<string, TokenSlot> _slots;

    public WebhookOAuth(IEnumerable<OAuthBinding> bindings, IEnumerable<OAuthProfile> profiles,
        IHttpClientFactory clients, TimeProvider clock) {
        this._bindings = bindings.ToDictionary(b => b.Endpoint, b => b.Profile);
        this._slots = profiles.ToDictionary(p => p.Name, p => new TokenSlot(p, clients, clock), StringComparer.Ordinal);
    }

    internal static void Register(IServiceCollection services) {
        if(services.Any(descriptor => descriptor.ServiceType == typeof(WebhookOAuth))) return;
        services.AddSingleton<WebhookOAuth>();
        services.AddSingleton<IWebhookAuthorizationPreparation>(sp => sp.GetRequiredService<WebhookOAuth>());
        services.AddHttpClient(nameof(WebhookOAuth), client => {
            client.Timeout = IssuerTimeout;
            client.MaxResponseContentBufferSize = MaxIssuerResponseBytes;
        }).RemoveAllLoggers().ConfigurePrimaryHttpMessageHandler(sp => {
            SocketsHttpHandler handler = new() {
                UseProxy = false, UseCookies = false, AllowAutoRedirect = false,
                ConnectTimeout = IssuerConnectTimeout
            };
            handler.UseOutboundNetworkPolicy(OutboundNetworkPolicy.PublicOnly,
                sp.GetService<DnsResolver>() ?? DnsResolver.System);
            return handler;
        });
    }

    internal static WebhookDeliveryResult Invalid(string message = "Invalid webhook authorization configuration.") =>
        WebhookDeliveryResult.Permanent(message, PermanentFailureReason.SecurityValidationFailed);

    private static bool HasConflict(IReadOnlyDictionary<string, string>? headers) =>
        headers?.Keys.Any(name => name.Equals("Authorization", StringComparison.OrdinalIgnoreCase)
            || name.Equals("Host", StringComparison.OrdinalIgnoreCase)) == true;

    public bool IsRequired(WebhookEndpointId endpoint) => this._bindings.ContainsKey(endpoint);

    public async Task<Preparation> PrepareAsync(WebhookDeliveryContext context, CancellationToken ct) {
        ct.ThrowIfCancellationRequested();
        if(!this._bindings.TryGetValue(context.Endpoint.Id, out string? name)) return Preparation.None;
        if(string.IsNullOrWhiteSpace(name) || !this._slots.TryGetValue(name, out TokenSlot? slot)
            || !slot.Permits(context.TargetUrl) || HasConflict(context.Endpoint.CustomHeaders)
            || HasConflict(context.GetHeaders())) return new(PreparedRequestAuthorization.None, Invalid());

        try {
            return await slot.AcquireAsync(ct).ConfigureAwait(false);
        }
        catch(Exception ex) when(ex is not (OutOfMemoryException or AccessViolationException)) {
            ct.ThrowIfCancellationRequested();
            return Preparation.Unavailable;
        }
    }

    // Fixed number of slots, one token and at most one active refresh per slot.
    private sealed class TokenSlot(OAuthProfile profile, IHttpClientFactory clients, TimeProvider clock) {
        private readonly Lock _gate = new();
        private long _generation = -1;
        private static readonly TimeSpan CredentialLookupTimeout = TimeSpan.FromSeconds(10);
        private const int MaxEarlyRefreshSeconds = 30;
        private const double EarlyRefreshFraction = 0.1;
        private static readonly TimeSpan CredentialRecheck = TimeSpan.FromSeconds(30);
        private DateTimeOffset _checkedUntil;
        private BearerLease? _cached;
        private Task<Preparation>? _flight;

        private static bool Secure(Uri uri) => uri is { IsAbsoluteUri: true, Scheme: "https", UserInfo: "", Fragment: "" };

        internal bool Permits(Uri target) => Secure(profile.Issuer) && Secure(profile.Origin)
            && profile.Origin.PathAndQuery == "/" && Secure(target)
            && profile.Origin.IdnHost == target.IdnHost && profile.Origin.Port == target.Port;

        internal async Task<Preparation> AcquireAsync(CancellationToken ct) {
            Task<Preparation> flight;
            lock(this._gate) {
                ct.ThrowIfCancellationRequested();
                if(this.IsFresh(out BearerLease? cached)) return new(cached!, null);
                if(this._flight is null or { IsCompleted: true }) this._flight = this.CheckAndRefreshAsync();
                flight = this._flight;
            }

            Preparation result = await flight.WaitAsync(ct).ConfigureAwait(false);
            lock(this._gate) {
                if(result.Failure is not null) return result;
                return this.IsFresh(out BearerLease? lease) && ReferenceEquals(lease, result.Lease)
                    ? result : Preparation.Unavailable;
            }
        }

        private bool IsFresh(out BearerLease? lease) {
            lease = this._cached;
            DateTimeOffset now = clock.GetUtcNow();
            return lease is not null && lease.RefreshAt > now && this._checkedUntil > now;
        }

        private async Task<Preparation> CheckAndRefreshAsync() {
            DateTimeOffset observedAt = clock.GetUtcNow();
            using CancellationTokenSource deadline = new();
            deadline.CancelAfter(CredentialLookupTimeout);
            ClientCredential credential;
            try {
                credential = await profile.Resolve(deadline.Token).AsTask().WaitAsync(deadline.Token).ConfigureAwait(false);
            }
            catch(Exception ex) when(ex is not (OutOfMemoryException or AccessViolationException)) {
                return Preparation.Unavailable;
            }
            if(credential is null || string.IsNullOrWhiteSpace(credential.Id)
                || string.IsNullOrWhiteSpace(credential.Secret) || credential.Generation < 0)
                return new(PreparedRequestAuthorization.None, Invalid("Invalid OAuth client credentials."));

            lock(this._gate) {
                if(credential.Generation < this._generation) return Preparation.Unavailable;
                if(credential.Generation > this._generation) {
                    this._generation = credential.Generation;
                    this._cached = null;
                }
                this._checkedUntil = observedAt + CredentialRecheck;
                if(this.IsFresh(out BearerLease? existing)) return new(existing!, null);
            }
            return await this.RefreshAsync(credential).ConfigureAwait(false);
        }

        private bool CanUse(BearerLease lease, Uri target) {
            lock(this._gate) return this.Permits(target) && this.IsFresh(out BearerLease? current) && ReferenceEquals(current, lease);
        }

        private void Invalidate(BearerLease lease) {
            lock(this._gate) {
                if(ReferenceEquals(this._cached, lease)) this._cached = null;
            }
        }

        private async Task<Preparation> RefreshAsync(ClientCredential credential) {
            try {
                using HttpClient client = clients.CreateClient(nameof(WebhookOAuth));
                using HttpRequestMessage request = new(HttpMethod.Post, profile.Issuer);
                Dictionary<string, string> form = new() { ["grant_type"] = "client_credentials" };
                if(profile.Scope is not null) form.Add("scope", profile.Scope);
                if(profile.Audience is not null) form.Add("audience", profile.Audience);
                if(profile.Resource is not null) form.Add("resource", profile.Resource);
                request.Content = new FormUrlEncodedContent(form);
                string basic = WebUtility.UrlEncode(credential.Id) + ":" + WebUtility.UrlEncode(credential.Secret);
                request.Headers.Authorization = new("Basic", Convert.ToBase64String(Encoding.ASCII.GetBytes(basic)));

                DateTimeOffset started = clock.GetUtcNow();
                using HttpResponseMessage response = await client.SendAsync(request, CancellationToken.None).ConfigureAwait(false);
                int status = (int)response.StatusCode;
                if(status is 408 or 429 or >= 500) return Preparation.Unavailable;
                if(status != 200) return new(PreparedRequestAuthorization.None, Invalid("OAuth issuer rejected the client or requested grant."));

                using JsonDocument doc = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false));
                JsonElement root = doc.RootElement;
                if(root.ValueKind != JsonValueKind.Object
                    || !root.TryGetProperty("token_type", out var type)
                    || !string.Equals(type.GetString(), "Bearer", StringComparison.OrdinalIgnoreCase)
                    || !root.TryGetProperty("access_token", out var access) || access.GetString() is not { Length: > 0 } token
                    || token.TrimEnd('=').Length == 0 || token.TrimEnd('=').Any(c => !char.IsAsciiLetterOrDigit(c) && !"-._~+/".Contains(c))
                    || !root.TryGetProperty("expires_in", out var seconds) || !seconds.TryGetInt32(out int ttl) || ttl <= 0)
                    return new(PreparedRequestAuthorization.None, Invalid("Invalid OAuth issuer response."));

                if(root.TryGetProperty("scope", out var granted) && profile.Scope is { } requested
                    && (granted.ValueKind != JsonValueKind.String || !requested.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                        .All(granted.GetString()!.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal).Contains))) {
                    return new(PreparedRequestAuthorization.None, Invalid("OAuth issuer omitted required scopes."));
                }

                DateTimeOffset refreshAt = started.AddSeconds(ttl - Math.Min(MaxEarlyRefreshSeconds, ttl * EarlyRefreshFraction));
                lock(this._gate) {
                    if(credential.Generation != this._generation || refreshAt <= clock.GetUtcNow()) return Preparation.Unavailable;
                    this._cached = new(token, refreshAt, this.Invalidate, this.CanUse);
                    return new(this._cached, null);
                }
            }
            catch(Exception ex) when(ex is JsonException or InvalidOperationException) {
                return new(PreparedRequestAuthorization.None, Invalid("Invalid OAuth issuer response."));
            }
            catch(Exception ex) when(ex is not (OutOfMemoryException or AccessViolationException)) {
                return Preparation.Unavailable;
            }
        }
    }
}
