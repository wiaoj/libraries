namespace Wiaoj.Http.Tests.Unit;

public sealed class EntityTagTests {
    [Theory]
    [InlineData(null, "\"v1\"", false)]
    [InlineData("\t* ", "W/\"v1\"", true)]
    [InlineData("*", "invalid", false)]
    [InlineData("*", null, false)]
    [InlineData("*, \"other\"", "\"v1\"", false)]
    [InlineData("\"v1\"", "W/\"v1\"", true)]
    [InlineData("W/\"v1\"", "\"v1\"", true)]
    [InlineData("w/\"v1\"", "\"v1\"", false)]
    [InlineData("\"v1\"", "w/\"v1\"", false)]
    [InlineData("\"V1\"", "W/\"v1\"", false)]
    [InlineData(", invalid, W/\"old,tag\", \"new,tag\",", " W/\"new,tag\"\t", true)]
    [InlineData("W/\"\"", "\"\"", true)]
    [InlineData("\"a b\"", "\"a b\"", false)]
    public void Raw_if_none_match_preserves_strict_weak_matching(string? condition, string? current, bool expected) {
        Assert.Equal(expected, EntityTag.MatchesIfNoneMatch(condition, current));
    }

    [Theory]
    [InlineData("\"abc\"", "abc", false)]
    [InlineData("W/\"abc\"", "abc", true)]
    [InlineData(" \tW/\"abc\" \t", "abc", true)]
    [InlineData("\"a,b\"", "a,b", false)]
    [InlineData("\"a\\b\"", "a\\b", false)]
    [InlineData("\"!#~\u0080\u00ff\"", "!#~\u0080\u00ff", false)]
    public void Parses_and_round_trips(string input, string opaque, bool weak) {
        Assert.True(EntityTag.TryParse(input, out var tag));
        Assert.Equal(opaque, tag.OpaqueTag);
        Assert.Equal(weak, tag.IsWeak);
        Assert.Equal(weak ? EntityTag.Weak(opaque) : EntityTag.Strong(opaque), tag);
        Assert.True(EntityTag.TryParse(tag.ToString(), out var parsed));
        Assert.Equal(tag, parsed);
        Assert.Equal(tag.GetHashCode(), parsed.GetHashCode());
    }

    [Theory]
    [InlineData(null)] [InlineData("")] [InlineData(" ")]
    [InlineData("abc")] [InlineData("W/abc")] [InlineData("*")]
    [InlineData("\"a b\"")] [InlineData("\"a\tb\"")]
    [InlineData("\"a\r\nb\"")] [InlineData("\"a\u007fb\"")]
    [InlineData("\"a\"b\"")] [InlineData("W/ \"abc\"")]
    [InlineData("\"abc")] [InlineData("abc\"")]
    public void Invalid_input_resets_out(string? input) {
        var tag = EntityTag.Strong("before");
        Assert.False(EntityTag.TryParse(input, out tag));
        Assert.Equal(default, tag);
    }

    [Theory]
    [InlineData(0, true)] [InlineData(1, true)] [InlineData(128, true)] [InlineData(129, false)]
    public void Opaque_length_boundary(int length, bool accepted) {
        string opaque = new('a', length);
        Assert.Equal(accepted, EntityTag.TryParse($"\"{opaque}\"", out _));
        if(accepted) {
            Assert.Equal(opaque, EntityTag.Strong(opaque).OpaqueTag);
            Assert.Equal(opaque, EntityTag.Weak(opaque).OpaqueTag);
        } else {
            Assert.Throws<ArgumentException>(() => EntityTag.Strong(opaque));
            Assert.Throws<ArgumentException>(() => EntityTag.Weak(opaque));
        }
    }

    [Theory]
    [InlineData("a b")] [InlineData("a\"b")]
    [InlineData("a\0b")] [InlineData("a\r\nb")] [InlineData("a\u007fb")]
    public void Factories_reject_invalid_values(string opaque) {
        Assert.Throws<ArgumentException>(() => EntityTag.Strong(opaque));
        Assert.Throws<ArgumentException>(() => EntityTag.Weak(opaque));
    }

    [Theory]
    [InlineData(false, false, true)] [InlineData(false, true, false)]
    [InlineData(true, false, false)] [InlineData(true, true, false)]
    public void Comparison_distinguishes_strength_from_value_equality(bool weakA, bool weakB, bool strongMatch) {
        var a = weakA ? EntityTag.Weak("x") : EntityTag.Strong("x");
        var b = weakB ? EntityTag.Weak("x") : EntityTag.Strong("x");
        Assert.True(a.WeaklyMatches(b));
        Assert.Equal(strongMatch, a.StronglyMatches(b));
        Assert.Equal(weakA == weakB, a.Equals(b));
        Assert.Equal(weakA == weakB, a.Equals((object)b));
        Assert.False(a.WeaklyMatches(EntityTag.Strong("X")));
        Assert.False(a.StronglyMatches(EntityTag.Strong("different")));
        Assert.False(a.Equals(null));
        Assert.False(a.Equals("x"));
    }

    [Theory]
    [InlineData(null, "")]
    [InlineData("", "")]
    [InlineData("*", "")]
    [InlineData(" , garbage, , ", "")]
    [InlineData("\"a\", W/\"b\", \"c,d\", garbage, \"e\"", "a|b|c,d|e")]
    [InlineData("\"a\",\"a\"", "a|a")]
    [InlineData("\"a\", \"unterminated", "a")]
    public void List_parser_handles_quotes_invalid_members_and_duplicates(string? input, string expected) {
        var tags = EntityTag.ParseList(input);
        Assert.Equal(expected.Length == 0 ? [] : expected.Split('|'), tags.Select(x => x.OpaqueTag));
    }

    [Theory]
    [InlineData(null, false)] [InlineData(" * ", true)] [InlineData("*", true)]
    [InlineData("\"*\"", false)] [InlineData("*, \"a\"", false)]
    public void Wildcard_is_a_whole_condition(string? input, bool expected)
        => Assert.Equal(expected, EntityTag.IsAny(input));

    [Fact]
    public void Any_weak_match_handles_empty_miss_and_weak_hit() {
        var current = EntityTag.Strong("b");
        Assert.False(EntityTag.AnyWeaklyMatches([], current));
        Assert.False(EntityTag.AnyWeaklyMatches(EntityTag.ParseList("\"a\""), current));
        Assert.True(EntityTag.AnyWeaklyMatches(EntityTag.ParseList("\"a\", W/\"b\""), current));
    }

    [Fact]
    public void Every_single_byte_opaque_character_has_stable_round_trip_or_rejection() {
        for(int value = 0; value <= 255; value++) {
            string opaque = ((char)value).ToString();
            bool valid = value >= 33 && value != 34 && value != 127;
            Assert.Equal(valid, EntityTag.TryParse($"\"{opaque}\"", out var tag));
            if(valid) Assert.Equal(opaque, tag.OpaqueTag);
        }
    }
}
