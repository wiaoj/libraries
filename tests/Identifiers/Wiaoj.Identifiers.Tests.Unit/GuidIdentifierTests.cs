using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Wiaoj.Primitives;
using Wiaoj.Primitives.Snowflake;

namespace Wiaoj.Identifiers.Tests.Unit;

[Identifier("ext", Kind = IdentifierKind.Guid)]
public readonly partial record struct ExternalGuidId;

[Identifier("strict", Kind = IdentifierKind.GuidV7)]
public readonly partial record struct StrictGuidId;

public sealed class GuidIdentifierTests {
    private static readonly Guid V4 = Guid.Parse("d9428888-122b-4e3e-8786-c53c4fb7e161");
    private static readonly Guid V7 = Guid.Parse("019a2b3c-4d5e-7f00-8123-456789abcdef");

    [Fact]
    public void Should_Provide_Different_Storage_Contracts_And_Generate_V7() {
        Guid general = ExternalGuidId.New().Value;
        GuidV7 strict = StrictGuidId.New().Value;
        Assert.Equal(7, general.Version);
        Assert.Equal(7, strict.ToGuid().Version);
        Assert.Equal(V4, ExternalGuidId.From(V4).ToGuid());
        Assert.Equal(V7, StrictGuidId.FromGuid(V7).ToGuid());
        Assert.Throws<InvalidCastException>(() => StrictGuidId.FromGuid(V4));
        Assert.Throws<ArgumentException>(() => ExternalGuidId.From(Guid.Empty));
        Assert.Throws<ArgumentException>(() => StrictGuidId.From(GuidV7.Empty));
        Assert.True(default(StrictGuidId).IsEmpty);
    }

    [Fact]
    public void Should_RoundTrip_Canonical_Char_Utf8_And_Json_Without_Changing_Snowflake() {
        using var scope = IdCodec.Override(PlainIdCodec.Instance);
        Assert.Equal("usr_10", PlainIdCodec.Instance.Encode("usr", new SnowflakeId(62)));
        ExternalGuidId id = ExternalGuidId.From(V4);
        const string expected = "ext_d9428888122b4e3e8786c53c4fb7e161";
        Span<char> chars = stackalloc char[expected.Length];
        Span<byte> bytes = stackalloc byte[expected.Length];
        Assert.Equal(expected, id.ToString());
        Assert.True(id.TryFormat(chars, out int charsWritten, default, null));
        Assert.True(id.TryFormat(bytes, out int bytesWritten, default, null));
        Assert.Equal(expected, chars[..charsWritten].ToString());
        Assert.Equal(expected, Encoding.ASCII.GetString(bytes[..bytesWritten]));
        Assert.False(id.TryFormat(bytes[..^1], out _, default, null));
        Assert.Equal(id, ExternalGuidId.Parse(bytes));
        Assert.Equal(id, JsonSerializer.Deserialize<ExternalGuidId>(JsonSerializer.Serialize(id)));

        StrictGuidId strict = StrictGuidId.FromGuid(V7);
        const string strictText = "strict_019a2b3c4d5e7f008123456789abcdef";
        Assert.Equal(strictText, strict.ToString());
        Assert.Equal(strict, StrictGuidId.Parse(strictText));
        Assert.Equal(strict, Assert.Single(JsonSerializer.Deserialize<Dictionary<StrictGuidId, int>>(
            JsonSerializer.Serialize(new Dictionary<StrictGuidId, int> { [strict] = 1 }))!).Key);
    }

    [Theory]
    [InlineData("wrong_d9428888122b4e3e8786c53c4fb7e161")]
    [InlineData("ext_d9428888-122b-4e3e-8786-c53c4fb7e161")]
    [InlineData("ext_D9428888122B4E3E8786C53C4FB7E161")]
    [InlineData("ext_00000000000000000000000000000000")]
    [InlineData("ext_d9428888122b4e3e8786c53c4fb7e16100")]
    [InlineData("ext_d9428888122b4e3e8786c53c4fb7e16é")]
    public void Should_Reject_NonCanonical_Or_Malformed_Text(string text) {
        using var scope = IdCodec.Override(PlainIdCodec.Instance);
        Assert.False(ExternalGuidId.TryParse(text, out _));
        Assert.False(ExternalGuidId.TryParse(Encoding.UTF8.GetBytes(text), out _));
    }

    [Fact]
    public void Strict_Parser_Should_Reject_V4_On_All_Text_Boundaries() {
        using var scope = IdCodec.Override(PlainIdCodec.Instance);
        string text = "strict_" + V4.ToString("N");
        Assert.False(StrictGuidId.TryParse(text, out _));
        Assert.False(StrictGuidId.TryParse(Encoding.ASCII.GetBytes(text), out _));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<StrictGuidId>($"\"{text}\""));
    }

    [Fact]
    public void Encrypted_Codec_Should_Not_Write_Or_Read_Plain_Guid() {
        using var scope = IdCodec.Override(new AesIdCodec(new byte[32]));
        var id = ExternalGuidId.From(V4);
        Assert.Throws<NotSupportedException>(() => id.ToString());
        Assert.Throws<NotSupportedException>(() => JsonSerializer.Serialize(id));
        Assert.False(id.TryFormat(new char[64], out _, default, null));
        Assert.False(id.TryFormat(new byte[64], out _, default, null));
        Assert.False(ExternalGuidId.TryParse("ext_" + V4.ToString("N"), out _));
        string encryptedSnowflake = IdCodec.Current.Encode("usr", new SnowflakeId(62));
        Assert.True(IdCodec.Current.TryDecode("usr", encryptedSnowflake, out SnowflakeId value));
        Assert.Equal(62, value.Value);
    }

    [Fact]
    public async Task Minimal_Api_Should_Bind_Both_Types_And_Reject_Wrong_Kind() {
        CancellationToken ct = TestContext.Current.CancellationToken;
        using var scope = IdCodec.Override(PlainIdCodec.Instance);
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        await using var app = builder.Build();
        app.MapGet("/external/{id}", static (ExternalGuidId id) => id.ToGuid().ToString("N"));
        app.MapGet("/strict/{id}", static (StrictGuidId id) => id.ToGuid().ToString("N"));
        await app.StartAsync(ct);
        app.GetTestServer().PreserveExecutionContext = true;
        using var client = app.GetTestClient();

        Assert.Equal(V4.ToString("N"), await client.GetStringAsync("/external/ext_" + V4.ToString("N"), ct));
        Assert.Equal(V7.ToString("N"), await client.GetStringAsync("/strict/strict_" + V7.ToString("N"), ct));
        using var invalid = await client.GetAsync("/strict/strict_" + V4.ToString("N"), ct);
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, invalid.StatusCode);
    }
}
