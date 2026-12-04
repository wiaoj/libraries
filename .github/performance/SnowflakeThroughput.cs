using System;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Wiaoj.Primitives.Snowflake;

// Diagnostic only: use the same workload as node 7 in SnowflakePerformanceTests.
// The original integration with the test runner and its threshold stay unchanged.
const int warmup = 50_000;
const int operations = 3_000_000;
const int minimum = 8_000_000;
var generator = new SnowflakeGenerator(new SnowflakeOptions { NodeId = 7 });

for (int index = 0; index < warmup; index++)
    generator.NextId();

var timer = Stopwatch.StartNew();
for (int index = 0; index < operations; index++)
    generator.NextId();
timer.Stop();

Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
    $"runtime={RuntimeInformation.FrameworkDescription} operations={operations} elapsed_ms={timer.Elapsed.TotalMilliseconds:F3} ops_per_sec={operations / timer.Elapsed.TotalSeconds:F0} test_threshold={minimum}"));
