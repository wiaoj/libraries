namespace Wiaoj.Resilience.Tests.Unit.Configuration;

// Research model only: one capacity owner, virtual ticks, immediate admission, no provider or network.
public sealed class AdaptiveCapacityModelTests {
    private const int HardCap = 8;
    private const int MinCap = 2;
    private const int Window = 20;
    private const int OfferedTicks = 260;
    private const int DrainTicks = 40;

    [Fact]
    public void Fixed_and_adaptive_caps_have_measurable_tradeoffs_in_the_same_virtual_workload() {
        Outcome fixedCap = Simulate(adaptive: false);
        Outcome adaptiveCap = Simulate(adaptive: true);

        Assert.Equal(new Outcome(402, 226, 6, 10, 121, 105, 0, 0, 0, 0, 8, 8), fixedCap);
        Assert.Equal(new Outcome(402, 239, 7, 10, 118, 121, 4, 1, 1, 1, 8, 4), adaptiveCap);
        Assert.Equal(176, fixedCap.Rejected);
        Assert.Equal(163, adaptiveCap.Rejected);
        Assert.Equal(220, fixedCap.Successes);
        Assert.Equal(232, adaptiveCap.Successes);
    }

    private static Outcome Simulate(bool adaptive) {
        int cap = HardCap, ordinal = 0, maxActive = 0, failures = 0, healthy = 0;
        int firstTenant = 0, secondTenant = 0, changes = 0, reversals = 0, direction = 0;
        int staleDiscarded = 0, sparseHolds = 0;
        List<Lease> active = [];
        List<int> durations = [];
        List<Feedback> sample = [];

        for(int tick = 0; tick < OfferedTicks + DrainTicks; tick++) {
            for(int i = active.Count - 1; i >= 0; i--) {
                Lease lease = active[i];
                if(lease.CompletionTick != tick) {
                    continue;
                }

                durations.Add(lease.Duration);
                failures += lease.Failed ? 1 : 0;
                sample.Add(new Feedback(tick, lease.Duration, lease.Failed));
                active.RemoveAt(i);
            }

            // Delayed telemetry arrives in the sparse window, from a much older workload phase.
            if(tick == 155) {
                sample.Add(new Feedback(95, 30, Failed: true));
            }

            if(tick is > 0 and < OfferedTicks && tick % Window == 0) {
                if(adaptive) {
                    staleDiscarded += sample.RemoveAll(item => tick - item.SettledTick > Window);
                    int previous = cap;
                    cap = Adjust(cap, sample, ref healthy, ref sparseHolds);
                    int movement = Math.Sign(cap - previous);
                    if(movement != 0) {
                        changes++;
                        reversals += direction != 0 && direction != movement ? 1 : 0;
                        direction = movement;
                    }
                }

                sample.Clear();
            }

            int offered = tick switch {
                < 40 => 1,                    // steady
                < 100 => 3,                   // step overload
                < 140 => 2,                   // injected failures, then slow work
                < 160 => tick % 10 == 0 ? 1 : 0, // sparse
                < OfferedTicks => 1,          // recovery
                _ => 0                        // drain
            };
            for(int i = 0; i < offered; i++) {
                int tenant = ordinal % 2;
                bool failed = tick is >= 100 and < 120 && ordinal % 3 == 0;
                ordinal++;
                if(active.Count >= cap) {
                    continue;
                }

                firstTenant += tenant == 0 ? 1 : 0;
                secondTenant += tenant == 1 ? 1 : 0;
                // Synthetic contention curve and explicit slow phase; not a service measurement.
                int duration = 2 + Math.Max(0, active.Count - 3) * 2 + (tick is >= 120 and < 140 ? 6 : 0);
                active.Add(new Lease(tick + duration, duration, failed));
                maxActive = Math.Max(maxActive, active.Count);
                Assert.InRange(active.Count, 1, HardCap);
            }
        }

        Assert.Empty(active);
        Assert.Equal(firstTenant + secondTenant, durations.Count); // no admitted lease was preempted
        return new Outcome(ordinal, durations.Count, failures, P95(durations), firstTenant, secondTenant,
            changes, reversals, sparseHolds, staleDiscarded, maxActive, cap);
    }

    private static int Adjust(int current, List<Feedback> feedback, ref int healthy, ref int sparseHolds) {
        if(feedback.Count < 6) {
            healthy = 0;
            sparseHolds++;
            return current;
        }

        int latency = P95(feedback.Select(item => item.Duration));
        int errors = feedback.Count(item => item.Failed);
        if(latency > 6 || errors * 4 >= feedback.Count) {
            healthy = 0;
            return Math.Max(MinCap, current / 2);
        }

        if(latency > 4 || errors > 0) {
            healthy = 0;
            return current;
        }

        if(++healthy < 2) {
            return current;
        }

        healthy = 0;
        return Math.Min(HardCap, current + 1);
    }

    private static int P95(IEnumerable<int> values) {
        int[] sorted = values.Order().ToArray();
        return sorted[(sorted.Length * 95 + 99) / 100 - 1];
    }

    private readonly record struct Lease(int CompletionTick, int Duration, bool Failed);
    private readonly record struct Feedback(int SettledTick, int Duration, bool Failed);
    private readonly record struct Outcome(int Offered, int Completed, int Failed, int P95,
        int FirstTenant, int SecondTenant, int CapChanges, int Reversals, int SparseHolds, int StaleDiscarded,
        int MaxActive, int FinalCap) {
        public int Rejected => this.Offered - this.Completed;
        public int Successes => this.Completed - this.Failed;
    }
}
