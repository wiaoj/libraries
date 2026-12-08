using System.Globalization;
using System.Text;
using Wiaoj.Primitives.Snowflake;

namespace Wiaoj.Identifiers.Tests.Unit;

[Trait("Category", "Unit")]
[Trait("Feature", "Identifiers")]
public sealed class ExplicitIdCodecTests {
    private const string RawV7Text = "01890abc12347def8fed123456789abc";
    private const string RawV4Text = "01890abc12344def8fed123456789abc";

    [Fact]
    public void The_same_generic_codec_calls_support_all_generated_and_handwritten_identifier_kinds() {
        IdCodec codec = PlainIdCodec.Instance;
        Guid guid = Guid.ParseExact(RawV4Text, "N");
        Guid v7 = Guid.ParseExact(RawV7Text, "N");

        AssertRoundTrip(codec, CodecGuidId.FromGuid(guid), "codec_guid_" + RawV4Text);
        AssertRoundTrip(codec, CodecV7Id.FromGuid(v7), "codec_v7_" + RawV7Text);
        AssertRoundTrip(codec, CodecSnowflakeId.From(new(61)), "codec_snow_z");
        AssertRoundTrip(codec, new HandwrittenGuid(guid), "legacy_guid_" + RawV4Text);
        AssertRoundTrip(codec, new HandwrittenSnowflake(new(61)), "legacy_snow_z");
    }

    private static void AssertRoundTrip<TId>(IdCodec codec, TId input, string expected)
        where TId : struct, ITypedIdentifier<TId> {
        Assert.Equal(expected, codec.Encode(input));
        Assert.True(codec.TryDecode(expected.AsSpan(), out TId characters));
        Assert.True(codec.TryDecode(Encoding.UTF8.GetBytes(expected), out TId utf8));
        Assert.Equal(input, characters);
        Assert.Equal(input, utf8);
    }

    // These contracts are implemented as on the old API; no new static dispatch members are needed.
    private readonly record struct HandwrittenGuid(Guid Value) : IGuidIdentifier<HandwrittenGuid> {
        public static string Prefix => "legacy_guid";
        public static HandwrittenGuid New() => new(Guid.CreateVersion7());
        public static HandwrittenGuid FromGuid(Guid value) => new(value);
        public Guid ToGuid() => this.Value;
    }

    private readonly record struct HandwrittenSnowflake(SnowflakeId Value) : ISnowflakeIdentifier<HandwrittenSnowflake> {
        public static string Prefix => "legacy_snow";
        public static HandwrittenSnowflake From(SnowflakeId value) => new(value);
    }

    [Fact]
    public void A_dual_contract_identifier_can_explicitly_select_its_typed_codec_backing() {
        AssertRoundTrip(PlainIdCodec.Instance, new DualChoice(new(61)), "dual_snow_z");
    }

    private readonly record struct DualChoice(SnowflakeId Value) : ISnowflakeIdentifier<DualChoice>, IGuidIdentifier<DualChoice> {
        static string ISnowflakeIdentifier<DualChoice>.Prefix => "dual_snow";
        static string IGuidIdentifier<DualChoice>.Prefix => "dual_guid";
        public static DualChoice From(SnowflakeId value) => new(value);
        public static DualChoice New() => new(new(61));
        public static DualChoice FromGuid(Guid value) => new(new(61));
        public Guid ToGuid() => Guid.ParseExact(RawV4Text, "N");

        static string ITypedIdentifier<DualChoice>.EncodeUsingCodec(IdCodec codec, DualChoice id) =>
            codec.Encode("dual_snow", id.Value);

        static bool ITypedIdentifier<DualChoice>.TryDecodeUsingCodec(IdCodec codec, ReadOnlySpan<char> text, out DualChoice id) {
            bool valid = codec.TryDecode("dual_snow", text, out SnowflakeId value);
            id = valid ? From(value) : default;
            return valid;
        }

        static bool ITypedIdentifier<DualChoice>.TryDecodeUsingCodec(IdCodec codec, ReadOnlySpan<byte> text, out DualChoice id) {
            bool valid = codec.TryDecode("dual_snow", text, out SnowflakeId value);
            id = valid ? From(value) : default;
            return valid;
        }
    }

    [Fact]
    public void Raw_guid_factories_validate_the_kind_and_return_default_on_rejection() {
        Guid v4 = Guid.ParseExact(RawV4Text, "N");
        Guid v7 = Guid.ParseExact(RawV7Text, "N");

        Assert.True(CodecGuidId.TryFromGuid(v4, out CodecGuidId ordinary));
        Assert.Equal(v4, ordinary.ToGuid());
        Assert.True(CodecV7Id.TryFromGuid(v7, out CodecV7Id strict));
        Assert.Equal(v7, strict.ToGuid());

        Assert.False(CodecGuidId.TryFromGuid(Guid.Empty, out ordinary));
        Assert.Equal(default, ordinary);
        Assert.False(CodecV7Id.TryFromGuid(Guid.Empty, out strict));
        Assert.Equal(default, strict);
        Assert.False(CodecV7Id.TryFromGuid(v4, out strict));
        Assert.Equal(default, strict);
    }

    [Theory]
    [InlineData(1L)]
    [InlineData(-1L)]
    [InlineData(long.MinValue)]
    [InlineData(long.MaxValue)]
    public void Raw_snowflake_factory_preserves_nonzero_64_bit_values(long value) {
        SnowflakeId raw = new(value);
        Assert.True(CodecSnowflakeId.TryFromSnowflake(raw, out CodecSnowflakeId id));
        Assert.Equal(CodecSnowflakeId.From(raw), id);
        Assert.Equal(raw, id.Value);
    }

    [Fact]
    public void Raw_factory_rejects_the_snowflake_empty_sentinel_but_existing_wire_remains_readable() {
        IdCodec codec = PlainIdCodec.Instance;
        using var overridden = IdCodec.Override(codec);

        Assert.False(CodecSnowflakeId.TryFromSnowflake(SnowflakeId.Empty, out CodecSnowflakeId rejected));
        Assert.Equal(CodecSnowflakeId.Empty, rejected);
        Assert.Equal(CodecSnowflakeId.Empty, CodecSnowflakeId.From(SnowflakeId.Empty));
        Assert.Equal("codec_snow_0", codec.Encode(CodecSnowflakeId.Empty));
        Assert.True(codec.TryDecode("codec_snow_0", out CodecSnowflakeId chars));
        Assert.True(codec.TryDecode("codec_snow_0"u8, out CodecSnowflakeId utf8));
        Assert.True(CodecSnowflakeId.TryParse("codec_snow_0"u8, out CodecSnowflakeId parsed));
        Assert.Equal(CodecSnowflakeId.Empty, chars);
        Assert.Equal(CodecSnowflakeId.Empty, utf8);
        Assert.Equal(CodecSnowflakeId.Empty, parsed);
    }

    [Theory]
    [InlineData("tr-TR")]
    [InlineData("en-US")]
    public void Guid_and_GuidV7_round_trip_canonical_text_regardless_of_ambient_codec_or_culture(string cultureName) {
        IdCodec codec = PlainIdCodec.Instance;
        CultureInfo savedCulture = CultureInfo.CurrentCulture;
        using var overridden = IdCodec.Override(CreateEncryptedCodec());
        try {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(cultureName);
            var plain = CodecGuidId.FromGuid(Guid.ParseExact(RawV4Text, "N"));
            var versioned = CodecV7Id.FromGuid(Guid.ParseExact(RawV7Text, "N"));

            Assert.Equal("codec_guid_" + RawV4Text, codec.Encode(plain));
            Assert.Equal("codec_v7_" + RawV7Text, codec.Encode(versioned));
            Assert.True(codec.TryDecode("codec_guid_" + RawV4Text, out CodecGuidId charGuid));
            Assert.True(codec.TryDecode("codec_guid_01890abc12344def8fed123456789abc"u8, out CodecGuidId utf8Guid));
            Assert.True(codec.TryDecode("codec_v7_" + RawV7Text, out CodecV7Id charV7));
            Assert.True(codec.TryDecode("codec_v7_01890abc12347def8fed123456789abc"u8, out CodecV7Id utf8V7));
            Assert.Equal(plain, charGuid);
            Assert.Equal(plain, utf8Guid);
            Assert.Equal(versioned, charV7);
            Assert.Equal(versioned, utf8V7);
        }
        finally {
            CultureInfo.CurrentCulture = savedCulture;
        }
    }

    [Theory]
    [InlineData("codec_v7_01890abc12344def8fed123456789abc")] // wrong version
    [InlineData("codec_v7_00000000000000000000000000000000")] // default / empty
    [InlineData("codec_guid_01890abc12347def8fed123456789abc")] // valid GUID but wrong ID type
    [InlineData("codec_v7_01890ABC12347DEF8FED123456789ABC")] // noncanonical
    [InlineData("codec_v7_01890àbc12347def8fed123456789abc")] // non-ASCII
    [InlineData("codec_v7_")]
    [InlineData("")]
    public void Strict_guid_decode_rejects_invalid_form_without_exposing_an_ID(string text) {
        IdCodec codec = PlainIdCodec.Instance;

        Assert.False(codec.TryDecode(text, out CodecV7Id fromChars));
        Assert.False(codec.TryDecode(Encoding.UTF8.GetBytes(text), out CodecV7Id fromBytes));
        Assert.Equal(default, fromChars);
        Assert.Equal(default, fromBytes);
    }

    [Fact]
    public void Typed_guid_v7_decode_keeps_the_existing_version_only_rule() {
        const string text = "codec_v7_01890abc12347def4fed123456789abc";
        IdCodec codec = PlainIdCodec.Instance;
        using var overridden = IdCodec.Override(codec);

        Assert.True(CodecV7Id.TryParse(text, out CodecV7Id generated));
        Assert.True(codec.TryDecode(text, out CodecV7Id fromChars));
        Assert.True(codec.TryDecode("codec_v7_01890abc12347def4fed123456789abc"u8, out CodecV7Id fromBytes));
        Assert.Equal(generated, fromChars);
        Assert.Equal(generated, fromBytes);
    }

    [Fact]
    public void Explicit_unsupported_codec_does_not_fall_back_to_plain() {
        using var overridden = IdCodec.Override(PlainIdCodec.Instance);
        IdCodec encrypted = CreateEncryptedCodec();
        var id = CodecV7Id.FromGuid(Guid.ParseExact(RawV7Text, "N"));

        Assert.Throws<NotSupportedException>(() => encrypted.Encode(id));
        Assert.False(encrypted.TryDecode("codec_v7_" + RawV7Text, out CodecV7Id charId));
        Assert.False(encrypted.TryDecode("codec_v7_01890abc12347def8fed123456789abc"u8, out CodecV7Id utf8Id));
        Assert.Equal(default, charId);
        Assert.Equal(default, utf8Id);
    }

    [Fact]
    public void Snowflake_UTF8_decode_uses_explicit_codec_and_checks_prefix() {
        using var overridden = IdCodec.Override(PlainIdCodec.Instance);
        IdCodec encrypted = CreateEncryptedCodec();
        var value = CodecSnowflakeId.From(new(61));
        string encoded = encrypted.Encode(value);

        Assert.NotEqual("codec_snow_z", encoded);
        Assert.True(encrypted.TryDecode(Encoding.UTF8.GetBytes(encoded), out CodecSnowflakeId decoded));
        Assert.Equal(value, decoded);
        Assert.False(encrypted.TryDecode("codec_snow_z"u8, out CodecSnowflakeId _));
        Assert.False(PlainIdCodec.Instance.TryDecode("codec_other_z"u8, out CodecSnowflakeId _));
        Assert.True(PlainIdCodec.Instance.TryDecode("codec_snow_z"u8, out CodecSnowflakeId plain));
        Assert.Equal(value, plain);
    }

    private static AesIdCodec CreateEncryptedCodec() => new(new byte[32]);
}

[Identifier("codec_guid", Kind = IdentifierKind.Guid)]
internal readonly partial record struct CodecGuidId;

[Identifier("codec_v7", Kind = IdentifierKind.GuidV7)]
internal readonly partial record struct CodecV7Id;

[Identifier("codec_snow")]
internal readonly partial record struct CodecSnowflakeId;
