using BenchmarkDotNet.Attributes;

namespace Wiaoj.LoadBalancing.Benchmarks;

/// <summary>Compares the synchronous selector with zero, endpoint-only and aggregate capacity configuration.</summary>
[MemoryDiagnoser]
[ThreadingDiagnoser]
public class SynchronousCapacityPathBenchmarks {
    private const int EndpointCount = 8;
    private const int OperationsPerBatch = 256;
    private LeaseWorkload _unconfigured = null!;
    private LeaseWorkload _endpointOnly = null!;
    private LeaseWorkload _aggregate = null!;

    [GlobalSetup]
    public void SetUp() {
        _unconfigured = new(EndpointCount, SelectionPolicy.RoundRobin);
        _endpointOnly = new(EndpointCount, SelectionPolicy.RoundRobin,
            new EndpointPoolOptions { DefaultEndpointMaxInFlight = 64 });
        _aggregate = new(EndpointCount, SelectionPolicy.RoundRobin,
            new EndpointPoolOptions { DefaultEndpointMaxInFlight = 64, MaxInFlight = 128 });
    }

    [Benchmark(Baseline = true, OperationsPerInvoke = OperationsPerBatch)]
    public void Unconfigured() => _unconfigured.AcquireAndDispose(OperationsPerBatch);

    [Benchmark(OperationsPerInvoke = OperationsPerBatch)]
    public void EndpointOnly() => _endpointOnly.AcquireAndDispose(OperationsPerBatch);

    [Benchmark(OperationsPerInvoke = OperationsPerBatch)]
    public void EndpointAndPool() => _aggregate.AcquireAndDispose(OperationsPerBatch);

    [GlobalCleanup]
    public void Cleanup() {
        _unconfigured.VerifyIdle();
        _endpointOnly.VerifyIdle();
        _aggregate.VerifyIdle();
    }
}
