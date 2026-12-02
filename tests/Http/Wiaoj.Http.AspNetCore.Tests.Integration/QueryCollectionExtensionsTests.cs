using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Hosting;

namespace Wiaoj.Http.AspNetCore.Tests.Integration;

public sealed class QueryCollectionExtensionsTests {
    [Theory]
    [InlineData("/", "")]
    [InlineData("/?Page=1&SIZE=2", "page=1&size=2")]
    [InlineData("/?page=2&page=1&empty=", "empty=&page=1&page=2")]
    [InlineData("/?q=a%20b&lang=tr-TR", "lang=tr-TR&q=a%20b")]
    [InlineData("/?q=a+b", "q=a%20b")]
    public async Task Parsed_request_query_is_adapted_without_changing_core_semantics(string url, string expected) {
        using var host = new HostBuilder().ConfigureWebHost(web => web.UseTestServer().Configure(app =>
            app.Run(context => context.Response.WriteAsync(context.Request.Query.ToCanonicalQuery(QueryCanonicalOptions.CaseInsensitiveSorted), context.RequestAborted)))).Build();
        await host.StartAsync(TestContext.Current.CancellationToken);
        using var client = host.GetTestClient();
        using var response = await client.GetAsync(url, TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();
        Assert.Equal(expected, await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }
}
