using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;

namespace Wiaoj.Pagination.AspNetCore.Tests.Unit;

public sealed class PageParametersTests {
    [Theory]
    [InlineData("", 1L, 20)]
    [InlineData("?page=2147483648&size=7", 2147483648L, 7)]
    [InlineData("?PAGE=9223372036854775807", long.MaxValue, 20)]
    [InlineData("?page=-1&size=1000", 1L, 100)]
    public async Task Binding_preserves_long_pages_and_existing_defaults(string query, long page, int size) {
        var context = new DefaultHttpContext(); context.Request.QueryString = new(query);
        var bound = await PageParameters.BindAsync(context);
        Assert.Equal(page, bound.Page); Assert.Equal(size, bound.Size); Assert.Equal(new PageRequest(page, size), bound.ToPageRequest());
        PageRequest request = bound; Assert.Equal(bound.Request, request);
    }
    [Theory]
    [InlineData("?page=")]
    [InlineData("?page=9223372036854775808")]
    [InlineData("?page=1&page=2")]
    [InlineData("?page=no")]
    [InlineData("?size=")]
    [InlineData("?size=2147483648")]
    [InlineData("?size=1&SIZE=2")]
    public async Task Invalid_present_values_are_400_instead_of_silent_defaults(string query) {
        var context = new DefaultHttpContext(); context.Request.QueryString = new(query);
        var error = await Assert.ThrowsAsync<BadHttpRequestException>(async () => await PageParameters.BindAsync(context));
        Assert.Equal(400, error.StatusCode);
    }
    [Fact]
    public async Task Minimal_API_uses_custom_binding_without_a_required_composite_parameter() {
        using var services = new ServiceCollection().AddLogging().BuildServiceProvider();
        var endpoint = RequestDelegateFactory.Create((PageParameters paging) => $"{paging.Page}:{paging.Size}").RequestDelegate;
        foreach(string query in new[] { "", "?page=2147483648&size=7" }) {
            var context = new DefaultHttpContext { RequestServices = services }; context.Request.QueryString = new(query);
            using var output = new MemoryStream(); context.Features.Set<IHttpResponseBodyFeature>(new StreamResponseBodyFeature(output));
            await endpoint(context); Assert.Equal(200, context.Response.StatusCode);
            Assert.Equal(query.Length == 0 ? "1:20" : "2147483648:7", System.Text.Encoding.UTF8.GetString(output.ToArray()));
        }
    }
}
