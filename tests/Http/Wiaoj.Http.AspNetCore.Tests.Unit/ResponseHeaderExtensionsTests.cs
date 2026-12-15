using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;

namespace Wiaoj.Http.AspNetCore.Tests.Unit;

public sealed class ResponseHeaderExtensionsTests {
    [Fact]
    public void Dictionary_readers_preserve_presence_lines_and_typed_link_attributes() {
        IHeaderDictionary headers = new HeaderDictionary(new Dictionary<string, StringValues> { ["ETag"] = StringValues.Empty });
        Assert.True(headers.ReadEntityTag() is HttpInvalid);
        Assert.True(headers.ReadCacheControl() is HttpAbsent);
        headers.SetEntityTag(EntityTag.Weak("v1")); Assert.Equal(EntityTag.Weak("v1"), headers.ReadEntityTag().Value);
        headers.CacheControl = new StringValues(["private=\"Set-Cookie\"", "custom=yes"]);
        Assert.Equal(2, headers.ReadCacheControl().Value.Directives.Count);
        Assert.Equal(HttpParseStatus.Unsupported, headers.ReadCacheControl().Value.TryGetPolicy(out _));
        headers.SetVary(VaryList.Of("Accept-Encoding")); headers.AppendVary("Accept-Language");
        Assert.Equal("Accept-Encoding, Accept-Language", headers.ReadVary().Value.ToString());
        headers.SetLink(HttpLink.Create("/next", LinkParameter.Relation("next"), LinkParameter.Title("a,b")));
        headers.AppendLink(HttpLink.Create("/prev", LinkParameter.Relation("prev"), LinkParameter.Anchor("#part")));
        var links = headers.ReadLinks().Value;
        Assert.Equal(2, links.Count); Assert.Equal("a,b", links[0].Title); Assert.Equal("#part", links[1].Anchor);
        Assert.True(headers.ReadLinks(new(1000, 1), HttpParseMode.Strict) is HttpLimitExceeded);
        headers.ETag = new StringValues(["\"v1\"", "\"v2\""]); Assert.True(headers.ReadEntityTag() is HttpInvalid);
        Assert.ThrowsAny<ArgumentNullException>(() => ResponseHeaderExtensions.ReadEntityTag(null!));
        Assert.ThrowsAny<ArgumentNullException>(() => ResponseHeaderExtensions.ReadVary(null!));
        Assert.ThrowsAny<ArgumentNullException>(() => ResponseHeaderExtensions.ReadLinks(null!));
        Assert.ThrowsAny<ArgumentNullException>(() => ResponseHeaderExtensions.ReadCacheControl(null!));
    }
}
