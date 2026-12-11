namespace Wiaoj.Http.Tests.Unit;

public sealed class FetchMetadataHeaderReaderTests {
    private static HttpInputLimits Unlimited => HttpInputLimits.Unlimited;

    [Theory]
    [InlineData("none", FetchSite.None)]
    [InlineData("same-origin", FetchSite.SameOrigin)]
    [InlineData("same-site", FetchSite.SameSite)]
    [InlineData("cross-site", FetchSite.CrossSite)]
    public void Site_maps_known_relationships(string input, FetchSite expected) =>
        AssertValue(expected, FetchMetadataHeaderReader.ReadSite([input], Unlimited));

    [Theory]
    [InlineData("same-origin", FetchMode.SameOrigin)]
    [InlineData("cors", FetchMode.Cors)]
    [InlineData("no-cors", FetchMode.NoCors)]
    [InlineData("navigate", FetchMode.Navigate)]
    [InlineData("websocket", FetchMode.WebSocket)]
    [InlineData("webtransport", FetchMode.WebTransport)]
    public void Mode_maps_known_modes(string input, FetchMode expected) =>
        AssertValue(expected, FetchMetadataHeaderReader.ReadMode([input], Unlimited));

    [Theory]
    [InlineData("empty", FetchDestination.Empty)]
    [InlineData("audio", FetchDestination.Audio)]
    [InlineData("audioworklet", FetchDestination.AudioWorklet)]
    [InlineData("document", FetchDestination.Document)]
    [InlineData("embed", FetchDestination.Embed)]
    [InlineData("font", FetchDestination.Font)]
    [InlineData("frame", FetchDestination.Frame)]
    [InlineData("iframe", FetchDestination.Iframe)]
    [InlineData("image", FetchDestination.Image)]
    [InlineData("json", FetchDestination.Json)]
    [InlineData("manifest", FetchDestination.Manifest)]
    [InlineData("object", FetchDestination.Object)]
    [InlineData("paintworklet", FetchDestination.PaintWorklet)]
    [InlineData("report", FetchDestination.Report)]
    [InlineData("script", FetchDestination.Script)]
    [InlineData("serviceworker", FetchDestination.ServiceWorker)]
    [InlineData("sharedworker", FetchDestination.SharedWorker)]
    [InlineData("style", FetchDestination.Style)]
    [InlineData("text", FetchDestination.Text)]
    [InlineData("track", FetchDestination.Track)]
    [InlineData("video", FetchDestination.Video)]
    [InlineData("webidentity", FetchDestination.WebIdentity)]
    [InlineData("worker", FetchDestination.Worker)]
    [InlineData("xslt", FetchDestination.Xslt)]
    public void Destination_maps_known_destinations(string input, FetchDestination expected) =>
        AssertValue(expected, FetchMetadataHeaderReader.ReadDestination([input], Unlimited));

    [Theory]
    [InlineData("?1", true)]
    [InlineData("?0", false)]
    [InlineData(" \t?1\t ", true)]
    public void User_maps_both_wire_booleans_without_a_policy_decision(string input, bool expected) =>
        AssertValue(expected, FetchMetadataHeaderReader.ReadUser([input], Unlimited));

    [Fact]
    public void Outer_http_space_and_tab_are_accepted_for_all_token_fields() {
        AssertValue(FetchSite.SameOrigin, FetchMetadataHeaderReader.ReadSite([" \tsame-origin\t "], Unlimited));
        AssertValue(FetchMode.Navigate, FetchMetadataHeaderReader.ReadMode([" \tnavigate\t "], Unlimited));
        AssertValue(FetchDestination.Document, FetchMetadataHeaderReader.ReadDestination([" \tdocument\t "], Unlimited));
    }

    [Fact]
    public void Absent_is_not_present_empty_for_any_reader() {
        AssertWithoutValue(FetchMetadataHeaderReader.ReadSite(null, Unlimited), typeof(HttpAbsent));
        AssertWithoutValue(FetchMetadataHeaderReader.ReadMode(null, Unlimited), typeof(HttpAbsent));
        AssertWithoutValue(FetchMetadataHeaderReader.ReadDestination(null, Unlimited), typeof(HttpAbsent));
        AssertWithoutValue(FetchMetadataHeaderReader.ReadUser(null, Unlimited), typeof(HttpAbsent));
        AssertCases([], typeof(HttpInvalid));
        AssertCases([null], typeof(HttpInvalid));
        AssertCases([""], typeof(HttpInvalid));
        AssertCases([" \t "], typeof(HttpInvalid));
    }

    [Theory]
    [InlineData("new-token")]
    [InlineData("foo:bar/baz")]
    [InlineData("*")]
    [InlineData("*9")]
    [InlineData("a!#$%&'*+-.^_\u0060|~:/$0Z")]
    public void Valid_unrecognized_structured_tokens_are_unsupported(string input) {
        AssertWithoutValue(FetchMetadataHeaderReader.ReadSite([input], Unlimited), typeof(HttpUnsupported));
        AssertWithoutValue(FetchMetadataHeaderReader.ReadMode([input], Unlimited), typeof(HttpUnsupported));
        AssertWithoutValue(FetchMetadataHeaderReader.ReadDestination([input], Unlimited), typeof(HttpUnsupported));
        AssertWithoutValue(FetchMetadataHeaderReader.ReadUser([input], Unlimited), typeof(HttpInvalid));
    }

    [Fact]
    public void The_token_vocabulary_is_case_sensitive_and_specific_to_its_field() {
        AssertWithoutValue(FetchMetadataHeaderReader.ReadSite(["Same-Origin"], Unlimited), typeof(HttpUnsupported));
        AssertWithoutValue(FetchMetadataHeaderReader.ReadMode(["CORS"], Unlimited), typeof(HttpUnsupported));
        AssertWithoutValue(FetchMetadataHeaderReader.ReadDestination(["IMAGE"], Unlimited), typeof(HttpUnsupported));
        AssertWithoutValue(FetchMetadataHeaderReader.ReadSite(["navigate"], Unlimited), typeof(HttpUnsupported));
        AssertWithoutValue(FetchMetadataHeaderReader.ReadMode(["same-site"], Unlimited), typeof(HttpUnsupported));
        AssertWithoutValue(FetchMetadataHeaderReader.ReadDestination(["navigate"], Unlimited), typeof(HttpUnsupported));
    }

    [Theory]
    [InlineData("9token")]
    [InlineData("_token")]
    [InlineData("/token")]
    [InlineData("a=b")]
    [InlineData("a@b")]
    [InlineData("(token)")]
    [InlineData("\"token\"")]
    [InlineData("token;x=1")]
    [InlineData("token token")]
    [InlineData("token\ttoken")]
    [InlineData("token, token")]
    [InlineData("token,")]
    [InlineData(",token")]
    [InlineData("token\u00a0")]
    [InlineData("tökén")]
    [InlineData("token\r\n")]
    [InlineData("token\n")]
    [InlineData("token\u0000")]
    public void Malformed_structured_values_are_invalid_for_all_fields(string input) =>
        AssertCases([input], typeof(HttpInvalid));

    [Theory]
    [InlineData("true")]
    [InlineData("1")]
    [InlineData("?")]
    [InlineData("?2")]
    [InlineData("?01")]
    [InlineData("?1;x=1")]
    [InlineData("?1, ?0")]
    [InlineData("\"?1\"")]
    [InlineData("? 1")]
    public void User_rejects_other_types_parameters_and_lists(string input) =>
        AssertWithoutValue(FetchMetadataHeaderReader.ReadUser([input], Unlimited), typeof(HttpInvalid));

    [Fact]
    public void Two_physical_field_lines_never_use_first_or_last_value() {
        AssertWithoutValue(FetchMetadataHeaderReader.ReadSite(["none", "none"], Unlimited), typeof(HttpInvalid));
        AssertWithoutValue(FetchMetadataHeaderReader.ReadMode(["cors", "navigate"], Unlimited), typeof(HttpInvalid));
        AssertWithoutValue(FetchMetadataHeaderReader.ReadDestination(["", "image"], Unlimited), typeof(HttpInvalid));
        AssertWithoutValue(FetchMetadataHeaderReader.ReadUser(["?0", ""], Unlimited), typeof(HttpInvalid));
    }

    [Fact]
    public void Limits_count_raw_characters_and_field_lines_before_parsing() {
        AssertValue(FetchSite.None, FetchMetadataHeaderReader.ReadSite([" none "], new(6, 1)));
        AssertWithoutValue(FetchMetadataHeaderReader.ReadSite([" none "], new(5, 1)), typeof(HttpLimitExceeded));
        AssertWithoutValue(FetchMetadataHeaderReader.ReadSite(["none", "none"], new(8, 1)), typeof(HttpLimitExceeded));
        AssertWithoutValue(FetchMetadataHeaderReader.ReadSite(["none", "none"], new(8, 2)), typeof(HttpInvalid));
        AssertWithoutValue(FetchMetadataHeaderReader.ReadMode(["bad", ","], new(3, 2)), typeof(HttpLimitExceeded));
        AssertWithoutValue(FetchMetadataHeaderReader.ReadDestination([null], new(0, 0)), typeof(HttpLimitExceeded));
        AssertWithoutValue(FetchMetadataHeaderReader.ReadUser(["?1"], new(2, 0)), typeof(HttpLimitExceeded));
        AssertWithoutValue(FetchMetadataHeaderReader.ReadUser(null, new(0, 0)), typeof(HttpAbsent));
    }

    [Fact]
    public void Omitted_and_null_limits_use_the_same_union_contract() {
        AssertValue(FetchSite.None, FetchMetadataHeaderReader.ReadSite(["none"]));
        AssertValue(FetchMode.Cors, FetchMetadataHeaderReader.ReadMode(["cors"], null));
        AssertValue(FetchDestination.Empty, FetchMetadataHeaderReader.ReadDestination(["empty"], null));
        var user = FetchMetadataHeaderReader.ReadUser(["?0"], null);
        Assert.True(user is HttpSuccess<bool>(false));
        Assert.True(FetchMetadataHeaderReader.ReadUser(null) is HttpAbsent);
        Assert.True(default(HttpResult<bool>) is null);
    }

    [Fact]
    public void Bounded_readers_stop_enumeration_when_the_first_excess_line_is_seen() {
        Assert.True(FetchMetadataHeaderReader.ReadSite(Lines(), new(4, 1)) is HttpLimitExceeded);
        Assert.True(FetchMetadataHeaderReader.ReadMode(Lines(), new(4, 1)) is HttpLimitExceeded);
        Assert.True(FetchMetadataHeaderReader.ReadDestination(Lines(), new(4, 1)) is HttpLimitExceeded);
        Assert.True(FetchMetadataHeaderReader.ReadUser(Lines(), new(4, 1)) is HttpLimitExceeded);

        static IEnumerable<string> Lines() {
            yield return "none";
            yield return "";
            throw new InvalidOperationException("Enumeration must stop at the exceeded field-line limit.");
        }
    }

    private static void AssertCases(string?[] lines, Type expected) {
        AssertWithoutValue(FetchMetadataHeaderReader.ReadSite(lines, Unlimited), expected);
        AssertWithoutValue(FetchMetadataHeaderReader.ReadMode(lines, Unlimited), expected);
        AssertWithoutValue(FetchMetadataHeaderReader.ReadDestination(lines, Unlimited), expected);
        AssertWithoutValue(FetchMetadataHeaderReader.ReadUser(lines, Unlimited), expected);
    }

    private static void AssertValue<T>(T expected, HttpResult<T> result) where T : struct {
        Assert.True(result is HttpSuccess<T>);
        Assert.True(result.IsSuccess);
        Assert.True(result.TryGetValue(out T actual));
        Assert.Equal(expected, actual);
        Assert.Equal(expected, result.Value);
    }

    private static void AssertWithoutValue<T>(HttpResult<T> result, Type expectedCase) where T : struct {
        Assert.Equal(expectedCase, result switch {
            HttpAbsent => typeof(HttpAbsent),
            HttpInvalid => typeof(HttpInvalid),
            HttpUnsupported => typeof(HttpUnsupported),
            HttpLimitExceeded => typeof(HttpLimitExceeded),
            _ => throw new InvalidOperationException("Unexpected result case.")
        });
        Assert.False(result.IsSuccess);
        Assert.False(result.TryGetValue(out _));
        Assert.Throws<InvalidOperationException>(() => result.Value);
    }
}
