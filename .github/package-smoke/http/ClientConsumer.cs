using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Wiaoj.Pagination.Client;
using Wiaoj.Querying;

using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
CancellationToken ct = timeout.Token;
using var listener = new TcpListener(IPAddress.Loopback, 0);
listener.Start();
int port = ((IPEndPoint)listener.LocalEndpoint).Port;
Task server = ServeAsync(listener, ct);

using var handler = new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false };
using var client = new HttpClient(handler) { BaseAddress = new Uri($"http://127.0.0.1:{port}") };
QueryRequest query = QueryRequest.CreateBuilder().Search("a+b & c").Build();
var received = new List<int>();
try {
    await foreach(int[] page in client.PagesAsync(new Uri("/items" + query.ToQueryString(), UriKind.Relative),
        ClientJsonContext.Default.Int32Array, cancellationToken: ct)) {
        received.AddRange(page);
    }

    await server;
    if(!received.SequenceEqual([1, 2, 3])) {
        throw new InvalidOperationException($"Expected 3 ordered pages, got: {string.Join(", ", received)}.");
    }
}
finally {
    await timeout.CancelAsync();
    try {
        await server;
    }
    catch(OperationCanceledException) when(ct.IsCancellationRequested) {
        // Stop the loopback fixture if the consumer aborted early.
    }
}

Console.WriteLine("Package-only console client built the query and traversed three loopback HTTP pages.");

static async Task ServeAsync(TcpListener listener, CancellationToken ct) {
    const string initialTarget = "/items?q=a%2Bb%20%26%20c";
    string[] targets = [initialTarget, initialTarget + "&cursor=first%2Bpage", initialTarget + "&cursor=second%26page"];
    for(int i = 0; i < targets.Length; i++) {
        using TcpClient client = await listener.AcceptTcpClientAsync(ct);
        await using NetworkStream stream = client.GetStream();
        using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
        string? requestLine = await reader.ReadLineAsync(ct);
        if(requestLine != $"GET {targets[i]} HTTP/1.1") {
            throw new InvalidOperationException($"Unexpected page {i + 1} request line: {requestLine}.");
        }

        string? line;
        while((line = await reader.ReadLineAsync(ct)) is { Length: > 0 }) { }
        if(line is null) {
            throw new InvalidOperationException("Incomplete request headers.");
        }

        string payload = $"[{i + 1}]";
        string link = i + 1 < targets.Length ? $"Link: <{targets[i + 1]}>; rel=\"next\"\r\n" : "";
        byte[] response = Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nConnection: close\r\nContent-Type: application/json\r\nContent-Length: {payload.Length}\r\n{link}\r\n{payload}");
        await stream.WriteAsync(response, ct);
    }
}

[JsonSerializable(typeof(int[]))]
internal partial class ClientJsonContext : JsonSerializerContext;
