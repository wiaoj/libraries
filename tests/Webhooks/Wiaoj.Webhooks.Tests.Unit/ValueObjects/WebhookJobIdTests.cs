using System.Text;
using System.Text.Json;
using Wiaoj.Identifiers;

namespace Wiaoj.Webhooks.Tests.Unit.ValueObjects;

public sealed class WebhookJobIdTests {
    private const string Canonical = "job_01944ba0d00070008000000000000001";

    [Fact]
    public void NewCreatesVersionSevenAndDistinctIds() {
        WebhookJobId id = WebhookJobId.New();

        Assert.Equal(7, id.ToGuid().Version);
        Assert.NotEqual(id, WebhookJobId.New());
        Assert.Equal(id, WebhookJobId.Parse(id.ToString()));
    }

    [Fact]
    public void FixedCodecWorksUnderAesForTextUtf8AndJsonKeys() {
        using IDisposable scope = IdCodec.Override(new AesIdCodec(new byte[32]));
        WebhookJobId id = WebhookJobId.Parse(Canonical);

        Assert.Equal(Canonical, id.ToString());
        Span<char> chars = stackalloc char[Canonical.Length];
        Assert.True(id.TryFormat(chars, out int charsWritten, default, null));
        Assert.Equal(Canonical, chars[..charsWritten].ToString());
        Assert.False(id.TryFormat(chars[..^1], out _, default, null));
        Span<byte> utf8 = stackalloc byte[Canonical.Length];
        Assert.True(id.TryFormat(utf8, out int written, default, null));
        Assert.Equal(Canonical, Encoding.UTF8.GetString(utf8[..written]));
        Assert.Equal(id, WebhookJobId.Parse(utf8[..written]));
        Assert.Equal($"\"{Canonical}\"", JsonSerializer.Serialize(id));
        Assert.Equal(id, JsonSerializer.Deserialize<WebhookJobId>($"\"{Canonical}\""));
        Dictionary<WebhookJobId, int> keys = new() { [id] = 1 };
        string json = JsonSerializer.Serialize(keys);
        Assert.Equal($$"""{"{{Canonical}}":1}""", json);
        Assert.Equal(1, JsonSerializer.Deserialize<Dictionary<WebhookJobId, int>>(json)![id]);
    }

    [Theory]
    [InlineData("")]
    [InlineData("job_example")]
    [InlineData("job_01944ba0d00040008000000000000001")]
    [InlineData("job_01944BA0D00070008000000000000001")]
    [InlineData("sub_01944ba0d00070008000000000000001")]
    public void RejectsNonCanonicalOrNonVersionSevenText(string text) {
        Assert.False(WebhookJobId.TryParse(text, out _));
        Assert.False(WebhookJobId.TryParse(Encoding.UTF8.GetBytes(text), out _));
    }
}
