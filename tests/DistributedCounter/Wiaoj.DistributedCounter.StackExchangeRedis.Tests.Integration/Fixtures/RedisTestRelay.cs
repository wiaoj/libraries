using System.Net;
using System.Net.Sockets;

namespace Wiaoj.DistributedCounter.StackExchangeRedis.Tests.Integration.Fixtures;

// Only test-client connections traverse this relay. The observer and Redis server stay available.
internal sealed class RedisTestRelay : IAsyncDisposable {
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();
    private readonly object _gate = new();
    private readonly HashSet<TcpClient> _clients = [];
    private readonly List<Task> _bridges = [];
    private IPEndPoint _upstream;
    private readonly Task _accept;
    private volatile bool _suppressReplies;
    private bool _partitioned;

    public RedisTestRelay(IPEndPoint upstream) {
        if(!IPAddress.IsLoopback(upstream.Address)) throw new ArgumentException("A loopback Redis endpoint is required.", nameof(upstream));
        this._upstream = upstream;
        this._listener.Start();
        this._accept = this.AcceptAsync();
    }

    public int Port => ((IPEndPoint)this._listener.LocalEndpoint).Port;

    public void SuppressReplies() => this._suppressReplies = true;

    public void Partition() {
        lock(this._gate) {
            this._partitioned = true;
            foreach(TcpClient client in this._clients.ToArray()) client.Dispose();
        }
    }

    public void Restore() {
        lock(this._gate) Restore(this._upstream);
    }

    public void Restore(IPEndPoint upstream) {
        if(!IPAddress.IsLoopback(upstream.Address)) throw new ArgumentException("A loopback Redis endpoint is required.", nameof(upstream));
        lock(this._gate) {
            if(!this._partitioned && !this._upstream.Equals(upstream)) {
                throw new InvalidOperationException("Partition the relay before switching Redis endpoints.");
            }
            this._upstream = upstream;
            this._suppressReplies = false;
            this._partitioned = false;
        }
    }

    private async Task AcceptAsync() {
        try {
            while(!this._stop.IsCancellationRequested) {
                TcpClient client = await this._listener.AcceptTcpClientAsync(this._stop.Token);
                lock(this._gate) {
                    if(this._partitioned || this._stop.IsCancellationRequested) {
                        client.Dispose();
                        continue;
                    }
                    this._clients.Add(client);
                    this._bridges.Add(this.BridgeAsync(client, this._upstream));
                }
            }
        }
        catch(OperationCanceledException) when(this._stop.IsCancellationRequested) { }
    }

    private async Task BridgeAsync(TcpClient client, IPEndPoint endpoint) {
        using(client)
        using(TcpClient upstream = new(endpoint.AddressFamily))
        using(CancellationTokenSource bridge = CancellationTokenSource.CreateLinkedTokenSource(this._stop.Token)) {
            try {
                await upstream.ConnectAsync(endpoint, bridge.Token);
                NetworkStream localStream = client.GetStream();
                NetworkStream remoteStream = upstream.GetStream();
                Task outgoing = localStream.CopyToAsync(remoteStream, bridge.Token);
                Task incoming = this.CopyRepliesAsync(remoteStream, localStream, bridge.Token);
                await Task.WhenAny(outgoing, incoming);
                await bridge.CancelAsync();
                await Task.WhenAll(outgoing, incoming);
            }
            catch(Exception error) when(error is IOException or SocketException or ObjectDisposedException or OperationCanceledException or InvalidOperationException) { }
            finally {
                lock(this._gate) this._clients.Remove(client);
            }
        }
    }

    private async Task CopyRepliesAsync(Stream source, Stream destination, CancellationToken token) {
        byte[] buffer = new byte[8192];
        while(true) {
            int size = await source.ReadAsync(buffer, token);
            if(size == 0) return;
            if(!this._suppressReplies) await destination.WriteAsync(buffer.AsMemory(0, size), token);
        }
    }

    public async ValueTask DisposeAsync() {
        await this._stop.CancelAsync();
        this.Partition();
        await this._accept;
        this._listener.Stop();
        await Task.WhenAll(this._bridges);
        this._stop.Dispose();
    }
}
