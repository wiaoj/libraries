using System.Runtime.InteropServices;
using System.Threading.Channels;
using Wiaoj.LoadBalancing;
using Wiaoj.LoadBalancing.HealthChecks;
using Wiaoj.LoadBalancing.Policies;

return await ReadinessMeasurements.RunAsync(args);

internal static class ReadinessMeasurements {
    private static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(25);
    private static readonly TimeSpan Timeout = TimeSpan.FromMilliseconds(80);
    private static readonly TimeSpan Fast = TimeSpan.FromMilliseconds(2);
    private static readonly TimeSpan Slow = TimeSpan.FromMilliseconds(40);
    private const int Rounds = 3;

    public static async Task<int> RunAsync(string[] args) {
        if(args.Any(arg => arg is not ("--wall" or "--details")) || args.Distinct().Count() != args.Length) {
            Console.Error.WriteLine("Usage: dotnet run --project benchmarks/Wiaoj.Benchmarks.LoadBalancing.Readiness -c Release -- [--wall] [--details]");
            return 2;
        }

        bool wall = args.Contains("--wall");
        bool details = args.Contains("--details");
        Console.WriteLine($"Clock={(wall ? "wall" : "virtual")}; runtime={RuntimeInformation.FrameworkDescription}; " +
            $"OS={RuntimeInformation.OSDescription}; arch={RuntimeInformation.ProcessArchitecture}; CPUs={Environment.ProcessorCount}");
        Console.WriteLine($"Rounds={Rounds}; interval={Interval.TotalMilliseconds} ms; timeout={Timeout.TotalMilliseconds} ms; " +
            $"fast={Fast.TotalMilliseconds} ms; slow={Slow.TotalMilliseconds} ms");
        Console.WriteLine("endpoints,profile,round_min_ms,round_max_ms,max_observation_gap_ms," +
            "middle_first_observation_ms,middle_recovery_observation_ms,cooperative_timeouts");
        if(details)
            Console.WriteLine("endpoint_gap,endpoints,profile,index,min_gap_ms,max_gap_ms,age_at_last_round_end_ms");

        foreach(int size in new[] { 8, 64 }) {
            await RunScenarioAsync(size, "fast", -1, Fast, false, wall, details);
            await RunScenarioAsync(size, "slow-head", 0, Slow, false, wall, details);
            await RunScenarioAsync(size, "slow-tail", size - 1, Slow, false, wall, details);
            await RunScenarioAsync(size, "timeout-head", 0, Timeout, true, wall, details);
            await RunScenarioAsync(size, "timeout-tail", size - 1, Timeout, true, wall, details);
        }

        return 0;
    }

    private static async Task RunScenarioAsync(int size, string profile, int delayed, TimeSpan delayedDuration,
        bool cooperativeTimeout, bool wall, bool details) {
        SteppedTimeProvider? virtualClock = wall ? null : new();
        var clock = new ReadinessClock(virtualClock ?? TimeProvider.System, Interval);
        int middle = size / 2;
        EndpointDefinition<int>[] definitions = Enumerable.Range(0, size)
            .Select(index => new EndpointDefinition<int>(EndpointId.From($"e{index}"), index)).ToArray();
        var pool = new EndpointPool<int>(definitions, new EndpointPoolOptions {
            RequireActiveReadiness = true,
            TimeProvider = clock
        });
        var trackedSelector = new LoadBalancer<int>(pool, new RoundRobinPolicy<int>(), new() {
            Filter = (IEndpointState<int> endpoint, in LoadBalancingContext _) => endpoint.Endpoint == middle
        });
        var started = Channel.CreateUnbounded<ProbeRequest>(new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });
        var observations = new ProbeObservation[Rounds, size];
        int nextProbe = 0;
        using CancellationTokenSource safety = new(TimeSpan.FromSeconds(15));
        using CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(safety.Token);

        async ValueTask<bool> ProbeAsync(int endpoint, CancellationToken token) {
            int ordinal = nextProbe++;
            int round = ordinal / size;
            long begin = clock.GetTimestamp();
            ProbeRequest request = new(endpoint, round);
            Check(started.Writer.TryWrite(request), "Could not publish probe start.");
            bool cancelled = false;
            try {
                await request.Finish.Task.WaitAsync(token);
                // The middle endpoint is unavailable in the first round and has recovered
                // once that round's interval is scheduled.
                return endpoint != middle || round != 0;
            } catch(OperationCanceledException) when(token.IsCancellationRequested) {
                cancelled = true;
                throw;
            } finally {
                if(round < Rounds)
                    observations[round, endpoint] = new(begin, clock.GetTimestamp(), cancelled);
            }
        }

        Task monitor = new EndpointReadinessMonitor<int>(pool, ProbeAsync, Interval, Timeout).RunAsync(stop.Token);
        long recoveryStarted = 0;
        long finalPause = 0;
        try {
            AssertReady(trackedSelector, false);
            for(int round = 0; round < Rounds; round++) {
                for(int endpoint = 0; endpoint < size; endpoint++) {
                    ProbeRequest request = await started.Reader.ReadAsync(safety.Token);
                    Check(request.Endpoint == endpoint && request.Round == round,
                        "Readiness monitor did not visit the configured endpoints in serial order.");
                    TimeSpan duration = endpoint == delayed ? delayedDuration : Fast;
                    bool expectTimeout = cooperativeTimeout && endpoint == delayed;
                    if(virtualClock is not null)
                        virtualClock.Advance(duration);
                    else if(!expectTimeout)
                        await Task.Delay(duration, safety.Token);

                    if(!expectTimeout)
                        request.Finish.TrySetResult();
                    // Timeout probes wait cooperatively on the actual monitor deadline.
                }

                long intervalStart = await clock.RoundPauses.Reader.ReadAsync(safety.Token);
                AssertReady(trackedSelector, round != 0);
                if(round == 0)
                    recoveryStarted = intervalStart;
                if(round == Rounds - 1)
                    finalPause = intervalStart;
                else
                    virtualClock?.Advance(Interval);
            }
        } finally {
            stop.Cancel();
            try {
                await monitor.WaitAsync(TimeSpan.FromSeconds(3));
            } catch(OperationCanceledException) when(stop.IsCancellationRequested) {
                // The actual monitor resets readiness on shutdown; no detached probes remain.
            }
        }
        AssertReady(trackedSelector, false);

        double minRound = double.PositiveInfinity;
        double maxRound = 0;
        double maxGap = 0;
        int timeouts = 0;
        for(int round = 0; round < Rounds; round++) {
            double roundMs = Milliseconds(observations[round, 0].Start, observations[round, size - 1].End);
            minRound = Math.Min(minRound, roundMs);
            maxRound = Math.Max(maxRound, roundMs);
            for(int index = 0; index < size; index++) {
                var observation = observations[round, index];
                Check(observation.Cancelled == (cooperativeTimeout && index == delayed), "Unexpected probe cancellation.");
                if(observation.Cancelled)
                    timeouts++;
                if(index != 0)
                    Check(observations[round, index - 1].End <= observation.Start, "Probes overlapped.");
                if(round != 0)
                    maxGap = Math.Max(maxGap, Milliseconds(observations[round - 1, index].End, observation.End));
            }
        }

        double first = Milliseconds(observations[0, 0].Start, observations[0, middle].End);
        double recovery = Milliseconds(recoveryStarted, observations[1, middle].End);
        if(!wall) {
            double extra = delayed >= 0 ? (delayedDuration - Fast).TotalMilliseconds : 0;
            double expectedRound = size * Fast.TotalMilliseconds + extra;
            double expectedFirst = (middle + 1) * Fast.TotalMilliseconds + (delayed >= 0 && delayed < middle ? extra : 0);
            Check(minRound == expectedRound && maxRound == expectedRound, "Virtual active round duration mismatch.");
            Check(maxGap == expectedRound + Interval.TotalMilliseconds, "Virtual observation gap mismatch.");
            Check(first == expectedFirst && recovery == expectedFirst + Interval.TotalMilliseconds,
                "Virtual head/tail observation or recovery timing mismatch.");
        }
        Console.WriteLine(FormattableString.Invariant(
            $"{size},{profile},{minRound:F2},{maxRound:F2},{maxGap:F2},{first:F2},{recovery:F2},{timeouts}"));
        if(details) {
            for(int index = 0; index < size; index++) {
                double firstGap = Milliseconds(observations[0, index].End, observations[1, index].End);
                double secondGap = Milliseconds(observations[1, index].End, observations[2, index].End);
                double age = Milliseconds(observations[Rounds - 1, index].End, finalPause);
                Console.WriteLine(FormattableString.Invariant(
                    $"endpoint_gap,{size},{profile},{index},{Math.Min(firstGap, secondGap):F2},{Math.Max(firstGap, secondGap):F2},{age:F2}"));
            }
        }

        double Milliseconds(long start, long end) => clock.GetElapsedTime(start, end).TotalMilliseconds;
    }

    private static void AssertReady(LoadBalancer<int> selector, bool expected) {
        bool selected = selector.TryAcquire(default, out var lease);
        using(lease)
            Check(selected == expected, "The measured endpoint readiness did not match the probe result.");
    }

    private static void Check(bool condition, string error) {
        if(!condition)
            throw new InvalidOperationException(error);
    }

    private sealed record ProbeRequest(int Endpoint, int Round) {
        public TaskCompletionSource Finish { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private readonly record struct ProbeObservation(long Start, long End, bool Cancelled);

    private sealed class ReadinessClock(TimeProvider source, TimeSpan roundInterval) : TimeProvider {
        public Channel<long> RoundPauses { get; } = Channel.CreateUnbounded<long>(
            new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });
        public override long TimestampFrequency => source.TimestampFrequency;
        public override long GetTimestamp() => source.GetTimestamp();
        public override DateTimeOffset GetUtcNow() => source.GetUtcNow();

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) {
            long begin = GetTimestamp();
            ITimer timer = source.CreateTimer(callback, state, dueTime, period);
            if(dueTime == roundInterval)
                Check(RoundPauses.Writer.TryWrite(begin), "Could not observe readiness round interval.");
            return timer;
        }
    }
}
