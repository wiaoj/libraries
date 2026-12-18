using Wiaoj.RateLimiting;

internal static class ConcurrencySample {
    private sealed record Write(string NamespaceId, int Catalog = 1, string Locale = "tr", bool IsBootstrap = false);

    private enum Shape { Root, Partition, Nested }

    private static ServiceProvider CreateProvider(Shape shape = Shape.Nested) {
        ServiceCollection services = new();
        services.AddWiaojRateLimiting(rate => {
            if(shape == Shape.Nested) rate.AddConcurrencyPolicy<Write>(policy => {
                policy.MaxConcurrency(8);
                policy.When(x => x.IsBootstrap, bootstrap => bootstrap.MaxConcurrency(1));
                policy.PartitionBy(x => x.NamespaceId, ns => {
                    ns.MaxConcurrency(2);
                    ns.PartitionBy(x => (x.Catalog, x.Locale)).MaxConcurrency(1);
                });
            });
            else if(shape == Shape.Root) rate.AddConcurrencyPolicy<Write>(p => p.MaxConcurrency(1));
            else rate.AddConcurrencyPolicy<Write>(p =>
                p.PartitionBy(x => x.NamespaceId).MaxConcurrency(1, maxActiveKeys: 2));
        });
        return services.BuildServiceProvider(validateScopes: true);
    }

    public static void Run() {
        using var provider = CreateProvider();
        var writes = provider.GetRequiredService<IConcurrencyLimiter<Write>>();
        Write a = new("A", IsBootstrap: true);
        if(writes.TryAcquire(a) is not IConcurrencyPermit first) throw new InvalidOperationException();
        using(first) {
            TryWrite(new("B", IsBootstrap: true));
            TryWrite(new("A"));
            TryWrite(new("A", 2));
            TryWrite(new("B"));
        }
        TryWrite(a);

        void TryWrite(Write request) {
            switch(writes.TryAcquire(request)) {
                case IConcurrencyPermit permit:
                    using(permit) {
                        Console.WriteLine($"Writing {request.NamespaceId}/{request.Catalog} bootstrap={request.IsBootstrap}");
                    }
                    break;
                case RateLimitRejection rejection:
                    Console.WriteLine($"{request.NamespaceId}/{request.Catalog} bootstrap={request.IsBootstrap} rejected: {rejection.Reason}");
                    break;
            }
        }
    }

    public static void Measure() {
        using var provider = CreateProvider();
        using var rootProvider = CreateProvider(Shape.Root);
        using var partitionProvider = CreateProvider(Shape.Partition);
        var root = rootProvider.GetRequiredService<IConcurrencyLimiter<Write>>();
        var partition = partitionProvider.GetRequiredService<IConcurrencyLimiter<Write>>();
        var nested = provider.GetRequiredService<IConcurrencyLimiter<Write>>();
        var local = new LocalConcurrencyLimiter(1, 1);
        Write request = new("A");
        Report("Local", () => {
            if(!local.TryAcquire("A", out var lease, CancellationToken.None)) throw new InvalidOperationException();
            lease.Dispose();
        });
        Report("Root", () => AcquireAndRelease(root));
        Report("Partition", () => AcquireAndRelease(partition));
        Report("Nested", () => AcquireAndRelease(nested));

        void AcquireAndRelease(IConcurrencyLimiter<Write> limiter) {
            if(limiter.TryAcquire(request) is not IConcurrencyPermit permit) throw new InvalidOperationException();
            permit.Dispose();
        }

        static void Report(string name, Action action) {
            for(int i = 0; i < 20_000; i++) action();
            const int count = 100_000;
            long started = System.Diagnostics.Stopwatch.GetTimestamp();
            long start = GC.GetAllocatedBytesForCurrentThread();
            for(int i = 0; i < count; i++) action();
            long allocated = GC.GetAllocatedBytesForCurrentThread() - start;
            double ns = System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalNanoseconds / count;
            Console.WriteLine($"{name}: {ns:F0} ns/op, {(double)allocated / count} B/op");
        }
    }
}
