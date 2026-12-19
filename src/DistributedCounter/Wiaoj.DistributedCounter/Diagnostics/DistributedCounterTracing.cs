using System.Diagnostics;
using System.Reflection;

namespace Wiaoj.DistributedCounter.Diagnostics;

internal static class DistributedCounterTracing {
    private static readonly string Version =
        typeof(DistributedCounterTracing).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? typeof(DistributedCounterTracing).Assembly.GetName().Version?.ToString()
        ?? "1.0.0";

    public static readonly ActivitySource Source = new("Wiaoj.DistributedCounter", Version);
}