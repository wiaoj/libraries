using System.Diagnostics;
using Wiaoj.RateLimiting;

// Single-threaded smoke measurements. Freeze time to keep the admission mix stable.
internal static class PartitionMeasurements {
    private readonly record struct Request(int Tenant, int User, int Device);
    private sealed class Clock : TimeProvider {
        public long Now { get; set; }
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => Now;
    }

    private static readonly TimeSpan Window = TimeSpan.FromMinutes(1);

    public static async Task RunAsync() {
        Clock clock = new();
        for(int depth = 0; depth <= 3; depth++) {
            ServiceCollection services = new();
            services.AddSingleton<TimeProvider>(clock);
            var scope = services.AddWiaojRateLimiting().AddPartitionedPolicy<Request>().UseTokenBucket(int.MaxValue, Window);
            for(int i = 0; i < depth; i++) {
                scope = scope.PartitionBy(x => x.Tenant).UseTokenBucket(int.MaxValue, Window);
            }
            using var provider = services.BuildServiceProvider();
            var limiter = provider.GetRequiredService<IPartitionedRateLimiter<Request>>();
            const int count = 100_000;
            for(int i = 0; i < 20_000; i++) {
                await limiter.TryAcquireAsync(default);
            }
            long baseline = GC.GetAllocatedBytesForCurrentThread();
            long start = Stopwatch.GetTimestamp();
            for(int i = 0; i < count; i++) {
                await limiter.TryAcquireAsync(default);
            }
            double ns = Stopwatch.GetElapsedTime(start).TotalNanoseconds / count;
            double allocated = (GC.GetAllocatedBytesForCurrentThread() - baseline) / (double)count;
            Console.WriteLine($"depth {depth}: {ns:F0} ns/op, {allocated:F0} B/op");
        }

        ServiceCollection headroomServices = new();
        headroomServices.AddSingleton<TimeProvider>(clock);
        headroomServices.AddWiaojRateLimiting(rate =>
            rate.AddPolicy("headroom", policy => policy.UseTokenBucket(1_000_000, Window)));
        using var headroomProvider = headroomServices.BuildServiceProvider();
        var quota = headroomProvider.GetRequiredService<IRateLimiter>().GetPolicy("headroom");
        if(quota is IRateLimitHeadroom headroom) {
            const int count = 100_000;
            if(!(await quota.TryAcquireAsync("probe", 500_000)).IsAllowed) {
                throw new InvalidOperationException("The headroom probe could not spend its initial quota.");
            }
            for(int i = 0; i < 20_000; i++) {
                await headroom.PeekAsync("probe");
            }
            long baseline = GC.GetAllocatedBytesForCurrentThread();
            long start = Stopwatch.GetTimestamp();
            for(int i = 0; i < count; i++) {
                await headroom.PeekAsync("probe");
            }
            double ns = Stopwatch.GetElapsedTime(start).TotalNanoseconds / count;
            double allocated = (GC.GetAllocatedBytesForCurrentThread() - baseline) / (double)count;
            Console.WriteLine($"headroom token bucket: {ns:F0} ns/op, {allocated:F0} B/op");
        }

        ServiceCollection fanoutServices = new();
        fanoutServices.AddSingleton<TimeProvider>(clock);
        fanoutServices.AddWiaojRateLimiting().AddPartitionedPolicy<Request>()
            .PartitionBy(x => x.Tenant).UseTokenBucket(int.MaxValue, Window, 16)
            .PartitionBy(x => x.User).UseTokenBucket(int.MaxValue, Window, 512)
            .PartitionBy(x => x.Device).UseTokenBucket(1, Window, 4096);
        using var fanoutProvider = fanoutServices.BuildServiceProvider();
        var fanout = fanoutProvider.GetRequiredService<IPartitionedRateLimiter<Request>>();
        long idle = GC.GetTotalMemory(true);
        long before = GC.GetAllocatedBytesForCurrentThread();
        int allowed = 0;
        for(int i = 0; i < 32_768; i++) {
            if((await fanout.TryAcquireAsync(new(i % 16, i % 512, i))).IsAllowed) {
                allowed++;
            }
        }
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        long live = GC.GetTotalMemory(true) - idle;
        clock.Now += Window.Ticks;
        long cleanup = Stopwatch.GetTimestamp();
        int removed = fanout.PruneIdle();
        TimeSpan elapsed = Stopwatch.GetElapsedTime(cleanup);
        long retained = GC.GetTotalMemory(true) - idle;
        Console.WriteLine($"allowed {allowed}, allocated {bytes} B, live {live} B, retained {retained} B");
        Console.WriteLine($"pruned {removed} in {elapsed.TotalMilliseconds:F3} ms");
        GC.KeepAlive(fanout);
    }
}
