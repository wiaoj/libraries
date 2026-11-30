namespace Wiaoj.Resilience.Tests.Unit.Helpers;

internal sealed class StubHttpMessageHandler(
    Func<HttpRequestMessage, int, CancellationToken, Task<HttpResponseMessage>> handler) : HttpMessageHandler {
    private int _callCount;

    public int CallCount => this._callCount;
    public List<HttpMethod> Methods { get; } = [];
    public List<string?> CapturedBodies { get; } = [];

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) {
        int attempt = Interlocked.Increment(ref this._callCount);
        this.Methods.Add(request.Method);

        if(request.Content is not null) {
            string body = await request.Content.ReadAsStringAsync(cancellationToken);
            this.CapturedBodies.Add(body);
        }
        else {
            this.CapturedBodies.Add(null);
        }

        return await handler(request, attempt, cancellationToken);
    }
}

internal sealed class TrackingHttpContent(byte[] bytes) : ByteArrayContent(bytes) {
    public bool IsDisposed { get; private set; }

    protected override void Dispose(bool disposing) {
        this.IsDisposed = true;
        base.Dispose(disposing);
    }
}