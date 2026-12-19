using System.Text;
using Wiaoj.ServiceDiscovery.Kubernetes;

namespace Wiaoj.ServiceDiscovery.Kubernetes.Tests;

public sealed class JsonFrameTests {
    private static CancellationToken Stop => TestContext.Current.CancellationToken;

    [Fact]
    public async Task FrameDelimitersSurviveSingleByteReadsAndCrLf() {
        using var stream = new SingleByteStream("\r\n{\"x\":1}\r\n{\"x\":2}\n");
        using var reader = new JsonFrames(stream, 64);
        Assert.Equal("{\"x\":1}", Encoding.UTF8.GetString((await reader.ReadAsync(Stop))!.Value.Span));
        Assert.Equal("{\"x\":2}", Encoding.UTF8.GetString((await reader.ReadAsync(Stop))!.Value.Span));
        Assert.Null(await reader.ReadAsync(Stop));
    }

    [Theory]
    [InlineData("{\"x\":1}", 64)]
    [InlineData("{\"x\":1}\n", 4)]
    public async Task UnterminatedOrOversizedFrameIsRejected(string bytes, int cap) {
        using var stream = new SingleByteStream(bytes);
        using var reader = new JsonFrames(stream, cap);
        await Assert.ThrowsAsync<InvalidDataException>(async () => { await reader.ReadAsync(Stop); });
    }

    private sealed class SingleByteStream(string text) : MemoryStream(Encoding.UTF8.GetBytes(text)) {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            base.ReadAsync(buffer[..Math.Min(1, buffer.Length)], cancellationToken);
    }
}
