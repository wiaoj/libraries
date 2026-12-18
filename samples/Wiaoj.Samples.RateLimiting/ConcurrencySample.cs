using Wiaoj.RateLimiting;

internal static class ConcurrencySample {
    private sealed record Write(string NamespaceId);

    private static ServiceProvider CreateProvider() {
        ServiceCollection services = new();
        services.AddWiaojRateLimiting(rate => {
            rate.AddConcurrencyPolicy<Write>("all", p => p.MaxConcurrency(1));
            rate.AddConcurrencyPolicy<Write>("writes", p =>
                p.PartitionBy(x => x.NamespaceId).MaxConcurrency(1, maxActiveKeys: 2));
        });
        return services.BuildServiceProvider(validateScopes: true);
    }

    public static void Run() {
        using var provider = CreateProvider();
        var writes = provider.GetRequiredKeyedService<IConcurrencyLimiter<Write>>("writes");
        Write a = new("A");
        if(writes.TryAcquire(a) is not IConcurrencyPermit first) throw new InvalidOperationException();
        using(first) {
            TryWrite(a);
            TryWrite(new("B"));
        }
        TryWrite(a);

        void TryWrite(Write request) {
            switch(writes.TryAcquire(request)) {
                case IConcurrencyPermit permit:
                    using(permit) {
                        Console.WriteLine($"Writing {request.NamespaceId}");
                    }
                    break;
                case RateLimitRejection rejection:
                    Console.WriteLine($"{request.NamespaceId} rejected: {rejection.Reason}");
                    break;
            }
        }
    }

    public static void Measure() {
        using var provider = CreateProvider();
        var root = provider.GetRequiredKeyedService<IConcurrencyLimiter<Write>>("all");
        var partition = provider.GetRequiredKeyedService<IConcurrencyLimiter<Write>>("writes");
        var local = new LocalConcurrencyLimiter(1, 1);
        Write request = new("A");
        Report("Local", () => {
            if(!local.TryAcquire("A", out var lease, CancellationToken.None)) throw new InvalidOperationException();
            lease.Dispose();
        });
        Report("Root", () => AcquireAndRelease(root));
        Report("Partition", () => AcquireAndRelease(partition));

        void AcquireAndRelease(IConcurrencyLimiter<Write> limiter) {
            if(limiter.TryAcquire(request) is not IConcurrencyPermit permit) throw new InvalidOperationException();
            permit.Dispose();
        }

        static void Report(string name, Action action) {
            for(int i = 0; i < 20_000; i++) action();
            const int count = 100_000;
            long start = GC.GetAllocatedBytesForCurrentThread();
            for(int i = 0; i < count; i++) action();
            long allocated = GC.GetAllocatedBytesForCurrentThread() - start;
            Console.WriteLine($"{name}: {(double)allocated / count} B/op");
        }
    }
}
