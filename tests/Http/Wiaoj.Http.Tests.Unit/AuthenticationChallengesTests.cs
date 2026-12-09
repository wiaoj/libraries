namespace Wiaoj.Http.Tests.Unit;

public sealed class AuthenticationChallengesTests {
    [Fact]
    public void Single_string_and_multiline_readers_share_limits_and_failure_without_partial_values() {
        const string field = "Bearer realm=\"one,two\", Negotiate AZ-_/+==";
        var limits = new HttpInputLimits(field.Length, 2);
        Assert.True(AuthenticationChallenges.TryParse(field, out var parsed, limits));
        Assert.Equal(2, parsed.Count);
        Assert.Equal("AZ-_/+==", parsed[1].Token68);
        Assert.Equal(parsed.Select(c => c.Scheme), AuthenticationChallenges.Parse(field, limits).Select(c => c.Scheme));
        Assert.True(AuthenticationChallenges.TryParse(new[] { field }, out var lines, limits));
        Assert.Equal(parsed.Select(c => c.Scheme), lines.Select(c => c.Scheme));
        foreach(var bounded in new[] { new HttpInputLimits(field.Length - 1, 2), new HttpInputLimits(field.Length, 1) }) {
            Assert.Equal(HttpReadStatus.LimitExceeded, AuthenticationChallenges.Read(field, bounded).Status);
            Assert.False(AuthenticationChallenges.TryParse(field, out var partial, bounded));
            Assert.Null(partial);
            Assert.False(AuthenticationChallenges.TryParse(new[] { field }, out partial, bounded));
            Assert.Null(partial);
        }
        Assert.False(AuthenticationChallenges.TryParse("Basic realm=\"open", out var malformed, limits));
        Assert.Null(malformed);
        Assert.False(AuthenticationChallenges.TryParse(new[] { "Basic realm=\"open", "close\"" }, out malformed, new(100, 10)));
        Assert.Null(malformed);
    }

    [Fact]
    public void Typed_null_means_absence_and_empty_is_present_for_each_overload() {
        string? absent = null;
        IEnumerable<string>? absentLines = null;
        Assert.Equal(HttpReadStatus.Absent, AuthenticationChallenges.Read(absent).Status);
        Assert.Equal(HttpReadStatus.Absent, AuthenticationChallenges.Read(absentLines).Status);
        Assert.False(AuthenticationChallenges.TryParse(absent, out var value));
        Assert.Null(value);
        Assert.False(AuthenticationChallenges.TryParse(absentLines, out value));
        Assert.Null(value);
        Assert.Empty(AuthenticationChallenges.Read("").Value);
        Assert.Empty(AuthenticationChallenges.Read(Array.Empty<string>()).Value);
        Assert.Empty(AuthenticationChallenges.Parse(""));
        Assert.Throws<FormatException>(() => AuthenticationChallenges.Parse(absent!));
        Assert.Throws<FormatException>(() => AuthenticationChallenges.Parse(absentLines!));
    }

    [Fact]
    public void Reads_mixed_and_repeated_schemes_without_moving_parameters() {
        Assert.True(AuthenticationChallenges.TryParse([
            "Basic realm=\"staff, tools\", Bearer realm=\"one\\\"two\\\\three\"",
            "scope=read, Negotiate AZ-_/+==",
            "Bearer, DPoP algs=\"ES256 PS256\""
        ], out IReadOnlyList<AuthenticationChallenge>? parsed));

        Assert.NotNull(parsed);
        Assert.Collection(parsed,
            c => {
                Assert.Equal("Basic", c.Scheme);
                Assert.Equal(new("realm", "staff, tools"), Assert.Single(c.Parameters));
            },
            c => {
                Assert.Equal("Bearer", c.Scheme);
                Assert.Equal([new("realm", "one\"two\\three"), new("scope", "read")], c.Parameters.ToArray());
            },
            c => {
                Assert.Equal("Negotiate", c.Scheme);
                Assert.Equal("AZ-_/+==", c.Token68);
                Assert.Empty(c.Parameters);
            },
            c => {
                Assert.Equal("Bearer", c.Scheme);
                Assert.Null(c.Token68);
                Assert.Empty(c.Parameters);
            },
            c => {
                Assert.Equal("DPoP", c.Scheme);
                Assert.Equal(new("algs", "ES256 PS256"), Assert.Single(c.Parameters));
            });
    }

    [Fact]
    public void Edits_only_matching_challenges_and_keeps_field_boundaries_and_spacing() {
        string[] original = [
            "Basic realm=\"first\", bEaReR alternate_hint=\"a\"  , Bearer realm=\"b\"",
            "scope=read, Bearer HINT = \"existing\", Negotiate abc==",
            "Bearer Abc==, Bearer"
        ];
        Assert.True(AuthenticationChallenges.TryAddParameter(original, "Bearer", "hint", "one\"two\\three", out string[]? edited));
        Assert.Equal([
            "Basic realm=\"first\", bEaReR alternate_hint=\"a\", hint=\"one\\\"two\\\\three\"  , Bearer realm=\"b\"",
            "scope=read, hint=\"one\\\"two\\\\three\", Bearer HINT = \"existing\", Negotiate abc==",
            "Bearer Abc==, Bearer hint=\"one\\\"two\\\\three\""
        ], edited);
        Assert.Equal("Basic realm=\"first\", bEaReR alternate_hint=\"a\"  , Bearer realm=\"b\"", original[0]);
    }

    [Fact]
    public void Appends_absent_scheme_but_does_not_reshape_token68_or_duplicate_names() {
        Assert.True(AuthenticationChallenges.TryAddParameter(["Basic realm=\"app\""], "Bearer", "hint", "v", out string[]? appended));
        Assert.Equal(["Basic realm=\"app\"", "Bearer hint=\"v\""], appended);
        Assert.True(AuthenticationChallenges.TryAddParameter(["Bearer abc==", "Bearer realm=\"one\", REALM=\"two\""], "Bearer", "hint", "v", out string[]? unchanged));
        Assert.Equal(["Bearer abc==", "Bearer realm=\"one\", REALM=\"two\""], unchanged);
    }

    [Theory]
    [InlineData("Basic realm=\"unterminated")]
    [InlineData("Basic realm=\"dangling\\")]
    [InlineData("Basic realm=\"closed\" unexpected")]
    [InlineData("Basic realm=two words")]
    [InlineData("Basic abc==, realm=staff")]
    [InlineData("=staff")]
    public void Rejects_malformed_framing_without_partial_results(string malformed) {
        string[] fields = ["Bearer realm=\"known\"", malformed];
        Assert.False(AuthenticationChallenges.TryParse(fields, out IReadOnlyList<AuthenticationChallenge>? parsed));
        Assert.Null(parsed);
        Assert.False(AuthenticationChallenges.TryAddParameter(fields, "Bearer", "hint", "v", out string[]? edited));
        Assert.Null(edited);
    }

    [Fact]
    public void Does_not_complete_an_open_quote_from_another_physical_field() {
        Assert.False(AuthenticationChallenges.TryParse(["Basic realm=\"open", "close\""], out _));
    }

    [Fact]
    public void Leading_empty_parameter_members_are_skipped_without_absorbing_a_bare_challenge() {
        const string field = "Basic , , realm=staff, Bare , DPoP algs=ES256";
        Assert.True(AuthenticationChallenges.TryParse([field], out IReadOnlyList<AuthenticationChallenge>? parsed));
        Assert.NotNull(parsed);
        Assert.Equal(["Basic", "Bare", "DPoP"], parsed.Select(c => c.Scheme).ToArray());
        Assert.Equal("staff", Assert.Single(parsed[0].Parameters).Value);
        Assert.Empty(parsed[1].Parameters);

        Assert.True(AuthenticationChallenges.TryAddParameter([field], "Basic", "hint", "new", out string[]? edited));
        Assert.Equal(["Basic , , realm=staff, hint=\"new\", Bare , DPoP algs=ES256"], edited);
    }

    [Fact]
    public void Repeated_list_separators_and_trailing_spaces_do_not_create_challenges() {
        Assert.True(AuthenticationChallenges.TryParse([" , , Basic realm=one, , ", ", nonce=two ,   "], out IReadOnlyList<AuthenticationChallenge>? parsed));
        Assert.NotNull(parsed);
        Assert.Equal(2, Assert.Single(parsed).Parameters.Count);
    }
}
