using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Wiaoj.Ddd.EntityFrameworkCore.Outbox;
using Wiaoj.Serialization;

namespace Wiaoj.Ddd.EntityFrameworkCore;

/// <summary>
/// A builder for configuring EF Core DDD integration options, including Outbox settings and serialization.
/// </summary>
public interface IDddEfCoreOptionsBuilder {
    /// <summary>
    /// Gets whether the background <c>OutboxProcessor</c> hosted service will be registered for this context.
    /// </summary>
    bool IsOutboxProcessorEnabled { get; }

    /// <summary>
    /// Disables the background <c>OutboxProcessor</c> hosted service for this context.
    /// Useful when this DbContext does not need to poll or process outbox messages.
    /// </summary>
    IDddEfCoreOptionsBuilder DisableOutboxProcessor();

    /// <summary>
    /// Configures the Outbox settings (polling interval, batch size, locking, etc.).
    /// </summary>
    IDddEfCoreOptionsBuilder ConfigureOutbox(Action<OutboxOptions> configure);

    /// <summary>
    /// Configures a custom identifier for this processor instance.
    /// Useful for identifying which pod or machine processed the message (e.g. Environment.MachineName).
    /// </summary>
    IDddEfCoreOptionsBuilder UseInstanceId(string instanceId);

    /// <summary>
    /// Uses System.Text.Json as the serializer for Outbox messages with custom options.
    /// </summary>
    /// <param name="configure">An action to configure <see cref="JsonSerializerOptions"/>.</param>
    IDddEfCoreOptionsBuilder UseSystemTextJson(Action<JsonSerializerOptions> configure);

    /// <summary>
    /// Uses a custom serializer for Outbox messages.
    /// </summary>
    /// <param name="factory">A factory that creates the serializer instance.</param>
    IDddEfCoreOptionsBuilder UseSerializer(
        Func<IServiceProvider, ISerializer<DddEfCoreOutboxSerializerKey>> factory);
}
