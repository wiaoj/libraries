using Wiaoj.Preconditions;

namespace Wiaoj.LoadBalancing.HealthChecks;

/// <summary>Checks a fixed origin-root readiness path on configured HTTP(S) backends.</summary>
/// <remarks>Only a 2xx response is ready. No redirects, cookies, proxy, or credentials are used.</remarks>
public sealed class HttpEndpointReadinessProbe : IDisposable {
    private readonly string _path;
    private readonly HttpClient _client;

    public HttpEndpointReadinessProbe(string path) {
        ValidatePath(path);
        _path = path;
        _client = new HttpClient(new SocketsHttpHandler {
            AllowAutoRedirect = false,
            UseCookies = false,
            UseProxy = false
        }) {
            Timeout = System.Threading.Timeout.InfiniteTimeSpan
        };
    }

    internal static void ValidatePath(string path) {
        Preca.ThrowIfNull(path, static () => new ArgumentNullException(nameof(path)));
        Preca.ThrowIf(path.Length == 0 || path[0] != '/' || path.StartsWith("//", StringComparison.Ordinal) ||
            path.AsSpan().IndexOfAny('\\', '?', '#') >= 0 || path.Any(char.IsControl),
            static () => new ArgumentException("Use one origin-relative absolute readiness path without a query or fragment.", nameof(path)));
    }

    public async ValueTask<bool> CheckAsync(Uri endpoint, CancellationToken cancellationToken) {
        Preca.ThrowIfNull(endpoint, static () => new ArgumentNullException(nameof(endpoint)));
        if(!endpoint.IsAbsoluteUri || (endpoint.Scheme != Uri.UriSchemeHttp && endpoint.Scheme != Uri.UriSchemeHttps) ||
            endpoint.Host.Length == 0 || endpoint.UserInfo.Length != 0 ||
            endpoint.Query.Length != 0 || endpoint.Fragment.Length != 0) {
            return false;
        }

        Uri target = new UriBuilder(endpoint) { Path = _path }.Uri;
        using HttpRequestMessage request = new(HttpMethod.Get, target);
        try {
            using HttpResponseMessage response = await _client.SendAsync(
                request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            return response.IsSuccessStatusCode;
        } catch(HttpRequestException) when(!cancellationToken.IsCancellationRequested) {
            return false;
        }
    }

    public void Dispose() => _client.Dispose();
}
