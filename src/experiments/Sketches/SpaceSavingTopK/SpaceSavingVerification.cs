using Candidate = Wiaoj.Sketches.SpaceSavingTopK.Candidate;

namespace Wiaoj.Sketches.Verification;

internal static class SpaceSavingVerification {
    private static int _checks;

    internal static void Run() {
        VerifyEvictionAndTies();
        VerifyValidationAndOverflow();
        VerifyCorpus("uniform", 4, static (_, _) => 1UL);
        VerifyCorpus("uniform", 16, static (_, _) => 1UL);
        VerifyCorpus("zipf-like", 16, static (rank, _) => Math.Max(1UL, 1_500UL / (ulong)(rank + 1)));
        VerifyCorpus("zipf-like", 64, static (rank, _) => Math.Max(1UL, 1_500UL / (ulong)(rank + 1)));
        VerifyCorpus("spiked", 16, static (rank, step) => rank < 4 ? (ulong)(300 + step % 7) : 1UL);
        Console.WriteLine($"Space-Saving experiment: {_checks} checks passed.");
    }

    private static void VerifyEvictionAndTies() {
        SpaceSavingTopK tracker = new(2);
        tracker.Add("z", 1);
        Check(tracker.UntrackedUpperBound == 0, "Before a tracker fills, all untracked counts are zero.");
        tracker.Add("a", 1);
        Candidate[] initial = tracker.Snapshot();
        Check(initial.SequenceEqual(new Candidate[] { new("a", 1, 0), new("z", 1, 0) }),
            "Equal estimates must be ranked by ordinal key, not insertion order.");
        tracker.Add("m", 3);
        Check(tracker.Snapshot().SequenceEqual(new Candidate[] { new("m", 4, 1), new("a", 1, 0) }),
            "Evict the largest ordinal key on a minimum tie and carry its estimate as error.");
        Check(initial[1].Key == "z", "A snapshot cannot be mutated by later updates.");
        Check(tracker.UntrackedUpperBound == 1, "The minimum represents an unreported key's upper bound.");
        tracker.Add("m", 2);
        tracker.Add("z", 2);
        Check(tracker.Snapshot().SequenceEqual(new Candidate[] { new("m", 6, 1), new("z", 3, 1) }),
            "An evicted key can return with a new interval; retained keys keep their original error.");

        SpaceSavingTopK single = new(1);
        single.Add("item-a", 100);
        single.Add("item-b", 1);
        Candidate candidate = single.Snapshot().Single();
        Check(candidate.Key == "item-b" && candidate.LowerBound == 1 && candidate.Estimate == 101 &&
            candidate.Error == 100, "Capacity one intentionally can miss the true top item.");
        Check(single.UntrackedUpperBound >= 100, "An evicted true heavy key still fits the untracked bound.");
    }

    private static void VerifyValidationAndOverflow() {
        Expect<ArgumentOutOfRangeException>(() => new SpaceSavingTopK(0));
        Expect<ArgumentOutOfRangeException>(() => new SpaceSavingTopK(65_537));
        SpaceSavingTopK tracker = new(2);
        Expect<ArgumentNullException>(() => tracker.Add(null!, 1));
        Expect<ArgumentException>(() => tracker.Add("", 1));
        Expect<ArgumentException>(() => tracker.Add(new string('x', 257), 1));
        tracker.Add("zero", 0);
        Check(tracker.TotalWeight == 0 && tracker.Snapshot().Length == 0, "Zero weight never creates a candidate.");

        tracker.Add("a", ulong.MaxValue - 3);
        tracker.Add("b", 3);
        Candidate[] previous = tracker.Snapshot();
        Check(tracker.TotalWeight == ulong.MaxValue, "UInt64.MaxValue exactly is representable.");
        Expect<OverflowException>(() => tracker.Add("b", 1));
        Expect<OverflowException>(() => tracker.Add("c", 1));
        Check(tracker.TotalWeight == ulong.MaxValue && tracker.Snapshot().SequenceEqual(previous),
            "Rejection before mutation must protect both tracked and eviction update paths.");
    }

    private static void VerifyCorpus(string distribution, int capacity, Func<int, int, ulong> weight) {
        const int distinct = 512, rounds = 5;
        string[] keys = Enumerable.Range(0, distinct).Select(i => $"fixture:{i:D4}").ToArray();
        SpaceSavingTopK tracker = new(capacity);
        var exact = new Dictionary<string, ulong>(StringComparer.Ordinal);
        var reference = new Dictionary<string, Candidate>(StringComparer.Ordinal);
        ulong total = 0;

        for(int step = 0; step < distinct * rounds; step++) {
            int rank = (step * 397) % distinct;
            string key = keys[rank];
            ulong delta = weight(rank, step);
            tracker.Add(key, delta);
            total += delta;
            exact[key] = exact.GetValueOrDefault(key) + delta;
            ReferenceAdd(reference, capacity, key, delta);

            if(step % 37 == 0)
                CheckState(tracker, exact, reference, total);
        }

        Candidate[] candidates = CheckState(tracker, exact, reference, total);
        HashSet<string> exactTop = exact.OrderByDescending(pair => pair.Value)
            .ThenBy(pair => pair.Key, StringComparer.Ordinal).Take(capacity)
            .Select(pair => pair.Key).ToHashSet(StringComparer.Ordinal);
        int overlap = candidates.Count(candidate => exactTop.Contains(candidate.Key));
        Console.WriteLine($"empirical Top-K: {distribution}; k={capacity}; exact-ordinal overlap={overlap}/{capacity}; " +
            $"distinct={distinct}; total-weight={total}; untracked-upper={tracker.UntrackedUpperBound}");
    }

    private static Candidate[] CheckState(SpaceSavingTopK tracker, Dictionary<string, ulong> exact,
        Dictionary<string, Candidate> reference, ulong total) {
        Candidate[] actual = tracker.Snapshot();
        Candidate[] oracle = reference.Values.OrderByDescending(c => c.Estimate)
            .ThenBy(c => c.Key, StringComparer.Ordinal).ToArray();
        Check(actual.SequenceEqual(oracle), "Indexed heap must agree with an independent linear reference.");
        Check(actual.Length <= tracker.Capacity, "Tracker retains at most its configured candidate count.");
        Check(tracker.TotalWeight == total, "Sum of accepted weights must match the exact oracle.");
        ulong sum = 0;
        var tracked = new HashSet<string>(StringComparer.Ordinal);
        foreach(Candidate item in actual) {
            Check(tracked.Add(item.Key), "A key can occupy only one candidate slot.");
            Check(item.LowerBound <= exact[item.Key] && exact[item.Key] <= item.Estimate,
                "Exact tracked frequency must lie inside the reported bounds.");
            sum += item.Estimate;
        }
        Check(sum == total, "The sum of candidate estimates equals the accepted weight before overflow.");
        foreach((string key, ulong frequency) in exact) {
            if(!tracked.Contains(key))
                Check(frequency <= tracker.UntrackedUpperBound, "Exact untracked frequency must not exceed its bound.");
        }
        return actual;
    }

    // Intentionally linear, simple oracle for test verification only; prototype
    // candidate updates never use Snapshot, sorting or a complete scan.
    private static void ReferenceAdd(Dictionary<string, Candidate> reference, int capacity, string key, ulong weight) {
        if(reference.TryGetValue(key, out Candidate previous)) {
            reference[key] = previous with { Estimate = previous.Estimate + weight };
            return;
        }
        if(reference.Count < capacity) {
            reference.Add(key, new Candidate(key, weight, 0));
            return;
        }
        Candidate min = reference.Values.OrderBy(item => item.Estimate)
            .ThenByDescending(item => item.Key, StringComparer.Ordinal).First();
        reference.Remove(min.Key);
        reference.Add(key, new Candidate(key, min.Estimate + weight, min.Estimate));
    }

    private static void Expect<T>(Action action) where T : Exception {
        try { action(); }
        catch(T) { _checks++; return; }
        throw new InvalidOperationException($"Expected {typeof(T).Name}.");
    }

    private static void Check(bool condition, string message) {
        if(!condition) throw new InvalidOperationException(message);
        _checks++;
    }
}
