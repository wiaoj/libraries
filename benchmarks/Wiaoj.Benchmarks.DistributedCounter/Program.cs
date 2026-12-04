using BenchmarkDotNet.Running;

namespace Wiaoj.Benchmarks.DistributedCounter;

internal static class Program {
    private static void Main(string[] args) => BenchmarkSwitcher.FromAssembly(typeof(Program).Assembly).Run(args);
}
