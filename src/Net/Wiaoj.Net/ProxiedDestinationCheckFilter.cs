using Microsoft.Extensions.Http;
using Microsoft.Extensions.Options;

namespace Wiaoj.Net;

internal sealed class ProxiedDestinationCheckRegistry {
    public HashSet<string> ClientNames { get; } = new(StringComparer.Ordinal);
}

/// <summary>Validates the opt-in proxy clients' composed primary transport without changing its settings.</summary>
internal sealed class ProxiedDestinationCheckFilter(IOptions<ProxiedDestinationCheckRegistry> registry) : IHttpMessageHandlerBuilderFilter {
    public Action<HttpMessageHandlerBuilder> Configure(Action<HttpMessageHandlerBuilder> next) {
        return builder => {
            next(builder);

            if(builder.Name is null || !registry.Value.ClientNames.Contains(builder.Name)) {
                return;
            }

            HttpMessageHandler primary = builder.PrimaryHandler;
            bool noAutomaticRedirects = primary switch {
                SocketsHttpHandler sockets => !sockets.AllowAutoRedirect,
                HttpClientHandler framework when framework.GetType() == typeof(HttpClientHandler) => !framework.AllowAutoRedirect,
                _ => false
            };
            if(!noAutomaticRedirects) {
                throw new InvalidOperationException(
                    $"The HttpClient '{builder.Name}' uses AddProxiedDestinationCheck. Its primary handler must be " +
                    "SocketsHttpHandler or the framework HttpClientHandler with AllowAutoRedirect set to false.");
            }
        };
    }
}
