using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Wiaoj.Http;
using Wiaoj.Http.AspNetCore;
using Wiaoj.Samples.Http.AspNetCore;

bool verify = args.Contains("--verify", StringComparer.Ordinal);
var app = WebApplication.CreateBuilder(args.Where(a => a != "--verify").ToArray()).Build();
var languages = LanguageCatalog.Create("en", "tr");
var cache = new ResponseCachePolicy {
    CacheControl = CacheControl.Public(TimeSpan.FromMinutes(1)),
    Vary = VaryList.Of("Accept-Language")
};
var greetings = new Dictionary<string, Greeting>(StringComparer.OrdinalIgnoreCase) {
    ["en"] = new("Hello", HttpRepresentation.Existing(EntityTag.Strong("greeting-en-v1"))),
    ["tr"] = new("Merhaba", HttpRepresentation.Existing(EntityTag.Strong("greeting-tr-v1")))
};
var options = new HttpPreconditionOptions { Limits = new(4096,32) };

app.MapMethods("/greeting", [HttpMethods.Get, HttpMethods.Head], (HttpContext context) => {
    var selection = context.Request.NegotiateLanguage(languages, fallback:"en", limits:options.Limits);
    if(!selection.IsSelected) {
        context.Response.Headers.SetVary(cache.Vary);
        context.Response.Headers.SetCacheControl(CacheControl.NeverStore);
        return Results.StatusCode(selection.Status == LanguageSelectionStatus.LimitExceeded ? 431 : 406);
    }
    var greeting = greetings[selection.Language];
    if(context.HandlePreconditions(greeting.Representation, cache, options).IsHandled) return Results.Empty;
    context.Response.Headers.ContentLanguage = selection.Language;
    return Results.Text(greeting.Text);
});
app.MapDocuments(new DemoDocumentStore(), options);

if(verify) {
    app.Urls.Clear();
    app.Urls.Add("http://127.0.0.1:0");
    await app.StartAsync();
    try {
        var addresses = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!;
        using var client = new HttpClient { BaseAddress = new Uri(addresses.Addresses.Single()) };
        await DocumentClient.VerifyAsync(client);
    } finally { await app.StopAsync(); }
} else {
    await app.RunAsync();
}

internal sealed record Greeting(string Text, HttpRepresentation Representation);
