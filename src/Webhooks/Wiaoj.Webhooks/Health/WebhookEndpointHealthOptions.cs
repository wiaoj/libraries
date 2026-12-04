using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Wiaoj.Webhooks;

/// <summary>Opt-in failure thresholds for endpoint quarantine.</summary>
public sealed class WebhookEndpointHealthOptions {
    /// <summary>Number of consecutive permanent destination failures required to suspend delivery.</summary>
    public int MaxConsecutivePermanentFailures { get; set; } = 3;

    /// <summary>Optional failed-traffic window; idle endpoints are never quarantined merely by elapsed time.</summary>
    public TimeSpan? MaxTimeWithoutSuccess { get; set; } = TimeSpan.FromDays(7);
}

/// <summary>Registers persistent endpoint health.</summary>
public static class WebhookEndpointHealthBuilderExtensions {
    /// <summary>Enables endpoint quarantine backed by an application-provided persistent store.</summary>
    public static IWebhookBuilder UseEndpointHealth<TStore>(this IWebhookBuilder builder, Action<WebhookEndpointHealthOptions> configure)
        where TStore : class, IWebhookEndpointHealthStore {
        Preca.ThrowIfNull(builder);
        Preca.ThrowIfNull(configure);
        builder.Services.AddOptions<WebhookEndpointHealthOptions>().Configure(configure)
            .Validate(options => options.MaxConsecutivePermanentFailures > 0
                && (options.MaxTimeWithoutSuccess is null || options.MaxTimeWithoutSuccess > TimeSpan.Zero),
                "Webhook endpoint health thresholds must be positive.").ValidateOnStart();
        builder.Services.Replace(ServiceDescriptor.Singleton<IWebhookEndpointHealthStore, TStore>());
        builder.Services.TryAddSingleton<WebhookEndpointHealthMonitor>();
        return builder;
    }
}

/// <summary>Normal dispatch or replay was rejected because the destination was quarantined.</summary>
public sealed class WebhookEndpointSuspendedException(WebhookEndpointId endpointId)
    : InvalidOperationException($"Webhook endpoint '{endpointId}' is suspended. Run a successful diagnostic ping before dispatch.") {
    /// <summary>Gets the affected endpoint.</summary>
    public WebhookEndpointId EndpointId { get; } = endpointId;
}
