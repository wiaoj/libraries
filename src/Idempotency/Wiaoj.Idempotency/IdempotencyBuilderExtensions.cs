using Microsoft.Extensions.DependencyInjection;

namespace Wiaoj.Idempotency;

/// <summary>Registration extensions for the idempotency builder.</summary>
public static class IdempotencyBuilderExtensions {
    /// <summary>Registers the in-process store when no other default store is registered.</summary>
    /// <param name="builder">The idempotency builder.</param>
    /// <returns>The same builder, for chaining.</returns>
    /// <remarks>Claims do not survive a process restart or coordinate multiple replicas.</remarks>
    public static IIdempotencyBuilder UseInMemory(this IIdempotencyBuilder builder) {
        Preca.ThrowIfNull(builder);
        builder.Services.AddInMemoryIdempotencyStore();
        return builder;
    }
}
