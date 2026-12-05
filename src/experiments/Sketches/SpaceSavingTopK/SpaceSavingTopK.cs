namespace Wiaoj.Sketches;

/// <summary>A bounded, insertion-only Space-Saving candidate tracker for ordinal string keys.</summary>
public sealed class SpaceSavingTopK {
    private const int MaximumCapacity = 65_536;
    private const int MaximumKeyLength = 256;
    private readonly Candidate[] _heap;
    private readonly Dictionary<string, int> _indices;
    private int _size;

    /// <summary>The maximum number of retained candidates.</summary>
    public int Capacity => _heap.Length;
    /// <summary>The total accepted weight, excluding rejected updates.</summary>
    public ulong TotalWeight { get; private set; }

    /// <summary>A conservative upper bound for any key not in the snapshot.</summary>
    public ulong UntrackedUpperBound => _size < Capacity ? 0 : _heap[0].Estimate;

    /// <summary>Creates a tracker with a capacity of 1 through 65,536 candidates.</summary>
    public SpaceSavingTopK(int capacity) {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(capacity, MaximumCapacity);
        _heap = new Candidate[capacity];
        _indices = new(capacity, StringComparer.Ordinal);
    }

    /// <summary>Applies a nonnegative weight. Arithmetic overflow is rejected before state changes.</summary>
    public void Add(string key, ulong weight) {
        ArgumentNullException.ThrowIfNull(key);
        if(key.Length is 0 or > MaximumKeyLength)
            throw new ArgumentException("Key must contain 1 to 256 UTF-16 code units.", nameof(key));
        if(weight == 0) return;

        // Every candidate estimate is at most the accumulated stream weight. Checking
        // the total before any change also protects each possible heap update below.
        ulong nextTotal = checked(TotalWeight + weight);

        if(_indices.TryGetValue(key, out int index)) {
            Candidate old = _heap[index];
            _heap[index] = old with { Estimate = old.Estimate + weight };
            SiftDown(index);
        }
        else if(_size < Capacity) {
            int next = _size++;
            _heap[next] = new Candidate(key, weight, 0);
            _indices.Add(key, next);
            SiftUp(next);
        }
        else {
            Candidate victim = _heap[0];
            _indices.Remove(victim.Key);
            _heap[0] = new Candidate(key, victim.Estimate + weight, victim.Estimate);
            _indices.Add(key, 0);
            SiftDown(0);
        }

        TotalWeight = nextTotal;
    }

    /// <summary>Copies candidates in descending estimate order, then ascending ordinal key order.</summary>
    public Candidate[] Snapshot() {
        Candidate[] result = _heap.AsSpan(0, _size).ToArray();
        Array.Sort(result, static (left, right) => EvictionOrder(right, left));
        return result;
    }

    private void SiftUp(int index) {
        while(index > 0) {
            int parent = (index - 1) / 2;
            if(EvictionOrder(_heap[parent], _heap[index]) <= 0) return;
            Swap(parent, index);
            index = parent;
        }
    }

    private void SiftDown(int index) {
        while(true) {
            int left = index * 2 + 1;
            if(left >= _size) return;
            int right = left + 1;
            int best = right < _size && EvictionOrder(_heap[right], _heap[left]) < 0 ? right : left;
            if(EvictionOrder(_heap[index], _heap[best]) <= 0) return;
            Swap(index, best);
            index = best;
        }
    }

    private static int EvictionOrder(Candidate left, Candidate right) {
        int count = left.Estimate.CompareTo(right.Estimate);
        // Evict the ordinally largest key on equally small estimates. The reversed
        // order is also the public snapshot ordering for candidates that survived.
        return count != 0 ? count : StringComparer.Ordinal.Compare(right.Key, left.Key);
    }

    private void Swap(int left, int right) {
        (_heap[left], _heap[right]) = (_heap[right], _heap[left]);
        _indices[_heap[left].Key] = left;
        _indices[_heap[right].Key] = right;
    }

    /// <summary>The represented key, upper estimate and maximum possible over-count.</summary>
    public readonly record struct Candidate(string Key, ulong Estimate, ulong Error) {
        /// <summary>The lowest possible weight for this observed candidate.</summary>
        public ulong LowerBound => Estimate - Error;
    }
}
