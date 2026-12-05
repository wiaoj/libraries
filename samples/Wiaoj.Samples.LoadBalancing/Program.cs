using System.Diagnostics;
using System.Text;

Console.OutputEncoding = Encoding.UTF8;

(string Name, Func<CancellationToken, Task> Run)[] scenarios = [
    ("manual", ManualPoolDemo.RunAsync),
    ("http", HttpEchoDemo.RunAsync),
    ("di", DependencyInjectionDemo.RunAsync),
    ("coalescing", CoalescingDemo.RunAsync),
    ("readiness", ReadinessDemo.RunAsync),
    ("slow-start", SlowStartDemo.RunAsync),
    ("telemetry", TelemetryDemo.RunWithoutExportAsync),
    ("telemetry-otlp", TelemetryDemo.RunWithExportAsync),
    ("chaos-otlp", ChaosTelemetryDemo.RunAsync)
];

string requested = args.Length == 0 ? "all" : args[0];
if(args.Length > 1 || (requested != "all" && !scenarios.Any(scenario => scenario.Name == requested))) {
    Console.Error.WriteLine("Expected: all, manual, http, di, coalescing, readiness, slow-start, telemetry, telemetry-otlp, or chaos-otlp.");
    return 2;
}

using CancellationTokenSource lifetime = new();
if(!Debugger.IsAttached)
    lifetime.CancelAfter(TimeSpan.FromSeconds(20));

foreach(var scenario in scenarios) {
    if(requested == "all" ? (scenario.Name is "telemetry-otlp" or "chaos-otlp") : scenario.Name != requested)
        continue;

    Console.WriteLine($"=== {scenario.Name} ===");
    await scenario.Run(lifetime.Token);
}
return 0;
