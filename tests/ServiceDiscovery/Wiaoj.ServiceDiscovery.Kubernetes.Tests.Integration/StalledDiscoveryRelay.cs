using System.Net;
using System.Net.Sockets;

namespace Wiaoj.ServiceDiscovery.Kubernetes.Tests;

/// <summary>Test-only TLS byte forwarder which can stall just the API side of a real discovery subscription.</summary>
internal sealed class StalledDiscoveryRelay : IAsyncDisposable {
    private const int MaxConnections = 16;
    private readonly TcpListener _listener;
    private readonly IPEndPoint _upstream;
    private readonly CancellationTokenSource _stop = new();
    private readonly CancellationTokenSource _forward = new();
    private readonly Task _serving;

    internal StalledDiscoveryRelay(IPEndPoint upstream) {
        if(!IPAddress.IsLoopback(upstream.Address))
            throw new ArgumentException("The disposable Kind control plane must be loopback.", nameof(upstream));

        _upstream = upstream;
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        Origin = new UriBuilder(Uri.UriSchemeHttps, "127.0.0.1", ((IPEndPoint)_listener.LocalEndpoint).Port).Uri;
        _serving = ServeAsync();
    }

    internal Uri Origin { get; }

    internal void Stall() => _forward.Cancel();

    private async Task ServeAsync() {
        List<Task> connections = new(MaxConnections);
        try {
            while(!_stop.IsCancellationRequested) {
                TcpClient? inbound = await _listener.AcceptTcpClientAsync(_stop.Token);
                try {
                    await ReapCompletedAsync(connections);
                    if(connections.Count == MaxConnections)
                        continue;

                    connections.Add(ForwardAsync(inbound));
                    inbound = null; // ForwardAsync now owns it.
                }
                finally {
                    inbound?.Dispose();
                }
            }
        }
        catch(OperationCanceledException) when (_stop.IsCancellationRequested) { }
        finally {
            await Task.WhenAll(connections);
        }
    }

    private static async Task ReapCompletedAsync(List<Task> connections) {
        for(int index = connections.Count - 1; index >= 0; index--) {
            Task connection = connections[index];
            if(!connection.IsCompleted)
                continue;

            connections.RemoveAt(index);
            await connection;
        }
    }

    private async Task ForwardAsync(TcpClient inbound) {
        using(inbound)
        using(TcpClient outbound = new(AddressFamily.InterNetwork))
        using(CancellationTokenSource connection = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token, _forward.Token)) {
            try {
                await outbound.ConnectAsync(_upstream.Address, _upstream.Port, connection.Token);
                NetworkStream client = inbound.GetStream();
                NetworkStream server = outbound.GetStream();
                Task outgoing = client.CopyToAsync(server, connection.Token);
                Task incoming = server.CopyToAsync(client, connection.Token);
                await Task.WhenAny(outgoing, incoming);
                await connection.CancelAsync();
                await Task.WhenAll(outgoing, incoming);
            }
            catch(OperationCanceledException) when (connection.IsCancellationRequested) { }
            catch(IOException) { }
            catch(SocketException) { }

            // Keep the consumer's socket open but forward no bytes, including for accepts
            // during the outage. That is a connection stall, not a synthesized HTTP error.
            if(_forward.IsCancellationRequested && !_stop.IsCancellationRequested) {
                try { await Task.Delay(Timeout.InfiniteTimeSpan, _stop.Token); }
                catch(OperationCanceledException) when (_stop.IsCancellationRequested) { }
            }
        }
    }

    public async ValueTask DisposeAsync() {
        await _stop.CancelAsync();
        try { await _serving; }
        finally {
            _listener.Stop();
            _forward.Dispose();
            _stop.Dispose();
        }
    }
}
