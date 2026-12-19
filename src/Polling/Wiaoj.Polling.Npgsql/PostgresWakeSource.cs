using System.Reflection;
using System.Diagnostics;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.Logging;
using Npgsql;
using Wiaoj.Preconditions;

namespace Wiaoj.Polling.Npgsql;

/// <summary>Translates PostgreSQL notifications into immediate, best-effort polling hints.</summary>
internal sealed partial class PostgresWakeSource : IWakeSource {
    private static readonly string Version =
        typeof(PostgresWakeSource).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? typeof(PostgresWakeSource).Assembly.GetName().Version?.ToString() ?? "1.0.0";
    private static readonly ActivitySource Activities = new(PostgresPollingTelemetry.ActivitySourceName, Version);
    private const int KeepAliveSeconds = 30;
    private static readonly TimeSpan InitialRetryDelay = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan MaximumRetryDelay = TimeSpan.FromSeconds(30);

    private readonly string _connectionString;
    private readonly Dictionary<string, string[]> _routes = new(StringComparer.Ordinal);
    private readonly ILogger<PostgresWakeSource> _logger;

    public PostgresWakeSource(string connectionString, IReadOnlyDictionary<string, string[]> routes,
                              ILogger<PostgresWakeSource> logger) {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        Preca.ThrowIfNull(routes);
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _connectionString = new NpgsqlConnectionStringBuilder(connectionString) {
            Pooling = false, Enlist = false, KeepAlive = KeepAliveSeconds
        }.ConnectionString;
        if(routes.Count == 0)
            throw new ArgumentException("Specify at least one channel.", nameof(routes));
        foreach(var (channel, names) in routes) {
            if(string.IsNullOrWhiteSpace(channel) || channel.Contains('\0') || Encoding.UTF8.GetByteCount(channel) > 63 ||
               names is not { Length: > 0 } || names.Any(string.IsNullOrWhiteSpace))
                throw new ArgumentException("Invalid channel or poller name.", nameof(routes));
            _routes.Add(channel, names.Distinct(StringComparer.Ordinal).ToArray());
        }
    }

    public async Task RunAsync(IPollingControl control, CancellationToken cancellationToken = default) {
        Preca.ThrowIfNull(control);
        using NpgsqlCommandBuilder builder = new();
        string sql = string.Join(";", _routes.Keys.Select(channel => "LISTEN " + builder.QuoteIdentifier(channel)));
        string[] pollers = _routes.Values.SelectMany(names => names).Distinct(StringComparer.Ordinal).ToArray();
        TimeSpan retryDelay = InitialRetryDelay;
        bool reconnecting = false;
        while(!cancellationToken.IsCancellationRequested) {
            try {
                await using NpgsqlConnection connection = new(_connectionString);
                connection.Notification += (_, notification) => {
                    if(!_routes.TryGetValue(notification.Channel, out var names))
                        return;
                    if(names.Length == 1)
                        control.Wake(names[0]);
                    else if(names.Contains(notification.Payload, StringComparer.Ordinal))
                        control.Wake(notification.Payload);
                };
                await ConnectAndListenAsync(connection, sql, reconnecting, cancellationToken).ConfigureAwait(false);
                foreach(string name in pollers)
                    control.Wake(name);
                retryDelay = InitialRetryDelay;
                while(!cancellationToken.IsCancellationRequested)
                    await connection.WaitAsync(cancellationToken).ConfigureAwait(false);
            } catch(Exception error) {
                if(cancellationToken.IsCancellationRequested)
                    return;
                reconnecting = true;
                LogListenerDisconnected(_logger, ErrorCategory(error), retryDelay.TotalSeconds);
                try {
                    await Task.Delay(retryDelay, cancellationToken).ConfigureAwait(false);
                } catch(OperationCanceledException) when(cancellationToken.IsCancellationRequested) {
                    return;
                }
                retryDelay = TimeSpan.FromTicks(Math.Min(MaximumRetryDelay.Ticks, retryDelay.Ticks * 2));
            }
        }
    }

    private static async Task ConnectAndListenAsync(NpgsqlConnection connection, string sql,
                                                    bool reconnecting, CancellationToken cancellationToken) {
        using Activity? activity = Activities.StartActivity("Wiaoj.Polling.Npgsql.ConnectAndListen", ActivityKind.Internal);
        activity?.SetTag("polling.postgres.reconnect", reconnecting);

        try {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            await using var command = new NpgsqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            activity?.SetTag("polling.postgres.outcome", "listening");
        } catch(Exception) when(cancellationToken.IsCancellationRequested) {
            activity?.SetTag("polling.postgres.outcome", "cancelled");
            throw;
        } catch(Exception error) {
            activity?.SetTag("polling.postgres.outcome", "failed");
            activity?.SetTag("error.type", ErrorCategory(error));
            activity?.SetStatus(ActivityStatusCode.Error);
            throw;
        }
    }

    private static string ErrorCategory(Exception error) => error switch {
        PostgresException => "postgres",
        TimeoutException or NpgsqlException { InnerException: TimeoutException } => "timeout",
        SocketException or NpgsqlException { InnerException: SocketException } => "network",
        NpgsqlException => "driver",
        _ => "other"
    };

    [LoggerMessage(EventId = 1100, Level = LogLevel.Warning,
        Message = "PostgreSQL listener disconnected ({ErrorType}); retrying in {Seconds}s.")]
    private static partial void LogListenerDisconnected(ILogger logger, string errorType, double seconds);
}
