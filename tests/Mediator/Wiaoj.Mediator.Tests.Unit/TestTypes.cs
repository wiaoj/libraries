namespace Wiaoj.Mediator.Tests.Unit;

public sealed record Ping(string Message) : IRequest<string>;

public sealed class PingHandler : IRequestHandler<Ping, string> {
    public Task<string> Handle(Ping request, CancellationToken cancellationToken = default) {
        return Task.FromResult($"Pong: {request.Message}");
    }
}

public sealed record Boom : IRequest<string>;

public sealed class BoomHandler : IRequestHandler<Boom, string> {
    public Task<string> Handle(Boom request, CancellationToken cancellationToken = default) {
        throw new InvalidOperationException("boom");
    }
}

public sealed class BoomExceptionHandler : IRequestExceptionHandler<Boom, string, Exception> {
    public Task Handle(
        Boom request,
        Exception exception,
        ExceptionContext<string> context,
        CancellationToken cancellationToken = default) {
        context.SetHandled($"recovered: {exception.Message}");
        return Task.CompletedTask;
    }
}

public sealed class BehaviorLog {
    public List<string> Entries { get; } = [];
}

public sealed class RecordingBehavior<TRequest, TResponse>(BehaviorLog log) : IPipelineBehavior<TRequest, TResponse>
    where TRequest : IRequest<TResponse> {

    public async Task<TResponse> Handle(
        TRequest request,
        RequestHandlerDelegate<TResponse> next,
        CancellationToken cancellationToken = default) {
        log.Entries.Add(typeof(TRequest).Name);
        return await next();
    }
}

public sealed class PingPreProcessor(BehaviorLog log) : IRequestPreProcessor<Ping, string> {
    public Task Process(Ping request, CancellationToken cancellationToken = default) {
        log.Entries.Add("pre");
        return Task.CompletedTask;
    }
}

public sealed class PingPostProcessor(BehaviorLog log) : IRequestPostProcessor<Ping, string> {
    public Task Process(Ping request, string response, CancellationToken cancellationToken = default) {
        log.Entries.Add("post");
        return Task.CompletedTask;
    }
}
