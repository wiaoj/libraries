using System.Linq;
using System.Threading.Tasks;
using BenchmarkDotNet.Running;

namespace Wiaoj.Benchmarks.DistributedCounter;

internal static class Program {
    private static async Task<int> Main(string[] args) {
        if(args is ["--redis-workload", ..]) return await RedisCompletedWorkload.RunAsync(args[1..]);

        return BenchmarkSwitcher.FromAssembly(typeof(Program).Assembly).Run(args)
            .Any(summary => summary.HasCriticalValidationErrors || summary.Reports.Any(report => !report.Success)) ? 1 : 0;
    }
}
