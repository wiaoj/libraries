using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Wiaoj.Http.AspNetCore;


namespace Wiaoj.Http.AspNetCore.Tests.Integration;

public sealed class KestrelRegressionTests(ITestOutputHelper output) {
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Conditional_read_quick_start_keeps_cache_headers_consistent(bool http2) {
        await using var server = await Server.Start(http2);
        foreach(string method in new[] { "GET", "HEAD" }) {
            using var fullRequest = server.Request(method, "/quick-start");
            using var full = await server.Client.SendAsync(fullRequest, TestContext.Current.CancellationToken);
            using var conditional = server.Request(method, "/quick-start");
            conditional.Headers.IfNoneMatch.Add(new System.Net.Http.Headers.EntityTagHeaderValue("\"v1\""));
            using var cached = await server.Client.SendAsync(conditional, TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.OK, full.StatusCode);
            Assert.Equal(HttpStatusCode.NotModified, cached.StatusCode);
            Assert.Equal("W/\"v1\"", full.Headers.ETag?.ToString());
            Assert.Equal(full.Headers.ETag?.ToString(), cached.Headers.ETag?.ToString());
            Assert.True(full.Headers.CacheControl?.Public);
            Assert.Equal(TimeSpan.FromSeconds(60), full.Headers.CacheControl?.MaxAge);
            Assert.Equal(full.Headers.CacheControl?.ToString(), cached.Headers.CacheControl?.ToString());
            var expectedVary = new[] { "X-Existing", "Accept-Language", "Accept-Encoding" };
            Assert.Equal(expectedVary, full.Headers.Vary);
            Assert.Equal(expectedVary, cached.Headers.Vary);
            Assert.Equal(method == "GET" ? Server.Payload : "", await full.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
            Assert.Empty(await cached.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));
        }

        using var errorRequest = server.Request("GET", "/quick-start-error");
        using var error = await server.Client.SendAsync(errorRequest, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, error.StatusCode);
        Assert.Null(error.Headers.ETag);
        Assert.Null(error.Headers.CacheControl);
        Assert.Equal(new[] { "X-Existing" }, error.Headers.Vary);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Typed_writers_and_readers_round_trip_with_real_conditional_responses(bool http2) {
        await using var server = await Server.Start(http2);
        var language = AcceptLanguage.Create(new AcceptLanguagePreference(LanguageTag.Parse("tr-TR")), new AcceptLanguagePreference(LanguageTag.Parse("en"), new(500)), AcceptLanguagePreference.Wildcard(HttpQuality.Zero));
        var none = HttpPreconditions.Empty.WithIfNoneMatch(EntityTagCondition.Of(EntityTag.Weak("typed")));
        var match = HttpPreconditions.Empty.WithIfMatch(EntityTagCondition.Any);
        var strong = HttpPreconditions.Empty.WithIfMatch(EntityTagCondition.Of(EntityTag.Strong("typed")));
        var date = HttpPreconditions.Empty.WithIfModifiedSince(new(2026, 12, 2, 15, 0, 0, TimeSpan.FromHours(3)));
        foreach(var (method, conditions, status) in new[] {
            ("GET", HttpPreconditions.Empty, 200), ("HEAD", HttpPreconditions.Empty, 200),
            ("GET", none, 304), ("HEAD", none, 304), ("PUT", none, 412), ("QUERY", none, 412), ("PUT", match, 200), ("PUT", strong, 412), ("GET", date, 304) }) {
            using var request = server.Request(method, "/typed");
            if(method == "QUERY") request.Content = new StringContent("{\"select\":\"typed\"}", Encoding.UTF8, "application/json");
            request.Headers.SetAcceptLanguage(language);
            request.Headers.SetPreconditions(conditions);
            using var response = await server.Client.SendAsync(request, TestContext.Current.CancellationToken);
            Assert.Equal(http2 ? 2 : 1, response.Version.Major);
            Assert.Equal(status, (int)response.StatusCode);
            Assert.Equal("W/\"typed\"", response.Headers.ETag!.ToString());
            Assert.Equal(EntityTag.Weak("typed"), response.Headers.ReadEntityTag().Value);
            Assert.Equal(2, response.Headers.ReadLinks().Value.Count);
            Assert.Equal("X-Existing, Accept-Language, Accept-Encoding", response.Headers.ReadVary().Value.ToString());
            Assert.Equal(HttpParseStatus.Success, response.Headers.ReadCacheControl().Value.TryGetPolicy(out var parsedCache));
            Assert.Equal(status == 412, parsedCache.NoStore);
            Assert.Equal(new[] { "X-Existing", "Accept-Language", "Accept-Encoding" }, response.Headers.Vary);
            Assert.Equal("</items?page=2>; rel=\"next\", </items?page=1>; rel=\"prev\"", string.Join(", ", response.Headers.GetValues("Link")));
            Assert.Equal("tr-TR|en|*", Assert.Single(response.Headers.GetValues("X-Languages")));
            if(status == 412) Assert.True(response.Headers.CacheControl!.NoStore);
            else Assert.Equal(60, response.Headers.CacheControl!.MaxAge!.Value.TotalSeconds);
            byte[] body = await response.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken);
            if(status is 304 or 412 || method == "HEAD") Assert.Empty(body);
            else Assert.Equal("typed", Encoding.UTF8.GetString(body));
        }
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Real_transport_conditional_matrix_has_no_body_for_304_412_or_head(bool http2) {
        await using var server = await Server.Start(http2);
        foreach(var (method, path, header, condition, expected) in new[] {
            ("GET", "/", "If-None-Match", "*", 304),
            ("HEAD", "/", "If-None-Match", "W/\"v1\"", 304),
            ("PUT", "/", "If-None-Match", "*", 412),
            ("DELETE", "/missing", "If-Match", "*", 412),
            ("GET", "/missing", "If-None-Match", "*", 404),
            ("GET", "/", "If-Match", "\"v1\"", 412),
            ("PUT", "/", "If-Match", "*", 200),
            ("GET", "/", "If-Modified-Since", "Wed, 02 Dec 2026 12:00:00 GMT", 304),
            ("PUT", "/", "If-Unmodified-Since", "Tue, 01 Dec 2026 12:00:00 GMT", 412),
            ("GET", "/", "If-None-Match", "\"different\"", 200),
            ("HEAD", "/", "If-None-Match", "\"different\"", 200) }) {
            using var request = server.Request(method,path);
            request.Headers.TryAddWithoutValidation(header,condition);
            using var response = await server.Client.SendAsync(request,TestContext.Current.CancellationToken);
            Assert.Equal(expected,(int)response.StatusCode);
            if(expected==412) Assert.True(response.Headers.CacheControl!.NoStore);
            Assert.Equal(http2 ? 2 : 1, response.Version.Major);
            var body = await response.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken);
            if(expected is 304 or 412 || method == "HEAD") Assert.Empty(body);
            else if(expected == 200) Assert.Equal(Server.Payload,Encoding.UTF8.GetString(body));
            if(expected == 304) {
                Assert.Equal("W/\"v1\"",response.Headers.ETag!.ToString());
                Assert.Contains("Accept-Language",response.Headers.Vary);
                Assert.NotNull(response.Headers.CacheControl);
            }
        }
    }
    [Theory]
    [InlineData(false,"gzip")]
    [InlineData(true,"gzip")]
    [InlineData(false,"br")]
    [InlineData(true,"br")]
    [InlineData(false,"zstd")]
    [InlineData(true,"zstd")]
    public async Task Compression_and_revalidation_preserve_representation_headers(bool http2,string encoding) {
        await using var server = await Server.Start(http2);
        using var request = server.Request("GET","/");
        request.Headers.AcceptEncoding.ParseAdd(encoding);
        using var response = await server.Client.SendAsync(request,TestContext.Current.CancellationToken);
        Assert.Contains(encoding,response.Content.Headers.ContentEncoding);
        Assert.Contains("Accept-Encoding",response.Headers.Vary);
        var bytes = await response.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken);
        Assert.NotEmpty(bytes);
        using var decoder = new HttpClient(new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.All }) { BaseAddress = server.Client.BaseAddress };
        using var decodedRequest = server.Request("GET","/");
        decodedRequest.Headers.AcceptEncoding.ParseAdd(encoding);
        using var decoded = await decoder.SendAsync(decodedRequest,TestContext.Current.CancellationToken);
        Assert.Equal(Server.Payload,await decoded.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        using var conditional = server.Request("GET","/");
        conditional.Headers.AcceptEncoding.ParseAdd(encoding);
        conditional.Headers.TryAddWithoutValidation("If-None-Match",response.Headers.ETag!.ToString());
        using var cached = await server.Client.SendAsync(conditional,TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NotModified,cached.StatusCode);
        Assert.Empty(await cached.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));
        Assert.Contains("Accept-Encoding",cached.Headers.Vary);
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Client_cancellation_reaches_request_aborted_and_server_remains_usable(bool http2) {
        await using var server = await Server.Start(http2);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var request = server.Request("GET","/cancel");
        var pending = server.Client.SendAsync(request,cancellation.Token);
        await server.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5),TestContext.Current.CancellationToken);
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => { using var response = await pending; });
        await server.Aborted.Task.WaitAsync(TimeSpan.FromSeconds(5),TestContext.Current.CancellationToken);
        using var next = server.Request("GET","/");
        using var healthy = await server.Client.SendAsync(next,TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK,healthy.StatusCode);
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Parser_limits_are_enforced_over_real_transport(bool http2) {
        await using var server = await Server.Start(http2);
        foreach(var (value,status) in new[] { ("en,tr,de,fr",200), ("en,tr,de,fr,it",400), (new string('x',65),400) }) {
            using var request = server.Request("GET","/bounded");
            request.Headers.TryAddWithoutValidation("Accept-Language",value);
            using var response = await server.Client.SendAsync(request,TestContext.Current.CancellationToken);
            Assert.Equal(status,(int)response.StatusCode);
        }
    }
    [Fact]
    public async Task Kestrel_header_byte_limit_rejects_request_before_endpoint() {
        await using var server = await Server.Start(false);
        using var request = server.Request("GET","/");
        request.Headers.TryAddWithoutValidation("X-Large",new string('a',4096));
        using var response = await server.Client.SendAsync(request,TestContext.Current.CancellationToken);
        Assert.Equal((HttpStatusCode)431,response.StatusCode);
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Concurrent_revalidation_remains_correct_and_reports_diagnostics(bool http2) {
        await using var server = await Server.Start(http2);
        for(int i=0;i<20;i++) await One(); // Warm both transport and library paths.
        long allocated = GC.GetTotalAllocatedBytes(true);
        long peakWorkingSet = Process.GetCurrentProcess().WorkingSet64;
        var latencies = new double[256];
        await Parallel.ForAsync(0,latencies.Length,new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = TestContext.Current.CancellationToken },async (i,_) => {
            long start = Stopwatch.GetTimestamp();
            await One();
            latencies[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            long workingSet = Process.GetCurrentProcess().WorkingSet64;
            long observed;
            do { observed = Interlocked.Read(ref peakWorkingSet); if(workingSet <= observed) break; }
            while(Interlocked.CompareExchange(ref peakWorkingSet,workingSet,observed) != observed);
        });
        long bytes = GC.GetTotalAllocatedBytes(true)-allocated;
        Array.Sort(latencies);
        output.WriteLine($"HTTP/{(http2 ? 2 : 1)} n=256 concurrency=8 p50={latencies[128]:F3}ms p95={latencies[243]:F3}ms p99={latencies[253]:F3}ms processAllocated={bytes}B sampledPeakWorkingSet={peakWorkingSet}B. Includes client/server/test infrastructure; diagnostic, not isolated library allocation.");
        async Task One() {
            using var request = server.Request("GET","/");
            request.Headers.TryAddWithoutValidation("If-None-Match","W/\"v1\"");
            using var response = await server.Client.SendAsync(request,TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.NotModified,response.StatusCode);
            Assert.Empty(await response.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));
        }
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Strong_validators_are_specific_to_the_selected_encoding(bool http2) {
        await using var server = await Server.Start(http2);
        string? identityTag = null;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach(string encoding in new[] { "identity","gzip","br","zstd" }) {
            using var request = server.Request("GET","/encoded");
            request.Headers.AcceptEncoding.ParseAdd(encoding);
            if(identityTag is not null) request.Headers.TryAddWithoutValidation("If-None-Match",identityTag);
            using var response = await server.Client.SendAsync(request,TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.OK,response.StatusCode);
            string tag = response.Headers.ETag!.ToString();
            Assert.False(response.Headers.ETag.IsWeak); Assert.True(seen.Add(tag));
            if(encoding == "identity") identityTag = tag;
            else Assert.Contains(encoding,response.Content.Headers.ContentEncoding);
            using var conditional = server.Request("HEAD","/encoded");
            conditional.Headers.AcceptEncoding.ParseAdd(encoding);
            conditional.Headers.TryAddWithoutValidation("If-None-Match",tag);
            using var cached = await server.Client.SendAsync(conditional,TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.NotModified,cached.StatusCode);
            Assert.Equal(tag,cached.Headers.ETag!.ToString());
            Assert.Empty(await cached.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));
            Assert.Contains("Accept-Encoding",cached.Headers.Vary);
        }
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Aggregate_precondition_limit_cannot_be_bypassed_by_an_early_match(bool http2) {
        await using var server = await Server.Start(http2);
        using var request = server.Request("GET","/");
        request.Headers.TryAddWithoutValidation("If-None-Match", "W/\"v1\","+string.Join(',',Enumerable.Repeat("\"other\"",20)));
        using var response = await server.Client.SendAsync(request,TestContext.Current.CancellationToken);
        Assert.Equal((HttpStatusCode)431,response.StatusCode);
        Assert.Empty(await response.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));
        Assert.Null(response.Headers.ETag);
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Fetch_metadata_reader_preserves_the_request_header_contract_over_real_http(bool http2) {
        await using var server = await Server.Start(http2);

        using var valid = server.Request("GET", "/fetch-metadata");
        Assert.True(valid.Headers.TryAddWithoutValidation("Sec-Fetch-Site", "same-origin"));
        Assert.True(valid.Headers.TryAddWithoutValidation("Sec-Fetch-Mode", "navigate"));
        Assert.True(valid.Headers.TryAddWithoutValidation("Sec-Fetch-Dest", "document"));
        Assert.True(valid.Headers.TryAddWithoutValidation("Sec-Fetch-User", "?1"));
        await AssertResult(valid, "Success:SameOrigin|Success:Navigate|Success:Document|Success:True");

        using var falseUser = server.Request("GET", "/fetch-metadata");
        Assert.True(falseUser.Headers.TryAddWithoutValidation("Sec-Fetch-User", "?0"));
        await AssertResult(falseUser, "Absent|Absent|Absent|Success:False");

        using var mixed = server.Request("GET", "/fetch-metadata");
        Assert.True(mixed.Headers.TryAddWithoutValidation("Sec-Fetch-Site", new[] { "none", "none" }));
        Assert.True(mixed.Headers.TryAddWithoutValidation("Sec-Fetch-Mode", "future-mode"));
        Assert.True(mixed.Headers.TryAddWithoutValidation("Sec-Fetch-Dest", ""));
        await AssertResult(mixed, "Invalid|Unsupported|Invalid|Absent");

        async Task AssertResult(HttpRequestMessage request, string expected) {
            var ct = TestContext.Current.CancellationToken;
            using var response = await server.Client.SendAsync(request, ct);
            Assert.Equal(http2 ? 2 : 1, response.Version.Major);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(expected, await response.Content.ReadAsStringAsync(ct));
        }
    }

    private sealed class Server(WebApplication app, HttpClient client, bool http2) : IAsyncDisposable {
        internal static readonly string Payload = new('x',8192);
        internal HttpClient Client => client;
        internal TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Aborted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal HttpRequestMessage Request(string method,string path) => new(new HttpMethod(method),path) {
            Version = http2 ? HttpVersion.Version20 : HttpVersion.Version11,
            VersionPolicy = HttpVersionPolicy.RequestVersionExact
        };
        internal static async Task<Server> Start(bool http2) {
            var builder = WebApplication.CreateSlimBuilder();
            builder.Logging.ClearProviders();
            builder.WebHost.UseKestrel(options => {
                options.Limits.MaxRequestHeadersTotalSize = 2048;
                options.Listen(IPAddress.Loopback,0,listen => listen.Protocols = http2 ? HttpProtocols.Http2 : HttpProtocols.Http1);
            });
            builder.Services.AddResponseCompression();
            var app = builder.Build();
            var client = new HttpClient(new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.None }) { Timeout = TimeSpan.FromSeconds(15) };
            var server = new Server(app,client,http2);
            var policy = new ConditionalScenario(EntityTag.Weak("v1"),CacheControl.Public(60),"Accept-Language","Accept-Encoding");
            var evaluation = new HttpPreconditionOptions { Limits = new HttpInputLimits(1024,16) };
            var typedPolicy = new ConditionalScenario(EntityTag.Weak("typed"), CacheControl.Public(60), "Accept-Language", "Accept-Encoding");
            var typedVary = VaryList.Of("Accept-Language", "Accept-Encoding");
            var nextLink = LinkHeader.Create(HttpLink.Create("/items?page=2", "next"));
            var previousLink = LinkHeader.Create(HttpLink.Create("/items?page=1", "prev"));
            app.UseResponseCompression();
            app.Run(async context => {
                if(context.Request.Path == "/quick-start" || context.Request.Path == "/quick-start-error") {
                    context.Response.Headers.Vary = "X-Existing";
                    if(context.HandlePreconditions(policy.Representation, policy.Cache).IsHandled) return;
                    if(context.Request.Path == "/quick-start-error") {
                        context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                        return;
                    }
                    if(HttpMethods.IsGet(context.Request.Method)) await context.Response.WriteAsync(Payload, context.RequestAborted);
                    return;
                }
                if(context.Request.Path == "/fetch-metadata") {
                    var headers = context.Request.Headers;
                    string result = $"{Describe(headers.ReadFetchSite())}|{Describe(headers.ReadFetchMode())}|"
                        + $"{Describe(headers.ReadFetchDestination())}|{Describe(headers.ReadFetchUser())}";
                    await context.Response.WriteAsync(result, context.RequestAborted);
                    return;

                    static string Describe<T>(HttpResult<T> value) where T : notnull => value switch {
                        HttpSuccess<T>(var parsed) => $"Success:{parsed}",
                        HttpAbsent => "Absent",
                        HttpInvalid => "Invalid",
                        HttpUnsupported => "Unsupported",
                        HttpLimitExceeded => "LimitExceeded",
                        HttpNotAcceptable => "NotAcceptable",
                        null => throw new InvalidOperationException("Uninitialized read result.")
                    };
                }
                if(context.Request.Path == "/typed") {
                    var languages = AcceptLanguageParser.Parse(context.Request.Headers.AcceptLanguage.ToString());
                    if(languages.Count != 3 || languages[0].Range != "tr-TR" || languages[1].Quality != .5 || languages[2].Quality != 0) { context.Response.StatusCode = 400; return; }
                    var raw = context.Request.Headers.ReadPreconditions();
                    string method = context.Request.Method;
                    var kind = HttpMethods.IsGet(method) || HttpMethods.IsHead(method) ? PreconditionMethod.GetOrHead :
                        HttpMethods.IsQuery(method) ? PreconditionMethod.Query : PreconditionMethod.Other;
                    var modified = new DateTimeOffset(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);
                    var facts = new PreconditionFacts(kind, true, new RepresentationValidators(typedPolicy.EntityTag, modified));
                    if(PreconditionEvaluator.TryEvaluate(raw, facts, HttpPreconditionOptions.Default, out var decision)
                        != HttpParseStatus.Success) throw new InvalidOperationException("Unexpected parse limit.");
                    context.Response.Headers["X-Languages"] = string.Join('|', languages.Select(l => l.Range));
                    context.Response.Headers.SetVary(VaryList.Of("X-Existing"));
                    context.Response.Headers.AppendVary(typedVary);
                    context.Response.Headers.SetLink(nextLink);
                    context.Response.Headers.AppendLink(previousLink);
                    context.Response.Headers.SetEntityTag(typedPolicy.EntityTag);
                    context.Response.Headers.SetCacheControl(CacheControl.Public(60));
                    bool handled = ConditionalScenario.Handle(context, new ScenarioResponse(true) { Policy = typedPolicy, LastModified = modified }, HttpPreconditionOptions.Default);
                    if(handled != (decision != PreconditionDecision.Continue)) throw new InvalidOperationException("Typed/raw evaluator disagreement.");
                    if(handled) return;
                    if(!HttpMethods.IsHead(context.Request.Method)) await context.Response.WriteAsync("typed", context.RequestAborted);
                    return;
                }
                if(context.Request.Path == "/cancel") {
                    server.Entered.TrySetResult();
                    try { await Task.Delay(Timeout.Infinite,context.RequestAborted); }
                    catch(OperationCanceledException) when(context.RequestAborted.IsCancellationRequested) { server.Aborted.TrySetResult(); }
                    return;
                }
                if(context.Request.Path == "/bounded") {
                    try { _ = AcceptLanguageParser.Parse(context.Request.Headers.AcceptLanguage.ToString(),new(64,4)); }
                    catch(ArgumentException) { context.Response.StatusCode = 400; }
                    return;
                }
                bool exists = context.Request.Path != "/missing";
                var selectedPolicy = context.Request.Path == "/encoded"
                    ? new ConditionalScenario(EntityTag.Strong("v1-"+context.Request.Headers.AcceptEncoding.ToString()),CacheControl.Public(60),"Accept-Encoding") : policy;
                if(ConditionalScenario.Handle(context, new ScenarioResponse(exists) { Policy = selectedPolicy, LastModified = new DateTimeOffset(2026,12,2,12,0,0,TimeSpan.Zero) }, evaluation)) return;
                if(!exists) { context.Response.StatusCode = 404; return; }
                context.Response.Headers.ETag = selectedPolicy.ETagHeader;
                context.Response.Headers.CacheControl = selectedPolicy.CacheControl;
                context.Response.Headers.AppendVary("Accept-Language","Accept-Encoding");
                context.Response.ContentType = "text/plain";
                if(!HttpMethods.IsHead(context.Request.Method)) await context.Response.WriteAsync(Payload,context.RequestAborted);
            });
            try {
                await app.StartAsync();
                client.BaseAddress = new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single());
                return server;
            } catch { client.Dispose(); await app.DisposeAsync(); throw; }
        }
        public async ValueTask DisposeAsync() { client.Dispose(); await app.DisposeAsync(); }
    }
}
