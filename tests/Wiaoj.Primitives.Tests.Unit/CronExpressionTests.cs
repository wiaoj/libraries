using System.ComponentModel;
using System.Text;
using System.Text.Json;
using Xunit;

namespace Wiaoj.Primitives.Tests.Unit; 
public sealed class CronExpressionTests {
    [Theory]
    [Trait("Category", "Parsing")]
    // Standart Linux (5 Alan)
    [InlineData("* * * * *")]
    [InlineData("0 0 * * *")]
    [InlineData("*/5 * * * *")]
    [InlineData("0 12 15 1 *")]
    [InlineData("0 0 * * MON")] // 3 harfli alias
    [InlineData("0 0 L * *")]   // L sembolü
    [InlineData("0 0 * * 5L")]
    // Quartz Standartları (6 ve 7 Alan)
    [InlineData("0 0 12 * * ?")]      // Saniye dahil (6 alan)
    [InlineData("0 0 12 * * ? 2026")] // Saniye ve Yıl dahil (7 alan)
    [InlineData("15 30 10 * * ?")]
    public void Parse_ValidCronStrings_ShouldSucceed(string validCron) {
        CronExpression cron = CronExpression.Parse(validCron);
        Assert.Equal(validCron, cron.Value);
    }

    [Theory]
    [Trait("Category", "Parsing")]
    [InlineData("* * * * *")]
    [InlineData("0 0 * * *")]
    [InlineData("0 0 12 * * ? 2026")]
    public void TryParse_ValidCronStrings_ShouldReturnTrue(string validCron) {
        bool isValid = CronExpression.TryParse(validCron, out var cron);
        Assert.True(isValid);
        Assert.Equal(validCron, cron.Value);
    }

    [Theory]
    [Trait("Category", "Parsing")]
    [InlineData("10,20,30 * * * *")]    // Liste kullanımı
    [InlineData("1-5 * * * *")]         // Aralık kullanımı
    [InlineData("*/15 * * * *")]        // Bölme kullanımı
    [InlineData("0 0 LW * *")]          // Last Weekday
    [InlineData("0 0 * * 5#3")]         // Ayın 3. Cuma günü
    public void Parse_ComplexStructuralSegments_ShouldParseSuccessfully(string complexCron) {
        var cron = CronExpression.Parse(complexCron);
        Assert.Equal(complexCron, cron.Value);
    }

    [Fact]
    [Trait("Category", "Parsing")]
    public void Parse_WithExtraSpaces_ShouldNormalizeToSingleSpaces() {
        string messyCron = "0    0     *   *   *";  // Tab ve fazla boşluklar
        string expected = "0 0 * * *";

        CronExpression cron = CronExpression.Parse(messyCron);

        Assert.Equal(expected, cron.Value);
    }

    [Theory]
    [Trait("Category", "Parsing")]
    [InlineData("0 0 * * mon")] // Hepsi küçük
    [InlineData("0 0 * * MON")] // Hepsi büyük
    [InlineData("0 0 * * mOn")] // Karışık
    [InlineData("0 0 1 jaN *")] // Karışık Ay
    public void Parse_MixedCaseAliases_ShouldParseSuccessfully(string mixedCaseCron) {
        var cron = CronExpression.Parse(mixedCaseCron);
        Assert.Equal(mixedCaseCron, cron.Value);
    }

    [Theory]
    [Trait("Category", "Validation")]
    // Yapısal Hatalar
    [InlineData("* * * *")]           // 4 alan (Eksik)
    [InlineData("* * * * * * * *")]   // 8 alan (Fazla)
    [InlineData("! * * * *")]         // Geçersiz karakter (!)
    [InlineData("abc def ghi jkl mno")] // Geçersiz 3+ karakterli harf kümeleri
    [InlineData("0 0 * * Monday")]    // Monday 3 harfli değil
    // Limit Aşımları (5 Alanlı Linux Mantığı - Logical Index + 1 kayar)
    [InlineData("0 60 * * *")]        // Dakika 60 olamaz (0-59)
    [InlineData("0 25 * * *")]        // Saat 25 olamaz (0-23)
    [InlineData("* * 32 * *")]        // Gün 32 olamaz (1-31)
    [InlineData("0 0 1 13 *")]        // Ay 13 olamaz (1-12)
    [InlineData("0 0 * * 8")]         // Haftanın Günü 8 olamaz (0-7)
    // Limit Aşımları (6-7 Alanlı Quartz Mantığı - Logical Index kaymaz)
    [InlineData("60 0 0 * * ?")]      // Saniye 60 olamaz (0-59)
    [InlineData("0 0 0 1 1 ? 2100")]  // Yıl 2100 olamaz (1970-2099)
    public void Parse_InvalidCronStrings_ShouldThrowFormatException(string invalidCron) {
        var ex = Assert.Throws<FormatException>(() => CronExpression.Parse(invalidCron));
        Assert.Contains("Invalid Cron expression", ex.Message);
    }

    [Fact]
    [Trait("Category", "Validation")]
    public void TryParse_InvalidCronString_ShouldReturnFalse() {
        string invalidCron = "99 99 99 99 99";
        bool isValid = CronExpression.TryParse(invalidCron, out var cron);

        Assert.False(isValid);
        Assert.Equal(string.Empty, cron.Value);
        Assert.Equal(CronExpression.Empty, cron);
    }

    [Theory]
    [Trait("Category", "Validation")]
    [MemberData(nameof(EmptyParsingCases))]
    public void TryParse_EmptyOrWhiteSpace_ShouldReturnFalse(string emptyCron, ParsingApi api) {
        bool isValid = TryParseUsing(api, emptyCron, out var cron);

        Assert.False(isValid);
        Assert.Equal(string.Empty, cron.Value);
        Assert.Equal(CronExpression.Empty, cron);
    }

    [Theory]
    [Trait("Category", "Validation")]
    [MemberData(nameof(EmptyParsingCases))]
    public void Parse_EmptyOrWhiteSpace_ShouldThrowFormatException(string emptyCron, ParsingApi api) {
        Assert.Throws<FormatException>(() => ParseUsing(api, emptyCron));
    }

    [Fact]
    [Trait("Category", "Core")]
    public void Empty_ShouldRemainAnUninitializedSentinel() {
        CronExpression uninitialized = default;

        Assert.Equal(string.Empty, uninitialized.Value);
        Assert.Equal(string.Empty, CronExpression.Empty.Value);
        Assert.True(uninitialized.IsEmpty);
        Assert.True(CronExpression.Empty.IsEmpty);
        Assert.False(CronExpression.Daily.IsEmpty);
        Assert.Equal(CronExpression.Empty, uninitialized);
        Assert.Equal(uninitialized.GetHashCode(), CronExpression.Empty.GetHashCode());
    }

    [Theory]
    [Trait("Category", "Validation")]
    [MemberData(nameof(InvalidSegmentParsingCases))]
    public void TryParse_InvalidSegment_ShouldReturnFalseAndResetResult(string invalidCron, ParsingApi api) {
        bool isValid = TryParseUsing(api, invalidCron, out var cron);

        Assert.False(isValid);
        Assert.Equal(CronExpression.Empty, cron);
        Assert.Equal(string.Empty, cron.Value);
    }

    [Theory]
    [Trait("Category", "Validation")]
    [MemberData(nameof(InvalidSegmentParsingCases))]
    public void Parse_InvalidSegment_ShouldThrowFormatException(string invalidCron, ParsingApi api) {
        Assert.Throws<FormatException>(() => ParseUsing(api, invalidCron));
    }

    [Theory]
    [Trait("Category", "Parsing")]
    [MemberData(nameof(ValidSegmentParsingCases))]
    public void ParseAndTryParse_ValidCompositeSegments_ShouldPreserveValue(string validCron, ParsingApi api) {
        Assert.True(TryParseUsing(api, validCron, out var cron));
        Assert.Equal(validCron, cron.Value);
        Assert.Equal(validCron, ParseUsing(api, validCron).Value);
    }

    // Every case exercises the direct overloads and the explicit static parsing interfaces.
    public enum ParsingApi { String, CharSpan, Utf8Span, Parsable, SpanParsable, Utf8SpanParsable }

    public static TheoryData<string, ParsingApi> EmptyParsingCases => ForEveryParsingApi([
        "", "   ", "\t", "\r\n", " \t\r\n "
    ]);

    public static TheoryData<string, ParsingApi> InvalidSegmentParsingCases => ForEveryParsingApi([
        // Alphabetic garbage following formerly unchecked prefixes.
        "*abc * * * *", "?abc * * * *", "/abc * * * *", "-abc * * * *",
        "Labc * * * *", "Wabc * * * *", "#abc * * * *", "Cabc * * * *",
        "1abc * * * *",
        // Steps must have a positive numeric operand and a valid base.
        "*/0 * * * *", "*/abc * * * *", "*/ * * * *", "60/5 * * * *",
        // Every list item and range endpoint must respect its field's bounds.
        "0,60 * * * *", "99-100 * * * *", "0 0-24 * * *",
        "0 0 1-32 * *", "0 0 1 1-13 *", "0 0 * * 0-8",
        "0-60 0 12 * * ?", "0 0 12 * * ? 1970-2100",
        // Missing operands and unknown aliases inside composite segments.
        "1,,2 * * * *", "1- * * * *", "1-5/0 * * * *", "0 0 * * MON-XYZ",
        // Control: a weekday range in the minute field is invalid.
        "MON-FRI * * * *",
        // Aliases must belong to the field, even inside a range or list.
        "0 0 * * JAN", "0 0 * MON *", "0 0 1 JAN-MON *", "0 0 * * MON,JAN",
        // Repeated separators, empty operands and overflowing integers.
        ",1 * * * *", "1, * * * *", "1--5 * * * *", "1-2-3 * * * *",
        "*/1/2 * * * *", "1-/2 * * * *", "2147483648 * * * *",
        "*/2147483648 * * * *", "1,2147483648 * * * *",
        // Special tokens must be complete, in the correct day field, and in bounds.
        "? * * * *", "L * * * *", "0 0 W * *", "0 0 0W * *", "0 0 32W * *",
        "0 0 L-31 * *", "0 0 L- * *", "0 0 1W,2W * *", "0 0 L/2 * *",
        "0 0 * * 8L", "0 0 * * 5#0", "0 0 * * 5#6", "0 0 * * 5#",
        "0 0 * * 5#2#3", "0 0 * * 5#2,6#3", "0 0 * * JANL", "0 0 * * JAN#2",
        "0 0 C * *", "0 0 5C * *",
        // UTF-8 trimming must not silently remove non-whitespace control bytes.
        "\0* * * * *", "* * * * *\0"
    ]);

    public static TheoryData<string, ParsingApi> ValidSegmentParsingCases => ForEveryParsingApi([
        // Boundary values, lists, ranges, steps and their combinations.
        "0,59 0,23 1,31 1,12 0,7", "0-59 * * * *", "*/1 * * * *",
        "1-59/2 * * * *", "0,15-45/15 * * * *",
        // Alias ranges/lists in their actual month and weekday fields.
        "0 0 * * MON-FRI", "0 0 * * mon-fri", "0 0 * * MON,WED,FRI",
        "0 0 1 JAN-MAR *", "0 0 1 JAN,JUN,DEC *",
        // Six/seven fields use a different index mapping for numeric bounds.
        "0-59 0-59 0-23 1-31 1-12 ?", "0 0 12 * * ? 1970-2099",
        // Numeric starts and alias ranges can also carry a positive step.
        "0/15 * * * *", "0 0 1 JAN-MAR/2 *", "0 0 * * MON-FRI/2",
        "0 0 1 NOV-FEB *", "0 0 * * FRI-MON",
        // Supported day modifiers remain valid through every entry point.
        "0 0 L * *", "0 0 LW * *", "0 0 L-3 * *", "0 0 1W * *", "0 0 31W * *",
        "0 0 * * L", "0 0 * * 5L", "0 0 * * FRIL", "0 0 * * 5#1", "0 0 * * FRI#5",
        "0 0 lw * *", "0 0 * * fri#3", "0 0 12 ? * MON"
    ]);

    private static TheoryData<string, ParsingApi> ForEveryParsingApi(string[] expressions) {
        TheoryData<string, ParsingApi> cases = new();
        foreach(string expression in expressions) {
            foreach(ParsingApi api in Enum.GetValues<ParsingApi>()) {
                cases.Add(expression, api);
            }
        }
        return cases;
    }

    private static bool TryParseUsing(ParsingApi api, string text, out CronExpression result) {
        // Seed a nonempty value to verify failures overwrite the out parameter.
        result = CronExpression.Daily;
        return api switch {
            ParsingApi.String => CronExpression.TryParse(text, out result),
            ParsingApi.CharSpan => CronExpression.TryParse(text.AsSpan(), out result),
            ParsingApi.Utf8Span => CronExpression.TryParse(Encoding.UTF8.GetBytes(text), out result),
            ParsingApi.Parsable => TryParseViaParsable<CronExpression>(text, out result),
            ParsingApi.SpanParsable => TryParseViaSpanParsable<CronExpression>(text.AsSpan(), out result),
            ParsingApi.Utf8SpanParsable => TestHelpers.TryParseUtf8Helper(Encoding.UTF8.GetBytes(text), out result),
            _ => throw new ArgumentOutOfRangeException(nameof(api))
        };
    }

    private static CronExpression ParseUsing(ParsingApi api, string text) => api switch {
        ParsingApi.String => CronExpression.Parse(text),
        ParsingApi.CharSpan => CronExpression.Parse(text.AsSpan()),
        ParsingApi.Utf8Span => CronExpression.Parse(Encoding.UTF8.GetBytes(text)),
        ParsingApi.Parsable => TestHelpers.ParseHelper<CronExpression>(text),
        ParsingApi.SpanParsable => TestHelpers.ParseSpanHelper<CronExpression>(text),
        ParsingApi.Utf8SpanParsable => TestHelpers.ParseUtf8Helper<CronExpression>(text),
        _ => throw new ArgumentOutOfRangeException(nameof(api))
    };

    private static bool TryParseViaParsable<T>(string text, out T result) where T : IParsable<T>
        => T.TryParse(text, System.Globalization.CultureInfo.InvariantCulture, out result!);

    private static bool TryParseViaSpanParsable<T>(ReadOnlySpan<char> text, out T result) where T : ISpanParsable<T>
        => T.TryParse(text, System.Globalization.CultureInfo.InvariantCulture, out result!);

    [Fact]
    [Trait("Category", "Validation")]
    public void TryParse_NullString_ShouldReturnFalse() {
        bool isValid = CronExpression.TryParse((string?)null, out var cron);

        Assert.False(isValid);
        Assert.Equal(CronExpression.Empty, cron);
    }

    [Fact]
    [Trait("Category", "Performance")]
    public void TryParse_Utf8ByteSpan_ShouldParseCorrectly() {
        string cronStr = "0 0 12 * * ?";
        byte[] utf8Bytes = Encoding.UTF8.GetBytes(cronStr);
        ReadOnlySpan<byte> span = utf8Bytes;

        bool isValid = CronExpression.TryParse(span, out var cron);

        Assert.True(isValid);
        Assert.Equal(cronStr, cron.Value);
    }

    [Fact]
    [Trait("Category", "Performance")]
    public void Parse_CharSpan_ShouldParseCorrectly() {
        ReadOnlySpan<char> span = "*/5 * * * *".AsSpan();
        CronExpression cron = CronExpression.Parse(span);
        Assert.Equal("*/5 * * * *", cron.Value);
    }

    [Fact]
    [Trait("Category", "Core")]
    public void Equals_SameExpressions_ShouldReturnTrue_EvenWithCaseDifference() {
        CronExpression cron1 = CronExpression.Parse("0 0 * * MON");
        CronExpression cron2 = CronExpression.Parse("0 0 * * mon");

        Assert.True(cron1.Equals(cron2));
        Assert.Equal(cron1.GetHashCode(), cron2.GetHashCode());
        Assert.True(cron1 == cron2);
    }

    [Fact]
    [Trait("Category", "Core")]
    public void ImplicitCastToString_ShouldReturnUnderlyingValue() {
        var cron = CronExpression.Daily;
        string strValue = cron;

        Assert.Equal("0 0 * * *", strValue);
    }

    [Fact]
    [Trait("Category", "Core")]
    public void ExplicitCastFromString_ShouldParseCorrectly() {
        CronExpression cron = (CronExpression)"0 12 * * *";
        Assert.Equal("0 12 * * *", cron.Value);
    }

    [Fact]
    [Trait("Category", "Core")]
    public void FactoryConstants_ShouldHaveCorrectExpectedValues() {
        Assert.Equal("* * * * *", CronExpression.Minutely.Value);
        Assert.Equal("0 * * * *", CronExpression.Hourly.Value);
        Assert.Equal("0 0 * * *", CronExpression.Daily.Value);
        Assert.Equal("0 0 * * 0", CronExpression.Weekly.Value);
        Assert.Equal("0 0 1 * *", CronExpression.Monthly.Value);
        Assert.Equal("0 0 1 1 *", CronExpression.Yearly.Value);
    }

    [Fact]
    [Trait("Category", "Serialization")]
    public void JsonSerialize_ShouldWriteAsStringValue() {
        var cron = CronExpression.Daily;
        JsonSerializerOptions options = new();

        string json = JsonSerializer.Serialize(cron, options);

        Assert.Equal("\"0 0 * * *\"", json);
    }

    [Fact]
    [Trait("Category", "Serialization")]
    public void JsonDeserialize_ValidString_ShouldReturnCronExpression() {
        string json = "\"*/5 * * * *\"";
        var cron = JsonSerializer.Deserialize<CronExpression>(json);

        Assert.Equal("*/5 * * * *", cron.Value);
    }

    [Fact]
    [Trait("Category", "Serialization")]
    public void JsonDeserialize_InvalidString_ShouldThrowJsonException() {
        string json = "\"99 99 99 99 99\"";
        var ex = Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<CronExpression>(json));

        Assert.Contains("not a valid CronExpression", ex.Message);
    }

    [Theory]
    [Trait("Category", "Serialization")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("*abc * * * *")]
    [InlineData("*/0 * * * *")]
    [InlineData("99-100 * * * *")]
    public void JsonDeserialize_InvalidExpression_ShouldRejectValuesAndDictionaryKeys(string invalidCron) {
        string jsonString = JsonSerializer.Serialize(invalidCron);

        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<CronExpression>(jsonString));
        Assert.Throws<JsonException>(() =>
            JsonSerializer.Deserialize<Dictionary<CronExpression, int>>("{" + jsonString + ":1}"));
    }

    [Theory]
    [Trait("Category", "Serialization")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("*abc * * * *")]
    [InlineData("*/0 * * * *")]
    [InlineData("99-100 * * * *")]
    public void TypeConverter_InvalidExpression_ShouldThrowFormatException(string invalidCron) {
        var converter = TypeDescriptor.GetConverter(typeof(CronExpression));

        Assert.Throws<FormatException>(() => converter.ConvertFrom(invalidCron));
    }

    [Fact]
    [Trait("Category", "Serialization")]
    public void TypeConverter_CanConvertFromString_ShouldReturnTrue() {
        var converter = TypeDescriptor.GetConverter(typeof(CronExpression));

        Assert.True(converter.CanConvertFrom(typeof(string)));

        var result = converter.ConvertFrom("0 0 * * *");
        Assert.IsType<CronExpression>(result);
        Assert.Equal("0 0 * * *", ((CronExpression)result).Value);
    }

    [Fact]
    [Trait("Category", "Serialization")]
    public void TypeConverter_CanConvertToString_ShouldReturnTrue() {
        var converter = TypeDescriptor.GetConverter(typeof(CronExpression));
        var cron = CronExpression.Weekly;

        Assert.True(converter.CanConvertTo(typeof(string)));

        var result = converter.ConvertTo(cron, typeof(string));
        Assert.IsType<string>(result);
        Assert.Equal("0 0 * * 0", result);
    }
}
