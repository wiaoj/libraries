using Microsoft.Extensions.Http;
using Microsoft.Extensions.Options;

namespace Wiaoj.Resilience.Http.Internal;

internal sealed class HttpRetryOwnershipFilter(IOptionsMonitor<HttpRetryOwnershipOptions> options) : IHttpMessageHandlerBuilderFilter {
    public Action<HttpMessageHandlerBuilder> Configure(Action<HttpMessageHandlerBuilder> next) => builder => {
        next(builder);
        if(!options.Get(builder.Name).Required) {
            return;
        }

        int retryOwners = 0;
        foreach(DelegatingHandler handler in builder.AdditionalHandlers) {
            if(handler is HttpResilienceDelegatingHandler wiaojHandler) {
                retryOwners += wiaojHandler.RetryOwnerCount;
                if(retryOwners > 1) {
                    throw new InvalidOperationException(
                        $"HTTP client '{builder.Name}' registers more than one active Wiaoj retry layer. Choose a single retry owner.");
                }
            }
        }
    };
}
