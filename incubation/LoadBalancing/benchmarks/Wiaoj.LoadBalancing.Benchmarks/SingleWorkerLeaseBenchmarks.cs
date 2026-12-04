using BenchmarkDotNet.Attributes;

namespace Wiaoj.LoadBalancing.Benchmarks;

[MemoryDiagnoser]
public class SingleWorkerLeaseBenchmarks {
    private const int OperationsPerBatch = 256;
    private LeaseWorkload _workload = null!;

    [Params(8, 64)]
    public int EndpointCount { get; set; }

    [Params(SelectionPolicy.RoundRobin, SelectionPolicy.SmoothWeightedRoundRobin, SelectionPolicy.PowerOfTwoChoices)]
    public SelectionPolicy Policy { get; set; }

    [GlobalSetup]
    public void SetUp() => _workload = new(EndpointCount, Policy);

    [Benchmark(OperationsPerInvoke = OperationsPerBatch)]
    public void AcquireAndDispose() => _workload.AcquireAndDispose(OperationsPerBatch);

    [GlobalCleanup]
    public void Cleanup() => _workload.VerifyIdle();
}
