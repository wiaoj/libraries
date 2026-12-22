using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Wiaoj.Ddd.EntityFrameworkCore;
using Wiaoj.Ddd.EntityFrameworkCore.DependencyInjection;
using Wiaoj.Ddd.EntityFrameworkCore.Internal;
using Wiaoj.Ddd.EntityFrameworkCore.Internal.Claim;
using Wiaoj.Ddd.EntityFrameworkCore.Outbox;
using Wiaoj.Preconditions;

namespace Wiaoj.Ddd;

/// <summary>
/// EF Core extension methods for <see cref="IDddBuilder"/>.
/// </summary>
public static class DddEfCoreBuilderExtensions {
    /// <param name="builder">The DDD builder.</param>
    extension(IDddBuilder builder) {
        /// <summary>
        /// Registers EF Core interceptors for auditing, domain event processing, and the Outbox pattern using default configuration.
        /// </summary>
        /// <remarks>
        /// This overload uses default <see cref="OutboxOptions"/> and defaults to System.Text.Json for serialization.
        /// </remarks>
        /// <typeparam name="TContext">The concrete <see cref="DbContext"/> type.</typeparam>
        /// <returns>The <see cref="IDddBuilder"/> instance for chaining.</returns>
        public IDddBuilder AddEntityFrameworkCore<TContext>() where TContext : DbContext {
            return builder.AddEntityFrameworkCore<TContext>(_ => { });
        }

        /// <summary>
        /// Registers EF Core interceptors for auditing, domain event processing, and the Outbox pattern with custom configuration.
        /// </summary>
        /// <typeparam name="TContext">The concrete <see cref="DbContext"/> type.</typeparam>
        /// <param name="configure">A builder action to configure <see cref="OutboxOptions"/> and the serializer.</param>
        /// <returns>The <see cref="IDddBuilder"/> instance for chaining.</returns>
        /// <exception cref="ArgumentNullException">Thrown if <paramref name="configure"/> is null.</exception>
        public IDddBuilder AddEntityFrameworkCore<TContext>(Action<IDddEfCoreOptionsBuilder> configure)
            where TContext : DbContext {
            Preca.ThrowIfNull(configure);

            builder.Services.TryAddSingleton<TimeProvider>(TimeProvider.System);

            // Outbox plumbing shared by every context: alias resolution, the handler fan-out catalog, and the
            // per-provider claim strategy cache.
            // The registry is seeded from the registered post-commit handlers, because those name exactly the
            // event types that can have outbox rows. Seeding at enqueue time instead would leave a row written
            // before a restart unresolvable on the first poll after it — and unresolvable means dead-lettered.
            // The service collection is captured, not copied: the factory runs after registration is complete,
            // so it sees handlers added after this call too.
            IServiceCollection registrations = builder.Services;

            builder.Services.TryAddSingleton<IOutboxAliasRegistry>(_ => {
                OutboxAliasRegistry registry = new();

                foreach(ServiceDescriptor descriptor in registrations) {
                    if(descriptor.ServiceType.IsGenericType
                        && descriptor.ServiceType.GetGenericTypeDefinition() == typeof(IPostDomainEventHandler<>)) {
                        registry.Register(descriptor.ServiceType.GetGenericArguments()[0]);
                    }
                }

                return registry;
            });
            builder.Services.TryAddSingleton<OutboxHandlerCatalog>();
            builder.Services.TryAddSingleton<OutboxClaimStrategyFactory>();
            builder.Services.TryAddSingleton<OutboxSignal<TContext>>();

            // Singleton interceptors attached per-context via UseDddInterceptors<TContext>. AuditInterceptor is
            // context-agnostic (one shared instance); the dispatcher is one instance per context type so each
            // context only receives its own — no per-save context filtering required.
            builder.Services.TryAddSingleton<AuditInterceptor>();
            builder.Services.TryAddSingleton<DomainEventDispatcherInterceptor<TContext>>();

            DddEfCoreOptionsBuilder optionsBuilder = new(builder.Services);

            configure.Invoke(optionsBuilder);

            optionsBuilder.Build();

            if(optionsBuilder.IsOutboxProcessorEnabled) {
                builder.Services.AddHostedService<OutboxProcessor<TContext>>();
            }

            return builder;
        }
    }
}
