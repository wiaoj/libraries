using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

using Wiaoj.Polling.Npgsql;

#pragma warning disable IDE0130 // Match the namespace of IPollingBuilder.
namespace Wiaoj.Polling;
#pragma warning restore IDE0130

public static class NpgsqlPollingBuilderExtensions {
    /// <summary>Registers one dedicated PostgreSQL notification listener for the polling host.</summary>
    /// <remarks>Each call adds a listener, including repeated calls for the same database.</remarks>
    public static IPollingBuilder AddNpgsqlWakeSource(this IPollingBuilder builder,
        string connectionString, IReadOnlyDictionary<string, string[]> routes) {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        ArgumentNullException.ThrowIfNull(routes);
        Dictionary<string, string[]> snapshot = new(StringComparer.Ordinal);
        foreach(var (channel, names) in routes) {
            ArgumentNullException.ThrowIfNull(names);
            snapshot.Add(channel, (string[])names.Clone());
        }
        builder.Services.AddSingleton<IWakeSource>(sp => new PostgresWakeSource(connectionString, snapshot,
            sp.GetService<ILogger<PostgresWakeSource>>() ?? NullLogger<PostgresWakeSource>.Instance));
        return builder;
    }
}
