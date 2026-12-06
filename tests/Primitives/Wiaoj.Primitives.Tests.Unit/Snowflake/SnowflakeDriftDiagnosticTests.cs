using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Wiaoj.Primitives.Snowflake;

namespace Wiaoj.Primitives.Tests.Unit.Snowflake;

public sealed class SnowflakeDriftDiagnosticTests {
    private const string OutputVariable = "WIAOJ_SNOWFLAKE_DRIFT_REPORT";
    public static bool Enabled => !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(OutputVariable));

    [Fact(Skip = "Set WIAOJ_SNOWFLAKE_DRIFT_REPORT to run the non-gating A/B measurement.", SkipUnless = nameof(Enabled))]
    public void Measure_single_thread_drift_wait_policy() {
        string output = Environment.GetEnvironmentVariable(OutputVariable)!;
        using Process process = Process.GetCurrentProcess();
        using StreamWriter report = new(output);
        Write($"runtime={RuntimeInformation.FrameworkDescription} os={RuntimeInformation.OSDescription} arch={RuntimeInformation.ProcessArchitecture} cpus={Environment.ProcessorCount} stopwatch_hz={Stopwatch.Frequency}");
        for(int repeat = 0; repeat < 3; repeat++) {
            // Rotate ordering to reduce an advantage from JIT and machine temperature.
            for(int index = 0; index < 4; index++) {
                int scenario = (repeat + index) % 4;
                bool noSleep = (scenario & 1) != 0;
                long drift = scenario < 2 ? 0 : new SnowflakeOptions().MaxDriftMs;
                SnowflakeOptions options = new() { MaxDriftMs = drift };
                if(noSleep) {
                    SnowflakeDiagnosticNoSleep generator = new(options);
                    Run(generator.NextId, () => generator.DriftWaits, "drift-no-sleep1", drift, repeat);
                }
                else {
                    SnowflakeDiagnosticDefault generator = new(options);
                    Run(generator.NextId, () => generator.DriftWaits, "default", drift, repeat);
                }
            }
        }

        long[] sleep = new long[64];
        for(int i = 0; i < sleep.Length; i++) {
            long started = Stopwatch.GetTimestamp();
            Thread.Sleep(1);
            sleep[i] = Stopwatch.GetTimestamp() - started;
        }
        Write($"sleep_1ms_probe samples={sleep.Length} {Percentiles(sleep)}");

        void Run(Func<SnowflakeId> next, Func<long> driftWaits, string policy, long maxDrift, int repeat) {
            CancellationToken cancellation = TestContext.Current.CancellationToken;
            // Warm by beginning real throughput; preserve the finite drift credit as part of the observation.
            TimeSpan startCpu = process.TotalProcessorTime;
            Stopwatch wall = Stopwatch.StartNew();
            long operations = 0;
            long opsAfterFirstSecond = 0;
            long waitsAfterFirstSecond = 0;
            TimeSpan windowStart = TimeSpan.Zero;
            SnowflakeId previous = default;
            do {
                cancellation.ThrowIfCancellationRequested();
                for(int i = 0; i < 128; i++)
                    previous = next();
                operations += 128;
                if(windowStart == TimeSpan.Zero && wall.Elapsed >= TimeSpan.FromSeconds(1)) {
                    windowStart = wall.Elapsed;
                    opsAfterFirstSecond = operations;
                    waitsAfterFirstSecond = driftWaits();
                }
            } while(wall.Elapsed < TimeSpan.FromSeconds(3));
            wall.Stop();
            TimeSpan cpu = process.TotalProcessorTime - startCpu;
            TimeSpan lateWindow = wall.Elapsed - windowStart;
            double steadyOps = lateWindow > TimeSpan.Zero ? (operations - opsAfterFirstSecond) / lateWindow.TotalSeconds : 0;
            long waits = driftWaits();
            Write(FormattableString.Invariant($"throughput repeat={repeat + 1} policy={policy} max_drift_ms={maxDrift} operations={operations} elapsed_ms={wall.Elapsed.TotalMilliseconds:F3} cpu_ms={cpu.TotalMilliseconds:F3} ops_sec={operations / wall.Elapsed.TotalSeconds:F0} after_first_sec_ops_sec={steadyOps:F0} drift_wait_calls={waits} after_first_sec_drift_wait_calls={waits - waitsAfterFirstSecond}"));

            // Time only sequence-rollover candidates, not every ID or the throughput loop.
            // A naturally advancing clock can still make a boundary candidate non-blocking.
            List<long> samples = [];
            wall.Restart();
            while(wall.Elapsed < TimeSpan.FromSeconds(1)) {
                cancellation.ThrowIfCancellationRequested();
                for(int i = 0; i < 256; i++) {
                    if((previous.Value & 4095) == 4095) {
                        long start = Stopwatch.GetTimestamp();
                        previous = next();
                        samples.Add(Stopwatch.GetTimestamp() - start);
                    }
                    else {
                        previous = next();
                    }
                }
            }
            Write($"boundary_latency repeat={repeat + 1} policy={policy} max_drift_ms={maxDrift} samples={samples.Count} {Percentiles(samples.ToArray())}");
        }

        void Write(string line) {
            report.WriteLine(line);
            report.Flush();
        }
    }

    private static string Percentiles(long[] values) {
        if(values.Length == 0) return "p50_us=NA p95_us=NA p99_us=NA max_us=NA";
        Array.Sort(values);
        double At(double fraction) => values[(int)Math.Ceiling(fraction * values.Length) - 1] * 1_000_000.0 / Stopwatch.Frequency;
        return string.Create(CultureInfo.InvariantCulture, $"p50_us={At(0.5):F2} p95_us={At(0.95):F2} p99_us={At(0.99):F2} max_us={At(1):F2}");
    }
}
