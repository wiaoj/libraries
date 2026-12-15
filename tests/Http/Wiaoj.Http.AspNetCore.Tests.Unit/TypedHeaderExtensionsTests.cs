using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;

namespace Wiaoj.Http.AspNetCore.Tests.Unit;

public sealed class TypedHeaderExtensionsTests {
    [Fact]
    public void Set_replaces_append_preserves_and_empty_values_remove_defined_headers() {
        IHeaderDictionary headers = new HeaderDictionary(); headers["X-Keep"] = "yes";
        headers.SetEntityTag(EntityTag.Weak("v1")); Assert.Equal("W/\"v1\"", headers.ETag.ToString());
        headers.SetCacheControl(CacheControl.Public(60)); Assert.Equal("public, max-age=60", headers.CacheControl.ToString());
        headers.SetCacheControl(default); Assert.False(headers.ContainsKey("Cache-Control"));
        headers.SetVary(VaryList.Of("Accept-Encoding"));
        headers.AppendVary(VaryList.Of("Accept-Language", "accept-encoding"));
        Assert.Equal("Accept-Encoding, Accept-Language", headers.Vary.ToString());
        headers.SetVary(VaryList.Of("X-Only")); Assert.Equal("X-Only", headers.Vary.ToString());
        headers.SetVary(VaryList.Empty); Assert.False(headers.ContainsKey("Vary"));
        var link = LinkHeader.Create(HttpLink.Create("/next", "next"));
        headers.SetLink(link); headers.AppendLink(LinkHeader.Create(HttpLink.Create("/prev", "prev")));
        Assert.Equal(2, headers.Link.Count); Assert.Equal("</next>; rel=\"next\",</prev>; rel=\"prev\"", headers.Link.ToString());
        headers.SetLink(link); Assert.Equal(1, headers.Link.Count);
        headers.SetAcceptLanguage(AcceptLanguage.Create(AcceptLanguagePreference.Wildcard())); Assert.Equal("*", headers.AcceptLanguage.ToString());
        headers.SetIfMatch(EntityTagCondition.Any); headers.SetIfNoneMatch(EntityTagCondition.Of(EntityTag.Strong("*")));
        Assert.Equal("*", headers.IfMatch.ToString()); Assert.Equal("\"*\"", headers.IfNoneMatch.ToString());
        var value = HttpPreconditions.Empty.WithIfModifiedSince(DateTimeOffset.UnixEpoch).WithIfUnmodifiedSince(DateTimeOffset.UnixEpoch);
        headers.SetPreconditions(value);
        Assert.False(headers.ContainsKey("If-Match")); Assert.False(headers.ContainsKey("If-None-Match"));
        var read = headers.ReadPreconditions();
        Assert.Equal(value.ToRaw().IfModifiedSince, read.GetValue(PreconditionHeader.IfModifiedSince, 0));
        Assert.Equal(value.ToRaw().IfUnmodifiedSince, read.GetValue(PreconditionHeader.IfUnmodifiedSince, 0));
        headers.SetPreconditions(default); Assert.False(headers.ContainsKey("If-Modified-Since")); Assert.False(headers.ContainsKey("If-Unmodified-Since"));
        Assert.Equal("yes", headers["X-Keep"].ToString());
    }
    [Fact]
    public void Raw_reader_preserves_presence_empty_lines_quoted_commas_and_multiline_semantics() {
        IHeaderDictionary headers = new HeaderDictionary(new Dictionary<string, StringValues> { ["If-Match"] = StringValues.Empty });
        var empty = headers.ReadPreconditions();
        Assert.Equal(1, empty.GetCount(PreconditionHeader.IfMatch)); Assert.Equal("", empty.GetValue(PreconditionHeader.IfMatch, 0));
        Assert.Equal(0, empty.GetCount(PreconditionHeader.IfNoneMatch));
        Assert.Equal(PreconditionDecision.PreconditionFailed, TestEvaluation.Evaluate(empty, new PreconditionFacts(PreconditionMethod.GetOrHead, true, new RepresentationValidators(EntityTag.Strong("x"))), HttpPreconditionOptions.Default));
        headers.IfMatch = new StringValues(["\"a,b\"", "*"]);
        headers.IfModifiedSince = new StringValues(["Thu, 01 Jan 1970 00:00:00 GMT", "Thu, 01 Jan 1970 00:00:00 GMT"]);
        var snapshot = headers.ReadPreconditions();
        headers.Remove("If-Match");
        Assert.Equal(2, snapshot.GetCount(PreconditionHeader.IfMatch));
        Assert.Equal("\"a,b\"", snapshot.GetValue(PreconditionHeader.IfMatch, 0));
        Assert.Equal(PreconditionDecision.Continue, TestEvaluation.Evaluate(snapshot, new PreconditionFacts(PreconditionMethod.GetOrHead, true, new RepresentationValidators(EntityTag.Strong("x"), DateTimeOffset.UnixEpoch)), HttpPreconditionOptions.Default));
        Assert.Throws<ArgumentOutOfRangeException>(() => snapshot.GetValue(PreconditionHeader.IfMatch, 2));
        Assert.Throws<ArgumentOutOfRangeException>(() => empty.GetValue(PreconditionHeader.IfNoneMatch, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => empty.GetCount((PreconditionHeader)99));
    }
    [Fact]
    public void Invalid_values_leave_existing_headers_unchanged() {
        IHeaderDictionary headers = new HeaderDictionary(); headers.ETag = "\"old\""; headers.Vary = "Accept-Encoding"; headers["X-Keep"] = "yes";
        string before = Snapshot(headers);
        Assert.Throws<InvalidOperationException>(() => headers.SetEntityTag(default));
        Assert.Equal("value", Assert.ThrowsAny<ArgumentNullException>(() => headers.SetVary(null!)).ParamName);
        Assert.ThrowsAny<ArgumentNullException>(() => headers.AppendVary((VaryList)null!));
        Assert.ThrowsAny<ArgumentNullException>(() => headers.SetLink((LinkHeader)null!));
        Assert.ThrowsAny<ArgumentNullException>(() => headers.AppendLink((LinkHeader)null!));
        Assert.ThrowsAny<ArgumentNullException>(() => headers.SetAcceptLanguage(null!));
        Assert.ThrowsAny<ArgumentNullException>(() => headers.SetIfMatch(null!));
        Assert.ThrowsAny<ArgumentNullException>(() => headers.SetIfNoneMatch(null!));
        Assert.Equal(before, Snapshot(headers));
    }
    [Fact]
    public void Null_destinations_are_rejected_at_the_extension_boundary() {
        var vary = VaryList.Empty; var language = AcceptLanguage.Create(AcceptLanguagePreference.Wildcard());
        var links = LinkHeader.Create(HttpLink.Create("/", "next"));
        Assert.ThrowsAny<ArgumentNullException>(() => TypedHeaderExtensions.SetEntityTag(null!, EntityTag.Strong("x")));
        Assert.ThrowsAny<ArgumentNullException>(() => TypedHeaderExtensions.SetCacheControl(null!, default));
        Assert.Equal("headers", Assert.ThrowsAny<ArgumentNullException>(() => TypedHeaderExtensions.SetVary(null!, vary)).ParamName);
        Assert.Equal("headers", Assert.ThrowsAny<ArgumentNullException>(() => TypedHeaderExtensions.SetVary(null!, null!)).ParamName);
        Assert.ThrowsAny<ArgumentNullException>(() => TypedHeaderExtensions.AppendVary(null!, vary));
        Assert.ThrowsAny<ArgumentNullException>(() => TypedHeaderExtensions.SetLink(null!, links));
        Assert.ThrowsAny<ArgumentNullException>(() => TypedHeaderExtensions.AppendLink(null!, links));
        Assert.ThrowsAny<ArgumentNullException>(() => TypedHeaderExtensions.SetAcceptLanguage(null!, language));
        Assert.ThrowsAny<ArgumentNullException>(() => TypedHeaderExtensions.SetIfMatch(null!, EntityTagCondition.Any));
        Assert.ThrowsAny<ArgumentNullException>(() => TypedHeaderExtensions.SetIfNoneMatch(null!, EntityTagCondition.Any));
        Assert.ThrowsAny<ArgumentNullException>(() => TypedHeaderExtensions.SetPreconditions(null!, default));
        Assert.ThrowsAny<ArgumentNullException>(() => TypedHeaderExtensions.ReadPreconditions(null!));
        Assert.ThrowsAny<ArgumentNullException>(() => new AspNetPreconditionHeaders(null!));
    }
    [Fact]
    public void Prepared_header_and_raw_reader_paths_do_not_allocate_when_warm() {
        IHeaderDictionary headers = new HeaderDictionary();
        var links = LinkHeader.Create(HttpLink.Create("/", "next")); var vary = VaryList.Of("Accept-Encoding");
        var language = AcceptLanguage.Create(AcceptLanguagePreference.Wildcard());
        var set = HttpPreconditions.Empty.WithIfNoneMatch(EntityTagCondition.Any);
        for(int i = 0; i < 1000; i++) { headers.SetLink(links); headers.SetVary(vary); headers.AppendVary(vary); headers.SetAcceptLanguage(language); headers.SetPreconditions(set); _ = headers.ReadPreconditions(); }
        long before = GC.GetAllocatedBytesForCurrentThread();
        for(int i = 0; i < 1000; i++) { headers.SetLink(links); headers.SetVary(vary); headers.AppendVary(vary); headers.SetAcceptLanguage(language); headers.SetPreconditions(set); _ = headers.ReadPreconditions(); }
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }
    private static string Snapshot(IHeaderDictionary headers) => string.Join('|', headers.OrderBy(p => p.Key).Select(p => p.Key + ":" + p.Value.ToString()));
    [Fact]
    public void Captured_raw_conditions_cannot_bypass_validation_or_partially_change_server_headers() {
        var headers = new Microsoft.AspNetCore.Http.HeaderDictionary();
        headers.SetIfMatch(EntityTagCondition.Any);
        var captured = HttpPreconditions.FromHeaders(ifNoneMatch:"\"v1\"\r\nX-Injected: yes")
            .WithIfModifiedSince(DateTimeOffset.UtcNow);
        Assert.Throws<ArgumentException>(() => headers.SetPreconditions(captured));
        Assert.Equal("*",headers["If-Match"].ToString());
        Assert.False(headers.ContainsKey("If-None-Match"));
        Assert.False(headers.ContainsKey("If-Modified-Since"));
    }

}
