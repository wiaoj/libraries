using System.Text.Json;

namespace Wiaoj.Identifiers.Tests.Unit;

[Identifier("fixed", Kind = IdentifierKind.GuidV7, Codec = IdentifierCodec.Plain)]
public readonly partial record struct FixedLookupId;

public sealed class FixedIdentifierLookupTests {
    private const string Text = "fixed_019a2b3c4d5e7f008123456789abcdef";

    [Fact]
    public void CanonicalSpanAndTypedKeysUseTheSameEqualityAndHashUnderAes() {
        using IDisposable scope = IdCodec.Override(new AesIdCodec(new byte[32]));
        FixedLookupId value = FixedLookupId.Parse(Text);
        Dictionary<FixedLookupId, int> dictionary = new(FixedLookupId.OrdinalComparer) { [value] = 7 };
        var lookup = dictionary.GetAlternateLookup<ReadOnlySpan<char>>();

        Assert.True(lookup.TryGetValue(Text.AsSpan(), out int result));
        Assert.Equal(7, result);
        lookup[Text.AsSpan()] = 9;
        Assert.Single(dictionary);
        Assert.Equal(9, dictionary[value]);
        Assert.False(lookup.TryGetValue(Text.ToUpperInvariant().AsSpan(), out _));
        Assert.False(lookup.TryGetValue("fixed_019a2b3c4d5e4f008123456789abcdef", out _));
        Assert.False(lookup.TryGetValue("external_019a2b3c4d5e7f008123456789abcdef", out _));
        Assert.False(lookup.TryGetValue("garbage", out _));
        Assert.False(ExternalGuidId.TryParse(Text, out _));
    }

    [Fact]
    public void JsonValueAndDictionaryKeyKeepTheirCanonicalTextUnderAes() {
        using IDisposable scope = IdCodec.Override(new AesIdCodec(new byte[32]));
        FixedLookupId id = FixedLookupId.Parse(Text);
        string value = JsonSerializer.Serialize(id);
        string dictionary = JsonSerializer.Serialize(new Dictionary<FixedLookupId, int> { [id] = 7 });
        Assert.Equal($"\"{Text}\"", value);
        Assert.Equal($$"""{"{{Text}}":7}""", dictionary);
        Assert.Equal(id, JsonSerializer.Deserialize<FixedLookupId>(value));
        Assert.Equal(7, JsonSerializer.Deserialize<Dictionary<FixedLookupId, int>>(dictionary)![id]);
    }
}
