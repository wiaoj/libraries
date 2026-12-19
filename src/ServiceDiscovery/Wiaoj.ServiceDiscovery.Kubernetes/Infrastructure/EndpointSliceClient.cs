using System;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Wiaoj.ServiceDiscovery.Kubernetes;

internal sealed class EndpointSliceClient : IDisposable {
    private const int MaxTokenBytes = 16 * 1024;
    private const int MaxCaBytes = 256 * 1024;
    private const int MaxCaCertificates = 64;
    private readonly HttpClient _http;
    private readonly X509Certificate2Collection _roots = [];

    private EndpointSliceClient(KubernetesEndpointSliceOptions options, string? pem) {
        _options = options;
        HttpClientHandler? handler = null;
        try {
            if (pem is not null)
                ImportRoots(pem);
            handler = new() {
                AllowAutoRedirect = false,
                UseCookies = false,
                UseProxy = false,
                MaxResponseHeadersLength = 32
            };
            if (_roots.Count != 0)
                handler.ServerCertificateCustomValidationCallback = ValidateCertificate;
            _http = new HttpClient(handler) {
                BaseAddress = options.ApiServer, Timeout = Timeout.InfiniteTimeSpan
            };
        }
        catch {
            handler?.Dispose();
            DisposeRoots();
            throw;
        }
    }

    private void ImportRoots(string pem) {
        ReadOnlySpan<char> remaining = pem.AsSpan();
        try {
            while (PemEncoding.TryFind(remaining, out PemFields field)) {
                var (offset, count) = field.Location.GetOffsetAndLength(remaining.Length);
                if (!IsPemWhitespace(remaining[..offset]) || !remaining[field.Label].SequenceEqual("CERTIFICATE"))
                    throw new InvalidDataException("The Kubernetes CA file must contain only complete CERTIFICATE PEM blocks.");
                if (_roots.Count >= MaxCaCertificates)
                    throw new InvalidDataException("The Kubernetes CA file exceeds its certificate count limit.");
                _roots.Add(X509Certificate2.CreateFromPem(remaining.Slice(offset, count)));
                remaining = remaining[(offset + count)..];
            }
            if (_roots.Count == 0 || !IsPemWhitespace(remaining))
                throw new InvalidDataException("The Kubernetes CA file must contain only complete CERTIFICATE PEM blocks.");
        }
        catch (CryptographicException ex) {
            throw new InvalidDataException("The Kubernetes CA file contains an invalid public certificate.", ex);
        }
    }

    private static bool IsPemWhitespace(ReadOnlySpan<char> text) => !text.ContainsAnyExcept(" \t\r\n".AsSpan());

    private readonly KubernetesEndpointSliceOptions _options;

    internal static async Task<EndpointSliceClient> OpenAsync(KubernetesEndpointSliceOptions options, CancellationToken ct) =>
        new(options, options.CertificateAuthorityFile is { } caPath
            ? Encoding.UTF8.GetString(await ReadFileAsync(caPath, MaxCaBytes, ct).ConfigureAwait(false))
            : null);

    internal async Task<HttpResponseMessage> GetAsync(string path, CancellationToken ct) {
        using HttpRequestMessage request = new(HttpMethod.Get, path);
        byte[] token = await ReadFileAsync(_options.TokenFile, MaxTokenBytes, ct).ConfigureAwait(false);
        string credential = Encoding.ASCII.GetString(token);
        if (credential.EndsWith("\r\n", StringComparison.Ordinal))
            credential = credential[..^2];
        else if (credential.EndsWith('\n'))
            credential = credential[..^1];
        if (credential.Length == 0 || credential.AsSpan().ContainsAnyExcept("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-._~+/=".AsSpan()))
            throw new InvalidDataException("The Kubernetes bearer token has invalid syntax.");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", credential);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        return await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
    }

    private bool ValidateCertificate(HttpRequestMessage request, X509Certificate2? certificate,
        X509Chain? suppliedChain, SslPolicyErrors errors) {
        if (certificate is null || (errors & ~SslPolicyErrors.RemoteCertificateChainErrors) != SslPolicyErrors.None)
            return false;
        using X509Chain chain = new();
        chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        chain.ChainPolicy.CustomTrustStore.AddRange(_roots);
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        chain.ChainPolicy.DisableCertificateDownloads = true;
        chain.ChainPolicy.ApplicationPolicy.Add(new System.Security.Cryptography.Oid("1.3.6.1.5.5.7.3.1"));
        if (suppliedChain is not null)
            foreach (X509ChainElement extra in suppliedChain.ChainElements)
                chain.ChainPolicy.ExtraStore.Add(extra.Certificate);
        return chain.Build(certificate);
    }

    private static async Task<byte[]> ReadFileAsync(string path, int limit, CancellationToken ct) {
        await using FileStream file = new(path, FileMode.Open, FileAccess.Read,
            FileShare.Read | FileShare.Delete, bufferSize: 4096, FileOptions.Asynchronous);
        byte[] buffer = new byte[limit + 1];
        int n = await file.ReadAtLeastAsync(buffer, buffer.Length, false, ct).ConfigureAwait(false);
        if (n == 0 || n > limit)
            throw new InvalidDataException("A Kubernetes credential file is empty or exceeds its size limit.");
        return buffer.AsSpan(0, n).ToArray();
    }

    public void Dispose() {
        _http.Dispose();
        DisposeRoots();
    }

    private void DisposeRoots() {
        foreach (X509Certificate2 root in _roots)
            root.Dispose();
    }
}
