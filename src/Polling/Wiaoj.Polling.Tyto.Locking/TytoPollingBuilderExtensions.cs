using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Tyto.Locking;
using Wiaoj.Polling.Tyto.Locking;
using Wiaoj.Preconditions;

#pragma warning disable IDE0130 // Namespace does not match folder structure
namespace Wiaoj.Polling;
#pragma warning restore IDE0130 // Namespace does not match folder structure

/// <summary>
/// Extension methods for configuring <c>Tyto.Locking</c> as the distributed leader elector in <see cref="IPollingBuilder"/>.
/// </summary>
public static class TytoPollingBuilderExtensions {
    /// <summary>
    /// Configures <see cref="Wiaoj.Polling"/> to use <see cref="IDistributedLockManager"/> from <c>Tyto.Locking</c>
    /// for distributed leader election, forwarding <see cref="IAsyncLockHandle.LockLostToken"/> for instant failover.
    /// </summary>
    /// <remarks>
    /// Requires <see cref="IDistributedLockManager"/> to be registered in the <see cref="IServiceCollection"/>.
    /// </remarks>
    public static IPollingBuilder UseTytoLeaderElector(this IPollingBuilder builder) {
        Preca.ThrowIfNull(builder);

        builder.Services.Replace(ServiceDescriptor.Singleton<ILeaderElector, TytoLeaderElector>());
        return builder;
    }
}
