namespace Wiaoj.LoadBalancing.Internal;

internal readonly record struct EndpointCheckAllowed;
internal readonly record struct EndpointCheckRejected<TRejection>(TRejection Reason);
internal readonly union EndpointCheckDecision<TRejection>(EndpointCheckAllowed, EndpointCheckRejected<TRejection>);
