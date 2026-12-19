using Microsoft.Extensions.Http;
using Microsoft.Extensions.Options;

namespace Wiaoj.Resilience.Http.Internal;

internal sealed class HttpRetryOwnershipFilter(IOptionsMonitor<HttpRetryOwnershipOptions> options) : IHttpMessageHandlerBuilderFilter {
    public Action<HttpMessageHandlerBuilder> Configure(Action<HttpMessageHandlerBuilder> next) => builder => {
        next(builder);
        if(options.Get(builder.Name).Required) {
            // Do not reject inside Configure: the factory does not yet own the assembled
            // handler chain. An outer filter may also add layers after its call to next.
            builder.AdditionalHandlers.Insert(0, new HttpRetryOwnershipGuard(builder.Name, builder.AdditionalHandlers));
        }
    };
}
