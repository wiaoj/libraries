using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Wiaoj.ServiceDiscovery.Kubernetes;

namespace Wiaoj.ServiceDiscovery.Kubernetes.Tests;

public sealed class EndpointSliceTlsTests {
    [Fact]
    public async Task TrustedLoopbackTlsRereadsRotatedTokenAndRejectsOversizeOrWhitespace() {
        using TlsFixture server = new(correctHost: true);
        using var timeout = NewTimeout();
        var ct = timeout.Token;
        await File.WriteAllTextAsync(server.TokenFile, "first.test.token\r\n", ct);
        using var client = await EndpointSliceClient.OpenAsync(server.Options, ct);

        Task<string?> first = server.ReceiveAsync(ct);
        Task<HttpResponseMessage> firstResponse = client.GetAsync("/apis/discovery.k8s.io/v1/namespaces/discovery/endpointslices", ct);
        await Task.WhenAll(first, firstResponse);
        using (var response = await firstResponse)
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Authorization: Bearer first.test.token", await first);

        string replacement = server.TokenFile + ".new";
        await File.WriteAllTextAsync(replacement, "rotated.test.token\n", ct);
        File.Move(replacement, server.TokenFile, overwrite: true);
        Task<string?> second = server.ReceiveAsync(ct);
        Task<HttpResponseMessage> secondResponse = client.GetAsync("/apis/discovery.k8s.io/v1/namespaces/discovery/endpointslices", ct);
        await Task.WhenAll(second, secondResponse);
        using (var response = await secondResponse)
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Authorization: Bearer rotated.test.token", await second);

        await File.WriteAllTextAsync(server.TokenFile, new string('x', 16 * 1024 + 1), ct);
        await Assert.ThrowsAsync<InvalidDataException>(() => client.GetAsync("/apis/discovery.k8s.io/v1/namespaces/discovery/endpointslices", ct));
        await File.WriteAllTextAsync(server.TokenFile, " rotated.test.token ", ct);
        await Assert.ThrowsAsync<InvalidDataException>(() => client.GetAsync("/apis/discovery.k8s.io/v1/namespaces/discovery/endpointslices", ct));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task IncorrectNameOrCaCannotReceiveBearer(bool wrongName) {
        using TlsFixture server = new(correctHost: !wrongName);
        using var timeout = NewTimeout();
        var ct = timeout.Token;
        await File.WriteAllTextAsync(server.TokenFile, "test.token", ct);
        if (!wrongName) {
            using var otherCa = TlsFixture.CreateRoot();
            await File.WriteAllTextAsync(server.CaFile, otherCa.ExportCertificatePem(), ct);
        }
        using var client = await EndpointSliceClient.OpenAsync(server.Options, ct);
        Task<string?> seen = server.ReceiveAsync(ct, expectPeerRejection: true);
        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync("/apis/discovery.k8s.io/v1/namespaces/discovery/endpointslices", ct));
        Assert.Null(await seen);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CaBundleLimitsFailBeforeARequestIsOpened(bool oversizedBytes) {
        using TlsFixture server = new(correctHost: true);
        using var timeout = NewTimeout();
        var ct = timeout.Token;
        string authoritativePem = await File.ReadAllTextAsync(server.CaFile, ct);
        string overLimit = oversizedBytes ? new string(' ', 256 * 1024 + 1) :
            string.Concat(Enumerable.Repeat(authoritativePem + "\n", 65));
        await File.WriteAllTextAsync(server.CaFile, overLimit, ct);
        await Assert.ThrowsAsync<InvalidDataException>(() => EndpointSliceClient.OpenAsync(server.Options, ct));
    }

    [Fact]
    public async Task RejectsPartialPemRatherThanKeepingAnEarlierCertificateThenRecovers() {
        using TlsFixture server = new(correctHost: true);
        using var timeout = NewTimeout();
        var ct = timeout.Token;
        string authoritativePem = await File.ReadAllTextAsync(server.CaFile, ct);
        await File.AppendAllTextAsync(server.CaFile, "\n-----BEGIN CERTIFICATE-----\nTQ==\n", ct);
        await File.WriteAllTextAsync(server.TokenFile, "test.token", ct);
        var source = new KubernetesEndpointSliceSource(server.Options);
        await using var snapshots = source.WatchAsync(ct).GetAsyncEnumerator();
        Assert.True(await snapshots.MoveNextAsync());
        Assert.True(snapshots.Current.IsWithdrawn);

        await File.WriteAllTextAsync(server.CaFile, authoritativePem, ct);
        Task<string?> seen = server.ReceiveAsync(ct);
        Assert.True(await ReadObservationAsync(snapshots, seen));
        Assert.False(snapshots.Current.IsWithdrawn);
        Assert.Empty(snapshots.Current.Endpoints);
        Assert.Equal("Authorization: Bearer test.token", await seen);
    }

    [Fact]
    public async Task ActiveBookmarksCannotKeepTrustHandlerPastTheRotationWindow() {
        using TlsFixture server = new(correctHost: true);
        using var timeout = NewTimeout();
        var ct = timeout.Token;
        await File.WriteAllTextAsync(server.TokenFile, "test.token", ct);
        MutableClock clock = new();
        var source = new KubernetesEndpointSliceSource(server.Options, clock);
        await using var snapshots = source.WatchAsync(ct).GetAsyncEnumerator();
        Task<string?> request = server.ReceiveAsync(ct);
        Assert.True(await ReadObservationAsync(snapshots, request));
        Assert.False(snapshots.Current.IsWithdrawn);
        Assert.NotNull(await request);

        for (int i = 0; i < 6; i++) {
            string frame = System.Text.Json.JsonSerializer.Serialize(new {
                type = "BOOKMARK", @object = new { metadata = new { resourceVersion = $"watch-{i}" } }
            }) + "\n";
            request = server.ReceiveAsync(ct, frame, () => clock.Advance(TimeSpan.FromSeconds(20)));
            Assert.True(await ReadObservationAsync(snapshots, request));
            Assert.Equal($"watch-{i}", snapshots.Current.Revision);
            Assert.NotNull(await request);
            if (i < 5) {
                // A complete LIST renews remaining authority because the WATCH began 20s ago.
                request = server.ReceiveAsync(ct);
                Assert.True(await ReadObservationAsync(snapshots, request));
                Assert.Equal("fixture", snapshots.Current.Revision);
                Assert.NotNull(await request);
            }
        }

        await File.WriteAllTextAsync(server.CaFile, "not a PEM bundle", ct);
        Assert.True(await snapshots.MoveNextAsync());
        Assert.True(snapshots.Current.IsWithdrawn);
    }

    private static async Task<bool> ReadObservationAsync(IAsyncEnumerator<EndpointSnapshot> snapshots, Task<string?> server) {
        Task<bool> observation = snapshots.MoveNextAsync().AsTask();
        await Task.WhenAll(server, observation);
        return await observation;
    }

    private sealed class MutableClock : TimeProvider {
        private long _ticks;
        internal void Advance(TimeSpan duration) => Interlocked.Add(ref _ticks, duration.Ticks);
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => Interlocked.Read(ref _ticks);
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch + TimeSpan.FromTicks(GetTimestamp());
    }

    private static CancellationTokenSource NewTimeout() {
        var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(25));
        return timeout;
    }

    private sealed class TlsFixture : IDisposable {
        private readonly DirectoryInfo _files = Directory.CreateTempSubdirectory("wiaoj-eps-tls-");
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly X509Certificate2 _root;
        private readonly X509Certificate2 _leaf;

        internal TlsFixture(bool correctHost) {
            _root = CreateRoot();
            using RSA key = RSA.Create(2048);
            CertificateRequest request = new("CN=endpoint-slice-fixture", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            SubjectAlternativeNameBuilder names = new();
            names.AddIpAddress(correctHost ? IPAddress.Loopback : IPAddress.Parse("127.0.0.2"));
            request.CertificateExtensions.Add(names.Build());
            request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
            request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") }, true));
            var now = DateTimeOffset.UtcNow;
            using var publicLeaf = request.Create(_root, now.AddMinutes(-1), now.AddMinutes(30), [0x01, 0x01]);
            _leaf = CreateServerCertificate(publicLeaf, key);
            File.WriteAllText(CaFile, _root.ExportCertificatePem());
            _listener.Start();
            var endpoint = (IPEndPoint)_listener.LocalEndpoint;
            Options = new() {
                ApiServer = new Uri($"https://127.0.0.1:{endpoint.Port}"),
                Namespace = "discovery", ServiceName = "preview", PortName = "http",
                CertificateAuthorityFile = CaFile, TokenFile = TokenFile
            };
        }

        internal KubernetesEndpointSliceOptions Options { get; }
        internal string CaFile => Path.Combine(_files.FullName, "ca.pem");
        internal string TokenFile => Path.Combine(_files.FullName, "token");

        private static X509Certificate2 CreateServerCertificate(X509Certificate2 certificate, RSA key) {
            var withKey = certificate.CopyWithPrivateKey(key);
            if (!OperatingSystem.IsWindows())
                return withKey;

            // Windows Schannel needs an OS-backed private key, not the ephemeral
            // key from CopyWithPrivateKey. Import into the current user's key
            // storage without PersistKeySet so disposal cleans up the test key.
            // https://github.com/dotnet/runtime/issues/103101
            using (withKey) {
                byte[] pkcs12 = withKey.Export(X509ContentType.Pkcs12);
                try {
                    return X509CertificateLoader.LoadPkcs12(pkcs12, (string?)null, X509KeyStorageFlags.UserKeySet);
                }
                finally {
                    CryptographicOperations.ZeroMemory(pkcs12);
                }
            }
        }

        internal static X509Certificate2 CreateRoot() {
            using RSA key = RSA.Create(2048);
            CertificateRequest request = new("CN=endpoint-slice-test-ca", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
            request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign, true));
            var now = DateTimeOffset.UtcNow;
            return request.CreateSelfSigned(now.AddMinutes(-2), now.AddHours(1));
        }

        internal async Task<string?> ReceiveAsync(CancellationToken ct, string? responseBody = null,
            Action? beforeReply = null, bool expectPeerRejection = false) {
            using var connection = await _listener.AcceptTcpClientAsync(ct);
            await using var tls = new SslStream(connection.GetStream());
            string? authorization = null;
            try {
                await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = _leaf }, ct);
                using StreamReader reader = new(tls, Encoding.ASCII, leaveOpen: true);
                while (await reader.ReadLineAsync(ct) is { Length: > 0 } line)
                    if (line.StartsWith("Authorization:", StringComparison.OrdinalIgnoreCase))
                        authorization = line;
                if (authorization is not null) {
                    beforeReply?.Invoke();
                    string body = responseBody ?? "{\"metadata\":{\"resourceVersion\":\"fixture\"},\"items\":[]}";
                    byte[] reply = Encoding.ASCII.GetBytes(
                        $"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n{body}");
                    await tls.WriteAsync(reply, ct);
                    await tls.FlushAsync(ct);
                }
            }
            catch (Exception ex) when (expectPeerRejection && (ex is AuthenticationException or IOException)) {
                // TLS alert/EOF is expected when the client rejects the certificate.
                // Return any credential that did cross TLS, so the rejection test detects a leak.
            }
            return authorization;
        }

        public void Dispose() {
            _listener.Stop();
            _leaf.Dispose();
            _root.Dispose();
            _files.Delete(recursive: true);
        }
    }
}
