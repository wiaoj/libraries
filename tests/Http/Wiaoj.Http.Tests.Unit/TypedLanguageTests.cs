using System.Globalization;
using Wiaoj.Primitives;

namespace Wiaoj.Http.Tests.Unit;

public sealed class TypedLanguageTests {
    [Theory]
    [InlineData(0, "0")]
    [InlineData(1, "0.001")]
    [InlineData(10, "0.01")]
    [InlineData(100, "0.1")]
    [InlineData(101, "0.101")]
    [InlineData(990, "0.99")]
    [InlineData(999, "0.999")]
    [InlineData(1000, "1")]
    public void Quality_has_exact_canonical_representation(int thousandths, string expected) {
        var quality = new HttpQuality(thousandths);
        Assert.Equal(expected, quality.ToString());
        Assert.Equal(expected.Length, quality.GetFormattedLength());
        Assert.Equal(quality, HttpQuality.FromDouble(thousandths / 1000d));
        Assert.Equal(quality, HttpQuality.FromDecimal(thousandths / 1000m));
        char[] exact = new char[expected.Length];
        Assert.True(quality.TryFormat(exact, out int written)); Assert.Equal(expected.Length, written); Assert.Equal(expected, new(exact));
    }
    [Fact]
    public void Every_quality_round_trips_without_rounding_and_never_partially_writes() {
        var tag = LanguageTag.Parse("tr-TR");
        for(int i = 0; i <= 1000; i++) {
            var quality = new HttpQuality(i);
            Assert.Equal(quality, HttpQuality.FromPercentage(Percentage.FromDouble(i / 1000d)));
            Assert.Equal(quality, HttpQuality.FromPercentage(quality.ToPercentage()));
            Assert.Equal(i / 1000d, double.Parse(quality.ToString(), CultureInfo.InvariantCulture));
            var preference = new AcceptLanguagePreference(tag, quality);
            var header = AcceptLanguageValue.Create(preference);
            var parsed = Assert.Single(AcceptLanguageHeader.Parse(header.ToString()));
            Assert.Equal("tr-TR", parsed.Range); Assert.Equal(i / 1000d, parsed.Quality);
            for(int size = 0; size < header.GetFormattedLength(); size++) {
                char[] shortBuffer = Enumerable.Repeat('!', size).ToArray();
                Assert.False(header.TryFormat(shortBuffer, out int written)); Assert.Equal(0, written); Assert.All(shortBuffer, c => Assert.Equal('!', c));
                Assert.False(preference.TryFormat(shortBuffer, out written)); Assert.Equal(0, written); Assert.All(shortBuffer, c => Assert.Equal('!', c));
            }
            for(int size = 0; size < quality.GetFormattedLength(); size++) {
                char[] shortBuffer = Enumerable.Repeat('!', size).ToArray();
                Assert.False(quality.TryFormat(shortBuffer, out int written)); Assert.Equal(0, written); Assert.All(shortBuffer, c => Assert.Equal('!', c));
            }
        }
    }
    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    [InlineData(-.001)]
    [InlineData(1.001)]
    [InlineData(.0001)]
    [InlineData(.9999)]
    public void Invalid_or_overprecise_floating_weights_are_rejected(double value) => Assert.Throws<ArgumentOutOfRangeException>(() => HttpQuality.FromDouble(value));

    [Fact]
    public void Construction_rejects_invalid_weights_defaults_empty_lists_and_output_limits() {
        Assert.Throws<ArgumentOutOfRangeException>(() => new HttpQuality(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new HttpQuality(1001));
        Assert.Throws<ArgumentOutOfRangeException>(() => HttpQuality.FromDecimal(.0001m));
        Assert.Throws<ArgumentOutOfRangeException>(() => HttpQuality.FromPercentage(Percentage.FromDouble(.12345)));
        Assert.Equal(HttpQuality.One, HttpQuality.FromPercentage(Percentage.Full));
        Assert.Equal(HttpQuality.Zero, HttpQuality.FromPercentage(Percentage.Zero));
        Assert.Throws<ArgumentOutOfRangeException>(() => HttpQuality.FromDecimal(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => HttpQuality.FromDecimal(2));
        Assert.Throws<ArgumentOutOfRangeException>(() => HttpQuality.FromDouble(.1 + .2));
        Assert.Throws<ArgumentOutOfRangeException>(() => HttpQuality.FromDouble(double.Epsilon));
        Assert.Equal(HttpQuality.Zero, HttpQuality.FromDouble(-0d));
        Assert.Throws<ArgumentException>(() => new AcceptLanguagePreference(default));
        Assert.Throws<InvalidOperationException>(() => default(AcceptLanguagePreference).ToString());
        Assert.False(default(AcceptLanguagePreference).TryFormat([], out int written)); Assert.Equal(0, written);
        Assert.Throws<ArgumentException>(() => AcceptLanguageValue.Create());
        Assert.Throws<ArgumentException>(() => AcceptLanguageValue.Create(default(AcceptLanguagePreference)));
        var en = new AcceptLanguagePreference(LanguageTag.Parse("en"));
        Assert.Equal("en", AcceptLanguageValue.Create(new HttpInputLimits(2, 1), en).ToString());
        Assert.Throws<ArgumentException>(() => AcceptLanguageValue.Create(new HttpInputLimits(1, 1), en));
        Assert.Throws<ArgumentException>(() => AcceptLanguageValue.Create(new HttpInputLimits(2, 0), en));
        Assert.Throws<ArgumentNullException>(() => AcceptLanguageValue.Create(null!, en));
        Assert.False(LanguageTag.TryParse("en\r\nInjected: yes", out _));
    }
    [Fact]
    public void Sorting_is_stable_copies_input_and_preserves_duplicates_exclusions_and_wildcard() {
        AcceptLanguagePreference[] preferences = [new(LanguageTag.Parse("en"), new(500)), new(LanguageTag.Parse("tr")), new(LanguageTag.Parse("de"), new(500)), AcceptLanguagePreference.Wildcard(new(0)), new(LanguageTag.Parse("en"), new(500))];
        var header = AcceptLanguageValue.Create(preferences);
        preferences[0] = default;
        Assert.Equal("tr, en;q=0.5, de;q=0.5, en;q=0.5, *;q=0", header.ToString());
        Assert.Equal(5, header.Count); Assert.True(header[^1].IsWildcard); Assert.False(header[0].IsWildcard);
        Assert.Equal(header.Select(p => p.Range), AcceptLanguageHeader.Parse(header.ToString()).Select(p => p.Range));
        Assert.True(AcceptLanguagePreference.Wildcard().IsWildcard);
        Assert.Equal("*", AcceptLanguagePreference.Wildcard().ToString());
        Assert.Equal(5, ((System.Collections.IEnumerable)header).Cast<object>().Count());
    }
    [Fact]
    public void Large_lists_sort_with_stable_ties_through_pooled_storage() {
        AcceptLanguagePreference[] preferences = Enumerable.Range(0, 200).Select(i => new AcceptLanguagePreference(LanguageTag.Parse(i % 2 == 0 ? "tr" : "en"), new(i % 11 * 100))).ToArray();
        var header = AcceptLanguageValue.Create(preferences);
        var expected = preferences.OrderByDescending(p => p.Quality.Thousandths).ToArray();
        Assert.Equal(expected.Select(p => p.ToString()), header.Select(p => p.ToString()));
        Assert.Equal(expected.Select(p => p.Range), AcceptLanguageHeader.Parse(header.ToString()).Select(p => p.Range));
    }
    [Fact]
    public void Supported_long_tag_and_q_zero_negotiation_round_trip() {
        var language = LanguageTag.Parse("en-Latn-US-variant1-u-ca-gregory-ab");
        Assert.Equal(35, language.Value.Length);
        var header = AcceptLanguageValue.Create(new AcceptLanguagePreference(language), new AcceptLanguagePreference(LanguageTag.Parse("tr"), HttpQuality.Zero), AcceptLanguagePreference.Wildcard(new(100)));
        var ranges = AcceptLanguageHeader.Parse(header.ToString());
        Assert.Equal(language.Value, ranges[0].Range);
        Assert.Equal(0, ranges[^1].Quality);
    }
    [Fact]
    public void Formatting_is_culture_independent_and_does_not_allocate_when_warm() {
        var old = CultureInfo.CurrentCulture;
        try {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("tr-TR");
            var header = AcceptLanguageValue.Create(new AcceptLanguagePreference(LanguageTag.Parse("en"), new(123)));
            Assert.Equal("en;q=0.123", header.ToString());
            Span<char> buffer = stackalloc char[32];
            for(int i = 0; i < 1000; i++) header.TryFormat(buffer, out _);
            long before = GC.GetAllocatedBytesForCurrentThread();
            for(int i = 0; i < 1000; i++) header.TryFormat(buffer, out _);
            Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
        } finally { CultureInfo.CurrentCulture = old; }
    }
}
