#nullable enable

namespace Wiaoj.Http.Tests.Unit;

public sealed class UsabilityTests {
    [Fact]
    public void Selection_success_pattern_narrows_language_and_default_or_null_is_never_successful() {
        var selection = LanguageCatalog.Create("en", "tr").Negotiate("tr");
        if(selection is HttpSuccess<string>(var language)) Assert.Equal("TR", language.ToUpperInvariant());
        else Assert.Fail("Expected a selected language.");

        Assert.False(default(HttpResult<string>).IsSuccess);
        Assert.Throws<ArgumentNullException>(() => new HttpSuccess<string>(null!));
        Assert.True(LanguageCatalog.Create("en").Negotiate("*;q=0") is HttpNotAcceptable);
    }

    [Fact]
    public void String_language_preferences_validate_and_keep_exact_quality_wildcards_and_exclusions() {
        var preferences = AcceptLanguage.Create(new AcceptLanguagePreference("TR-tr"),
            new AcceptLanguagePreference("en", new HttpQuality(123)), new AcceptLanguagePreference("*", HttpQuality.Zero));
        Assert.Equal("tr-TR, en;q=0.123, *;q=0", preferences.ToString());
        Assert.True(new AcceptLanguagePreference("*").IsWildcard);
        Assert.Equal(HttpQuality.Zero, new AcceptLanguagePreference("en", HttpQuality.Zero).Quality);
        Assert.Equal(new AcceptLanguagePreference(LanguageTag.Parse("en")).ToString(), new AcceptLanguagePreference("en").ToString());
        Assert.Throws<ArgumentNullException>(() => new AcceptLanguagePreference((string)null!));
        foreach(string invalid in new[] { "", "en_US", "en;q=1", "en\r\nInjected: true", "en-*" })
            Assert.Throws<FormatException>(() => new AcceptLanguagePreference(invalid));
    }

    [Fact]
    public void Entity_tag_operators_match_value_equality_and_retain_strength_and_default_distinctions() {
        EntityTag[] tags = [default, EntityTag.Strong(""), EntityTag.Weak(""), EntityTag.Strong("v1"), EntityTag.Weak("v1"), EntityTag.Strong("v1")];
        foreach(var left in tags) foreach(var right in tags) {
            Assert.Equal(left.Equals(right), left == right);
            Assert.Equal(!left.Equals(right), left != right);
        }
        Assert.True(EntityTag.Weak("v1").WeaklyMatches(EntityTag.Strong("v1")));
        Assert.False(EntityTag.Weak("v1").StronglyMatches(EntityTag.Strong("v1")));
        Assert.False(default(EntityTag).WeaklyMatches(default));
    }

    [Fact]
    public void Decoded_pair_reading_does_not_mislabel_arbitrary_enumeration_failures() {
        Assert.Throws<ArgumentException>(() => HttpQuery.ReadPairs(FailingPairs()));
        static IEnumerable<KeyValuePair<string, string?>> FailingPairs() {
            yield return new("ok", "one");
            throw new ArgumentException("caller failure");
        }
    }
}
