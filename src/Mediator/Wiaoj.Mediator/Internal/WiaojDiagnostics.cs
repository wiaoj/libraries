using System.Reflection;
using System.Diagnostics;

namespace Wiaoj.Mediator.Internal;
internal static class WiaojDiagnostics {
    public const string ActivitySourceName = "Wiaoj.Mediator";
    private static readonly string Version =
        typeof(WiaojDiagnostics).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? typeof(WiaojDiagnostics).Assembly.GetName().Version?.ToString() ?? "1.0.0";
    public static readonly ActivitySource Source = new(ActivitySourceName, Version);
}