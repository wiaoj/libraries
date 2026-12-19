using System.Diagnostics;
using System.Reflection;

namespace Wiaoj.Webhooks.AspNetCore.Diagnostics;

/// <summary>
/// Central <see cref="ActivitySource"/> for distributed tracing across the inbound webhook receiver engine.
/// </summary>
internal static class WebhookInboundActivitySource {
    /// <summary>
    /// The unified activity source name used for distributed tracing.
    /// </summary>
    public const string Name = "Wiaoj.Webhooks";

    /// <summary>
    /// The shared <see cref="ActivitySource"/> instance.
    /// </summary>
    private static readonly string Version =
        typeof(WebhookInboundActivitySource).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? typeof(WebhookInboundActivitySource).Assembly.GetName().Version?.ToString()
        ?? "1.0.0";

    public static readonly ActivitySource Instance = new(Name, Version);

    /// <summary>
    /// Starts a new activity representing an inbound webhook request processing.
    /// </summary>
    /// <param name="policyName">The name of the inbound webhook policy.</param>
    /// <param name="route">The configured route template, or null when the endpoint has none.</param>
    /// <returns>The started <see cref="Activity"/>, or <see langword="null"/> when nobody is listening.</returns>
    public static Activity? StartInboundActivity(string policyName, string? route) {
        Activity? activity = Instance.StartActivity("webhook.inbound.receive", ActivityKind.Server);

        activity?.SetTag("webhook.policy", policyName);
        // The raw request path can carry tenant or secret segments; the route template is bounded.
        if(route is not null) activity?.SetTag("http.route", route);

        return activity;
    }
}
