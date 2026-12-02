namespace Wiaoj.Http.Tests.Unit;

public sealed class HttpRequestHeadersWritingTests {
    [Fact]
    public void Client_writers_replace_supported_headers_preserve_unrelated_and_remove_absent_conditions() {
        using var request = new HttpRequestMessage();
        request.Headers.Add("X-Keep", "yes"); request.Headers.AcceptLanguage.ParseAdd("de");
        request.Headers.SetAcceptLanguage(AcceptLanguageValue.Create(new AcceptLanguagePreference(LanguageTag.Parse("tr"), new(500))));
        Assert.Equal("tr;q=0.5", request.Headers.NonValidated["Accept-Language"].ToString());
        Assert.Equal(.5, Assert.Single(request.Headers.AcceptLanguage).Quality);
        request.Headers.SetIfMatch(EntityTagCondition.Any);
        request.Headers.SetIfNoneMatch(EntityTagCondition.Of(EntityTag.Weak("a,b"), EntityTag.Strong("")));
        Assert.Equal("*", request.Headers.IfMatch.ToString());
        Assert.Equal(2, request.Headers.IfNoneMatch.Count);
        var set = RequestPreconditionSet.Empty.WithIfModifiedSince(DateTimeOffset.UnixEpoch).WithIfUnmodifiedSince(DateTimeOffset.UnixEpoch);
        request.Headers.SetPreconditions(set);
        Assert.False(request.Headers.Contains("If-Match")); Assert.False(request.Headers.Contains("If-None-Match"));
        Assert.Equal(DateTimeOffset.UnixEpoch, request.Headers.IfModifiedSince); Assert.Equal(DateTimeOffset.UnixEpoch, request.Headers.IfUnmodifiedSince);
        request.Headers.SetPreconditions(default);
        Assert.False(request.Headers.Contains("If-Modified-Since")); Assert.False(request.Headers.Contains("If-Unmodified-Since"));
        Assert.Equal("yes", Assert.Single(request.Headers.GetValues("X-Keep")));
    }
    [Fact]
    public void Null_input_does_not_mutate_client_headers() {
        using var request = new HttpRequestMessage(); request.Headers.TryAddWithoutValidation("If-Match", "\"old\"");
        string before = request.Headers.ToString();
        Assert.Throws<ArgumentNullException>(() => request.Headers.SetIfMatch(null!));
        Assert.Throws<ArgumentNullException>(() => request.Headers.SetIfNoneMatch(null!));
        Assert.Throws<ArgumentNullException>(() => request.Headers.SetAcceptLanguage(null!));
        Assert.Equal(before, request.Headers.ToString());
        Assert.Throws<ArgumentNullException>(() => HttpRequestHeadersExtensions.SetPreconditions(null!, default));
        Assert.Throws<ArgumentNullException>(() => HttpRequestHeadersExtensions.SetAcceptLanguage(null!, AcceptLanguageValue.Create(AcceptLanguagePreference.Wildcard())));
        Assert.Throws<ArgumentNullException>(() => HttpRequestHeadersExtensions.SetIfMatch(null!, EntityTagCondition.Any));
        Assert.Throws<ArgumentNullException>(() => HttpRequestHeadersExtensions.SetIfNoneMatch(null!, EntityTagCondition.Any));
    }
}
