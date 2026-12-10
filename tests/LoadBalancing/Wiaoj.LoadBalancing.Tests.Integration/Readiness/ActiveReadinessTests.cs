using System.Net;
using System.Reflection;
using System.Threading.Channels;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Wiaoj.LoadBalancing.HealthChecks;
using Wiaoj.LoadBalancing.Policies;
using Wiaoj.LoadBalancing.Tests.Integration.Fixtures;
using Xunit;

namespace Wiaoj.LoadBalancing.Tests.Integration.Lifecycle;

[Trait("Category", "Lifecycle")]
public sealed class ActiveReadinessTests {
    private static readonly EndpointId Backend = EndpointId.From("backend");
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(1);
    private static CancellationToken TestCancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ReadinessGuardsPreserveExceptionTypesAndParameterNames() {
        static ValueTask<bool> NoWork(string endpoint, CancellationToken token) => ValueTask.FromResult(false);
        EndpointPool<string> pool = new([new(Backend, "ordinary")]);

        Assert.Equal("pool", Assert.Throws<ArgumentNullException>(() =>
            new EndpointReadinessMonitor<string>(null!, NoWork, Interval, Timeout)).ParamName);
        Assert.Equal("probe", Assert.Throws<ArgumentNullException>(() =>
            new EndpointReadinessMonitor<string>(pool, null!, Interval, Timeout)).ParamName);
        Assert.Equal("interval", Assert.Throws<ArgumentOutOfRangeException>(() =>
            new EndpointReadinessMonitor<string>(pool, NoWork, TimeSpan.Zero, Timeout)).ParamName);
        Assert.Equal("path", Assert.Throws<ArgumentNullException>(() =>
            new HttpEndpointReadinessProbe(null!)).ParamName);
        Assert.Equal("path", Assert.Throws<ArgumentException>(() =>
            new HttpEndpointReadinessProbe("ready")).ParamName);
        using var probe = new HttpEndpointReadinessProbe("/ready");
        Assert.Equal("endpoint", (await Assert.ThrowsAsync<ArgumentNullException>(() =>
            probe.CheckAsync(null!, TestCancellation).AsTask())).ParamName);
    }

    [Fact]
    public async Task ReadinessIsOffByDefaultAndMonitorRequiresOptIn() {
        EndpointPool<string> pool = new([new(Backend, "ordinary")]);
        LoadBalancer<string> selector = new(pool, new RoundRobinPolicy<string>());
        using var lease = Acquire(selector);
        var monitor = new EndpointReadinessMonitor<string>(pool, (_, _) => ValueTask.FromResult(true), Interval, Timeout);
        await Assert.ThrowsAsync<InvalidOperationException>(() => monitor.RunAsync(TestCancellation));
        Assert.True(lease.State.IsEnabled);
    }

    [Fact]
    public async Task ReplacementAndReEnableRequireAFreshProbeAndStoppingClearsReadiness() {
        ManualClock clock = new();
        ProbeQueue probes = new();
        EndpointPool<string> pool = NewPool(clock);
        LoadBalancer<string> selector = new(pool, new RoundRobinPolicy<string>());
        using CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(TestCancellation);
        var monitor = new EndpointReadinessMonitor<string>(pool, probes.ProbeAsync, Interval, Timeout);
        Task run = monitor.RunAsync(stop.Token);
        try {
            AssertUnready(selector);
            ProbeCall old = await probes.NextAsync();
            Assert.Equal("old", old.Endpoint);
            await Assert.ThrowsAsync<InvalidOperationException>(() => monitor.RunAsync(TestCancellation));
            pool.UpdateEndpoints([new(Backend, "new")]);
            old.Reply.SetResult(true);
            await clock.ScheduledAsync(Interval);
            AssertUnready(selector);

            clock.Advance(Interval);
            ProbeCall replacement = await probes.NextAsync();
            Assert.Equal("new", replacement.Endpoint);
            Assert.True(pool.SetEnabled(Backend, false));
            Assert.True(pool.SetEnabled(Backend, true));
            replacement.Reply.SetResult(true);
            await clock.ScheduledAsync(Interval);
            AssertUnready(selector);

            clock.Advance(Interval);
            (await probes.NextAsync()).Reply.SetResult(true);
            await clock.ScheduledAsync(Interval);
            using(var lease = Acquire(selector))
                Assert.Equal("new", lease.Endpoint);

            Assert.True(await pool.DrainAsync(Backend, TestCancellation));
            Assert.False(selector.TryAcquire(default, out _, out var draining));
            Assert.Equal(1, draining.Draining);
            Assert.True(pool.SetEnabled(Backend, true));
            AssertUnready(selector);

            clock.Advance(Interval);
            (await probes.NextAsync()).Reply.SetResult(true);
            await clock.ScheduledAsync(Interval);
            using var final = Acquire(selector);
        } finally {
            await StopAsync(stop, run);
        }
        AssertUnready(selector);
    }

    [Fact]
    public async Task CooldownInvalidatesReadinessAndRequiresAProbeBeforeOneRealRecoveryRequest() {
        ManualClock clock = new();
        ProbeQueue probes = new();
        EndpointPool<string> pool = NewPool(clock, new PassiveHealthOptions {
            FailureThreshold = 1,
            Cooldown = TimeSpan.FromSeconds(3)
        });
        LoadBalancer<string> selector = new(pool, new RoundRobinPolicy<string>());
        using CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(TestCancellation);
        Task run = new EndpointReadinessMonitor<string>(pool, probes.ProbeAsync, Interval, Timeout).RunAsync(stop.Token);
        try {
            (await probes.NextAsync()).Reply.SetResult(true);
            await clock.ScheduledAsync(Interval);
            clock.Advance(Interval);
            ProbeCall beforeCooldown = await probes.NextAsync();
            using(var failure = Acquire(selector))
                Assert.True(Assert.IsAssignableFrom<IEndpointObservation>(failure).TryRecord(EndpointObservation.BackendFailure));
            beforeCooldown.Reply.SetResult(true);
            await clock.ScheduledAsync(Interval);

            Assert.False(selector.TryAcquire(default, out _, out var cooling));
            Assert.Equal(1, cooling.Cooling);
            clock.Advance(Interval);
            await clock.ScheduledAsync(Interval);
            Assert.False(probes.HasPending);
            clock.Advance(Interval);
            ProbeCall fresh = await probes.NextAsync();
            AssertUnready(selector);
            fresh.Reply.SetResult(true);
            await clock.ScheduledAsync(Interval);

            using var recovery = Acquire(selector);
            Assert.False(selector.TryAcquire(default, out _, out var gated));
            Assert.Equal(1, gated.Cooling);
            Assert.True(Assert.IsAssignableFrom<IEndpointObservation>(recovery).TryRecord(EndpointObservation.Responded));
            using var admitted = Acquire(selector);
        } finally {
            await StopAsync(stop, run);
        }
    }

    [Fact]
    public async Task ProbeTimeoutMakesBackendUnreadyAndStopCancelsTheActiveProbe() {
        ManualClock clock = new();
        ProbeQueue probes = new();
        EndpointPool<string> pool = NewPool(clock);
        LoadBalancer<string> selector = new(pool, new RoundRobinPolicy<string>());
        using CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(TestCancellation);
        Task run = new EndpointReadinessMonitor<string>(pool, probes.ProbeAsync, Interval, Timeout).RunAsync(stop.Token);
        try {
            (await probes.NextAsync()).Reply.SetResult(true);
            await clock.ScheduledAsync(Interval);
            using(var initial = Acquire(selector))
                Assert.Equal("old", initial.Endpoint);

            clock.Advance(Interval);
            ProbeCall expired = await probes.NextAsync();
            clock.Advance(Timeout);
            await clock.ScheduledAsync(Interval);
            Assert.True(expired.Cancelled.Task.IsCompletedSuccessfully);
            AssertUnready(selector);

            clock.Advance(Interval);
            ProbeCall active = await probes.NextAsync();
            stop.Cancel();
            await active.Cancelled.Task.WaitAsync(TestCancellation);
        } finally {
            await StopAsync(stop, run);
        }
        AssertUnready(selector);
        Assert.False(probes.HasPending);
    }

    [Theory]
    [InlineData("Transient")]
    [InlineData("Configuration")]
    [InlineData("Unexpected")]
    public async Task FailedCustomProbeDoesNotResetOrSkipTheHealthySibling(string reason) {
        ManualClock clock = new();
        var healthy = EndpointId.From("healthy");
        var pool = new EndpointPool<string>([new(Backend, "bad"), new(healthy, "healthy")],
            new EndpointPoolOptions { RequireActiveReadiness = true, TimeProvider = clock });
        var selector = new LoadBalancer<string>(pool, new RoundRobinPolicy<string>());
        var log = new ProbeLogger();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestCancellation);
        int seenHealthy = 0;
        var monitor = new EndpointReadinessMonitor<string>(pool, (endpoint, _) => {
            if(endpoint == "healthy") {
                seenHealthy++;
                return ValueTask.FromResult(true);
            }
            Exception error = reason switch {
                "Transient" => new HttpRequestException("sensitive synthetic detail"),
                "Configuration" => new ArgumentException("sensitive synthetic detail"),
                _ => new FormatException("sensitive synthetic detail")
            };
            return ValueTask.FromException<bool>(error);
        }, Interval, Timeout, log);

        Task run = monitor.RunAsync(stop.Token);
        try {
            for(int round = 1; round <= 2; round++) {
                await clock.ScheduledAsync(Interval);
                using(var lease = Acquire(selector)) Assert.Equal(healthy, lease.EndpointId);
                Assert.Equal(round, seenHealthy);
                Assert.Equal(round, log.Messages.Count);
                Assert.All(log.Messages, message => Assert.Contains(reason, message, StringComparison.Ordinal));
                Assert.Equal(reason is "Configuration" or "Unexpected" ? 1 : 0,
                    log.Entries.Count(entry => entry.Level == LogLevel.Warning));
                if(round == 1) clock.Advance(Interval);
            }
        } finally {
            await StopAsync(stop, run);
        }
    }

    [Fact]
    public async Task TimeoutDoesNotDetachANonCooperativeProbeAndCallerCancellationWins() {
        ManualClock clock = new();
        var pool = new EndpointPool<string>([new(Backend, "blocked"),
            new(EndpointId.From("other"), "other")],
            new EndpointPoolOptions { RequireActiveReadiness = true, TimeProvider = clock });
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestCancellation);
        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<bool> release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var log = new ProbeLogger();
        int calls = 0;
        var monitor = new EndpointReadinessMonitor<string>(pool, (_, _) => {
            Interlocked.Increment(ref calls);
            entered.TrySetResult();
            return new ValueTask<bool>(release.Task);
        }, Interval, Timeout, log);
        Task run = monitor.RunAsync(stop.Token);

        try {
            await entered.Task.WaitAsync(TestCancellation);
            await clock.ScheduledAsync(Timeout);
            clock.Advance(Timeout);
            Assert.False(run.IsCompleted);
            Assert.Equal(1, calls);
            stop.Cancel();
            Assert.False(run.IsCompleted);
        } finally {
            stop.Cancel();
            release.TrySetException(new IOException("sensitive synthetic detail"));
            await StopAsync(stop, run);
        }

        Assert.Equal(1, calls);
        Assert.Empty(log.Messages);
    }

    [Fact]
    public async Task ThrowingLoggerDoesNotPreventHealthySiblingFromBeingProbed() {
        var clock = new ManualClock();
        var healthy = EndpointId.From("healthy");
        var pool = new EndpointPool<string>([new(Backend, "bad"), new(healthy, "healthy")],
            new EndpointPoolOptions { RequireActiveReadiness = true, TimeProvider = clock });
        var selector = new LoadBalancer<string>(pool, new RoundRobinPolicy<string>());
        var logger = new ThrowingLogger(new InvalidOperationException("Logging provider failed."));
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestCancellation);
        var monitor = new EndpointReadinessMonitor<string>(pool, (endpoint, _) => endpoint == "bad"
            ? ValueTask.FromException<bool>(new IOException("Probe failed."))
            : ValueTask.FromResult(true), Interval, Timeout, logger);

        Task run = monitor.RunAsync(stop.Token);
        try {
            Task endOfRound = clock.ScheduledAsync(Interval);
            Assert.Same(endOfRound, await Task.WhenAny(endOfRound, run).WaitAsync(TestCancellation));
            await endOfRound;
            using var lease = Acquire(selector);
            Assert.Equal(healthy, lease.EndpointId);
            Assert.Equal(3, logger.Attempts);
        } finally {
            await StopAsync(stop, run);
        }
    }

    [Fact]
    public async Task FatalLoggingExceptionStillEscapesMonitor() {
        var fatal = new OutOfMemoryException("Synthetic fatal diagnostic failure.");
        var pool = NewPool(new ManualClock());
        var logger = new ThrowingLogger(fatal);
        var monitor = new EndpointReadinessMonitor<string>(pool,
            (_, _) => ValueTask.FromException<bool>(new IOException("Probe failed.")), Interval, Timeout, logger);

        Assert.Same(fatal, await Assert.ThrowsAsync<OutOfMemoryException>(() => monitor.RunAsync(TestCancellation)));
        Assert.Equal(1, logger.Attempts);
    }

    private sealed class ThrowingLogger(Exception failure) : ILogger {
        public int Attempts { get; private set; }
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) {
            Attempts++;
            throw failure;
        }
    }

    private sealed class ProbeLogger : ILogger {
        public List<string> Messages { get; } = [];
        public List<(EventId Event, LogLevel Level, string Message, KeyValuePair<string, object?>[] Fields)> Entries { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) {
            Assert.Null(exception);
            string message = formatter(state, exception);
            Assert.DoesNotContain("sensitive", message, StringComparison.Ordinal);
            Entries.Add((eventId, logLevel, message,
                state is IEnumerable<KeyValuePair<string, object?>> fields ? fields.ToArray() : []));
            if(eventId.Id is 1 or 2110)
                Messages.Add(message);
        }
    }

    [Fact]
    public async Task SourceGeneratedReadinessSummariesCountFalseAndFailuresAndBoundWarningsPerRun() {
        var clock = new ManualClock();
        var pool = new EndpointPool<string>([new(Backend, "false"), new(EndpointId.From("healthy"), "healthy"),
            new(EndpointId.From("configuration"), "configuration"), new(EndpointId.From("unexpected"), "unexpected")],
            new EndpointPoolOptions { RequireActiveReadiness = true, TimeProvider = clock });
        var log = new ProbeLogger();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestCancellation);
        var monitor = new EndpointReadinessMonitor<string>(pool, (endpoint, _) => endpoint switch {
            "healthy" => ValueTask.FromResult(true),
            "false" => ValueTask.FromResult(false),
            "configuration" => ValueTask.FromException<bool>(new ArgumentException("sensitive detail")),
            _ => ValueTask.FromException<bool>(new FormatException("sensitive detail"))
        }, Interval, Timeout, log);
        Task run = monitor.RunAsync(stop.Token);
        try {
            for(int round = 1; round <= 2; round++) {
                await clock.ScheduledAsync(Interval);
                var summaries = log.Entries.Where(entry => entry.Event.Id == 2113).ToArray();
                Assert.Equal(round, summaries.Length);
                var fields = summaries[^1].Fields.ToDictionary(field => field.Key, field => field.Value);
                Assert.Equal(4, fields["Probed"]);
                Assert.Equal(1, fields["Ready"]);
                Assert.Equal(3, fields["NotReady"]);
                Assert.Equal(1, fields["Configuration"]);
                Assert.Equal(1, fields["Unexpected"]);
                Assert.Equal(0, fields["Discarded"]);
                Assert.Equal(2, log.Entries.Count(entry => entry.Level == LogLevel.Warning));
                if(round == 1) clock.Advance(Interval);
            }
        } finally {
            await StopAsync(stop, run);
        }
        Assert.Single(log.Entries, entry => entry.Event.Id == 2111 && entry.Level == LogLevel.Information);
        var stopped = Assert.Single(log.Entries, entry => entry.Event.Id == 2112 && entry.Level == LogLevel.Information);
        Assert.Contains("Canceled", stopped.Message);
        Assert.False(new LoadBalancer<string>(pool, new RoundRobinPolicy<string>()).TryAcquire(default, out _));
    }

    [Fact]
    public async Task AStaleReadinessReplyIsCountedAsDiscardedRatherThanReady() {
        var clock = new ManualClock();
        var pool = NewPool(clock);
        var probes = new ProbeQueue();
        var log = new ProbeLogger();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestCancellation);
        Task run = new EndpointReadinessMonitor<string>(pool, probes.ProbeAsync, Interval, Timeout, log).RunAsync(stop.Token);
        try {
            ProbeCall old = await probes.NextAsync();
            pool.UpdateEndpoints([new(Backend, "replacement")]);
            old.Reply.SetResult(true);
            await clock.ScheduledAsync(Interval);
            var summary = Assert.Single(log.Entries, entry => entry.Event.Id == 2113);
            var fields = summary.Fields.ToDictionary(field => field.Key, field => field.Value);
            Assert.Equal(1, fields["Probed"]);
            Assert.Equal(0, fields["Ready"]);
            Assert.Equal(0, fields["NotReady"]);
            Assert.Equal(1, fields["Discarded"]);
        } finally {
            await StopAsync(stop, run);
        }
    }

    [Fact]
    public async Task BuiltInHttpProbeUsesOnlyTheFixedOriginPathAndDoesNotFollowRedirects() {
        int fixedPathCalls = 0;
        int otherPathCalls = 0;
        await using LoopbackBackend backend = await LoopbackBackend.StartAsync(context => {
            if(context.Request.Path != "/ready") {
                Interlocked.Increment(ref otherPathCalls);
                context.Response.StatusCode = StatusCodes.Status200OK;
                return Task.CompletedTask;
            }
            Assert.False(context.Request.QueryString.HasValue);
            if(Interlocked.Increment(ref fixedPathCalls) == 1)
                context.Response.Redirect("/another");
            else
                context.Response.StatusCode = StatusCodes.Status204NoContent;
            return Task.CompletedTask;
        });
        using HttpEndpointReadinessProbe probe = new("/ready");
        Uri endpoint = new(backend.Address, "configured-mount/");
        Assert.False(await probe.CheckAsync(endpoint, TestCancellation));
        Assert.True(await probe.CheckAsync(endpoint, TestCancellation));
        Assert.Equal(2, fixedPathCalls);
        Assert.Equal(0, otherPathCalls);
    }

    [Fact]
    public async Task HttpMonitorOpensAndClosesRealLoopbackRouting() {
        ManualClock clock = new();
        int checks = 0;
        await using LoopbackBackend backend = await LoopbackBackend.StartAsync(context => {
            if(context.Request.Path == "/ready") {
                context.Response.StatusCode = Interlocked.Increment(ref checks) == 2
                    ? StatusCodes.Status204NoContent : StatusCodes.Status503ServiceUnavailable;
                return Task.CompletedTask;
            }
            return context.Response.WriteAsync(context.Request.Path.Value!);
        });
        EndpointPool<Uri> pool = new([new(Backend, new Uri(backend.Address, "api/"))],
            new EndpointPoolOptions { RequireActiveReadiness = true, TimeProvider = clock });
        LoadBalancer<Uri> selector = new(pool, new RoundRobinPolicy<Uri>());
        using HttpEndpointReadinessProbe probe = new("/ready");
        using HttpClient client = new(HttpTestSupport.CreateHandler(selector));
        using CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(TestCancellation);
        Task run = new EndpointReadinessMonitor<Uri>(pool, probe.CheckAsync, Interval, Timeout).RunAsync(stop.Token);
        try {
            await clock.ScheduledAsync(Interval);
            Assert.False(selector.TryAcquire(default, out _, out var initial));
            Assert.Equal(1, initial.Unready);
            clock.Advance(Interval);
            await clock.ScheduledAsync(Interval);
            using HttpResponseMessage response = await client.GetAsync("http://localhost/work", TestCancellation);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("/api/work", await response.Content.ReadAsStringAsync(TestCancellation));
            clock.Advance(Interval);
            await clock.ScheduledAsync(Interval);
            Assert.False(selector.TryAcquire(default, out _, out var unavailable));
            Assert.Equal(1, unavailable.Unready);
            Assert.Equal(3, checks);
        } finally {
            await StopAsync(stop, run);
        }
    }

    [Fact]
    public async Task InternalTicketCanOnlyCompleteOnceForItsOwnerAndCurrentGeneration() {
        ManualClock clock = new();
        EndpointPool<string> pool = NewPool(clock);
        EndpointPool<string> otherPool = NewPool(clock);
        LoadBalancer<string> selector = new(pool, new RoundRobinPolicy<string>());
        // Misuse cannot be expressed through the public monitor. Check the internal
        // boundary without granting the test assembly access to all Core internals.
        using var owner = new TicketWitness(pool);
        using var other = new TicketWitness(otherPool);
        object first = owner.Begin();
        object elsewhere = other.Begin();
        Assert.False(other.Complete(first, ready: true));
        Assert.False(owner.Complete(elsewhere, ready: true));
        AssertUnready(selector);
        Assert.True(owner.Complete(first, ready: true));
        Assert.False(owner.Complete(first, ready: false));
        using(var lease = Acquire(selector))
            Assert.Equal("old", lease.Endpoint);

        object beforeDrain = owner.Begin();
        Assert.True(await pool.DrainAsync(Backend, TestCancellation));
        Assert.True(pool.SetEnabled(Backend, true));
        Assert.False(owner.Complete(beforeDrain, ready: true));
        AssertUnready(selector);

        object late = owner.Begin();
        owner.Dispose();
        using var successor = new TicketWitness(pool);
        object fresh = successor.Begin();
        Assert.False(owner.Complete(late, ready: true));
        Assert.False(successor.Complete(late, ready: true));
        AssertUnready(selector);
        Assert.True(successor.Complete(fresh, ready: true));
        using var accepted = Acquire(selector);
    }

    private sealed class TicketWitness(EndpointPool<string> pool) : IDisposable {
        private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.NonPublic;
        private readonly object _session = typeof(EndpointPool<string>)
            .GetMethod("StartReadinessMonitor", Flags)!.Invoke(pool, null)!;

        public object Begin() {
            _session.GetType().GetMethod("BeginRound", Flags)!.Invoke(_session, null);
            object?[] arguments = [null];
            Assert.True((bool)_session.GetType().GetMethod("TryBeginProbe", Flags)!.Invoke(_session, arguments)!);
            return arguments[0]!;
        }

        public bool Complete(object ticket, bool ready) =>
            (bool)_session.GetType().GetMethod("CompleteProbe", Flags)!.Invoke(_session, [ticket, ready])!;

        public void Dispose() => ((IDisposable)_session).Dispose();
    }

    [Fact]
    public async Task RealLoopbackProbeTimeoutAndShutdownAbortThePendingReadinessRequest() {
        ManualClock clock = new();
        Channel<Task> requests = Channel.CreateUnbounded<Task>();
        await using LoopbackBackend backend = await LoopbackBackend.StartAsync(async context => {
            Assert.Equal("/ready", context.Request.Path);
            TaskCompletionSource aborted = new(TaskCreationOptions.RunContinuationsAsynchronously);
            using var registration = context.RequestAborted.Register(() => aborted.TrySetResult());
            Assert.True(requests.Writer.TryWrite(aborted.Task));
            await aborted.Task.WaitAsync(TestCancellation);
        });
        EndpointPool<Uri> pool = new([new(Backend, backend.Address)],
            new EndpointPoolOptions { RequireActiveReadiness = true, TimeProvider = clock });
        LoadBalancer<Uri> selector = new(pool, new RoundRobinPolicy<Uri>());
        using HttpEndpointReadinessProbe probe = new("/ready");
        using CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(TestCancellation);
        Task run = new EndpointReadinessMonitor<Uri>(pool, probe.CheckAsync, Interval, Timeout).RunAsync(stop.Token);
        try {
            Task timedOut = await requests.Reader.ReadAsync(TestCancellation);
            clock.Advance(Timeout);
            await timedOut.WaitAsync(TestCancellation);
            await clock.ScheduledAsync(Interval);
            Assert.False(selector.TryAcquire(default, out _, out var initial));
            Assert.Equal(1, initial.Unready);

            clock.Advance(Interval);
            Task cancelled = await requests.Reader.ReadAsync(TestCancellation);
            stop.Cancel();
            await cancelled.WaitAsync(TestCancellation);
        } finally {
            await StopAsync(stop, run);
        }
        Assert.False(selector.TryAcquire(default, out _, out var stopped));
        Assert.Equal(1, stopped.Unready);
    }

    private static EndpointPool<string> NewPool(ManualClock clock, PassiveHealthOptions? passive = null) =>
        new([new(Backend, "old")], new EndpointPoolOptions {
            RequireActiveReadiness = true, TimeProvider = clock, PassiveHealth = passive
        });

    private static ILoadBalancerLease<string> Acquire(LoadBalancer<string> selector) {
        Assert.True(selector.TryAcquire(default, out var lease));
        return lease;
    }

    private static void AssertUnready(LoadBalancer<string> selector) {
        Assert.False(selector.TryAcquire(default, out _, out var decision));
        Assert.Equal(1, decision.Unready);
        Assert.Equal(0, decision.Cooling);
    }

    private static Task StopAsync(CancellationTokenSource cancellation, Task run) {
        cancellation.Cancel();
        return Assert.ThrowsAnyAsync<OperationCanceledException>(() => run.WaitAsync(TestCancellation));
    }

    private sealed class ProbeQueue {
        private readonly Channel<ProbeCall> _calls = Channel.CreateUnbounded<ProbeCall>();
        public bool HasPending => _calls.Reader.TryPeek(out _);
        public ValueTask<ProbeCall> NextAsync() => _calls.Reader.ReadAsync(TestCancellation);

        public async ValueTask<bool> ProbeAsync(string endpoint, CancellationToken cancellationToken) {
            ProbeCall call = new(endpoint);
            Assert.True(_calls.Writer.TryWrite(call));
            try {
                return await call.Reply.Task.WaitAsync(cancellationToken);
            } catch(OperationCanceledException) {
                call.Cancelled.TrySetResult();
                throw;
            }
        }
    }

    private sealed record ProbeCall(string Endpoint) {
        public TaskCompletionSource<bool> Reply { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Cancelled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class ManualClock : TimeProvider {
        private readonly object _gate = new();
        private readonly List<ScheduledTimer> _timers = [];
        private readonly Channel<TimeSpan> _scheduled = Channel.CreateUnbounded<TimeSpan>();
        private long _now;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => Interlocked.Read(ref _now);

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) {
            Assert.Equal(global::System.Threading.Timeout.InfiniteTimeSpan, period);
            ScheduledTimer scheduled;
            lock(_gate) {
                scheduled = new(callback, state, GetTimestamp() + dueTime.Ticks);
                _timers.Add(scheduled);
            }
            Assert.True(_scheduled.Writer.TryWrite(dueTime));
            return scheduled;
        }

        public async Task ScheduledAsync(TimeSpan expected) {
            while(await _scheduled.Reader.ReadAsync(TestCancellation) != expected) { }
        }

        public void Advance(TimeSpan elapsed) {
            ScheduledTimer[] due;
            lock(_gate) {
                long now = Interlocked.Add(ref _now, elapsed.Ticks);
                due = _timers.Where(timer => timer.Due <= now).ToArray();
                _timers.RemoveAll(timer => timer.Due <= now);
            }
            foreach(var timer in due)
                timer.Fire();
        }

        private sealed class ScheduledTimer(TimerCallback callback, object? state, long due) : ITimer {
            private int _completed;
            public long Due => due;
            public bool Change(TimeSpan dueTime, TimeSpan period) => throw new NotSupportedException();
            public void Dispose() => Interlocked.Exchange(ref _completed, 1);
            public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
            public void Fire() {
                if(Interlocked.Exchange(ref _completed, 1) == 0)
                    callback(state);
            }
        }
    }
}
