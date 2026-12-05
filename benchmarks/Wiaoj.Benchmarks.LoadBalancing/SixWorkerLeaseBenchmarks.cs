using System.Runtime.ExceptionServices;
using BenchmarkDotNet.Attributes;

namespace Wiaoj.LoadBalancing.Benchmarks;

public class SixWorkerLeaseBenchmarks {
    private const int WorkerCount = 6;
    private const int OperationsPerWorker = 4096;
    private LeaseWorkload _workload = null!;
    private Barrier _batch = null!;
    private Thread[] _workers = [];
    private Exception? _failure;
    private bool _stop;

    [Params(8, 64)]
    public int EndpointCount { get; set; }

    [Params(SelectionPolicy.RoundRobin, SelectionPolicy.SmoothWeightedRoundRobin, SelectionPolicy.PowerOfTwoChoices)]
    public SelectionPolicy Policy { get; set; }

    [GlobalSetup]
    public void SetUp() {
        _workload = new(EndpointCount, Policy);
        _failure = null;
        _stop = false;
        _batch = new(WorkerCount + 1);
        _workers = new Thread[WorkerCount];
        int started = 0;
        try {
            for(; started < WorkerCount; started++) {
                _workers[started] = new Thread(Work) {
                    IsBackground = true
                };
                _workers[started].Start();
            }
        } catch {
            _batch.RemoveParticipants(WorkerCount - started);
            StopWorkers(started);
            throw;
        }
    }

    [Benchmark(OperationsPerInvoke = WorkerCount * OperationsPerWorker)]
    public void AcquireAndDispose() {
        _batch.SignalAndWait();
        _batch.SignalAndWait();
        if(Volatile.Read(ref _failure) is { } error)
            ExceptionDispatchInfo.Throw(error);
    }

    [GlobalCleanup]
    public void Cleanup() {
        StopWorkers(_workers.Length);
        _workload.VerifyIdle();
    }

    private void Work() {
        while(true) {
            _batch.SignalAndWait();
            if(Volatile.Read(ref _stop))
                return;

            try {
                _workload.AcquireAndDispose(OperationsPerWorker);
            } catch(Exception error) {
                Interlocked.CompareExchange(ref _failure, error, null);
            } finally {
                _batch.SignalAndWait();
            }
        }
    }

    private void StopWorkers(int started) {
        Volatile.Write(ref _stop, true);
        _batch.SignalAndWait();
        for(int i = 0; i < started; i++)
            _workers[i].Join();
        _workers = [];
        _batch.Dispose();
    }
}
