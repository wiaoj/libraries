using System.Diagnostics.Metrics;
using BenchmarkDotNet.Attributes;

namespace Wiaoj.LoadBalancing.Benchmarks;

/// <summary>Compares selector cost when the Load Balancing meter is disabled and when a listener drains it.</summary>
[MemoryDiagnoser]
public class InstrumentationOverheadBenchmarks {
    private const int EndpointCount = 8;
    private const int OperationsPerBatch = 256;
    private LeaseWorkload _workload = null!;
    private MeterListener? _listener;

    [Params(false, true)]
    public bool Listen { get; set; }

    [GlobalSetup]
    public void SetUp() {
        _workload = new(EndpointCount, SelectionPolicy.RoundRobin);
        if(!Listen)
            return;
        _listener = new MeterListener {
            InstrumentPublished = static (instrument, listener) => {
                if(instrument.Meter.Name == "Wiaoj.LoadBalancing")
                    listener.EnableMeasurementEvents(instrument);
            }
        };
        _listener.Start();
    }

    [Benchmark(Baseline = true, OperationsPerInvoke = OperationsPerBatch)]
    public void AcquireAndDispose() => _workload.AcquireAndDispose(OperationsPerBatch);

    [GlobalCleanup]
    public void Cleanup() {
        _listener?.Dispose();
        _workload.VerifyIdle();
    }
}
