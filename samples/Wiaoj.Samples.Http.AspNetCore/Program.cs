using Wiaoj.Http;
using Wiaoj.Http.AspNetCore;

var app = WebApplication.CreateBuilder(args).Build();

string[] supportedLanguages = ["en", "tr"];
var greetings = new Dictionary<string, Greeting>(StringComparer.OrdinalIgnoreCase) {
    ["en"] = new("Hello", new(EntityTag.Strong("greeting-en-v1"), CacheControl.Public(60), "Accept-Language")),
    ["tr"] = new("Merhaba", new(EntityTag.Strong("greeting-tr-v1"), CacheControl.Public(60), "Accept-Language"))
};

app.MapMethods("/greeting", [HttpMethods.Get, HttpMethods.Head], (HttpContext context) => {
    if(!context.Request.TryNegotiateLanguage(supportedLanguages, "en", out var language)) {
        context.Response.Headers.Vary = "Accept-Language";
        context.Response.Headers.SetCacheControl(CacheControl.NeverStore);
        return Results.StatusCode(StatusCodes.Status406NotAcceptable);
    }

    var greeting = greetings[language];
    if(context.TryHandleConditionalGetOrHead(greeting.Policy)) return Results.Empty;

    context.Response.Headers.ContentLanguage = language;
    return Results.Text(greeting.Text);
});

app.Run();

internal sealed record Greeting(string Text, ConditionalGetPolicy Policy);
