using System.IO.Hashing;

namespace Wiaoj.Experiments.Membership;

internal sealed class CuckooFilter {
    private const int SlotsPerBucket = 4;
    private readonly Slot[] _slots;
    private readonly Undo[] _undo;
    private readonly int _mask;
    private readonly long _seed;

    internal CuckooFilter(int bucketPower, int kickLimit, long seed) {
        ArgumentOutOfRangeException.ThrowIfLessThan(bucketPower, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(bucketPower, 18);
        ArgumentOutOfRangeException.ThrowIfLessThan(kickLimit, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(kickLimit, 512);
        int buckets = 1 << bucketPower;
        this._mask = buckets - 1;
        this._slots = new Slot[buckets * SlotsPerBucket];
        this._undo = new Undo[kickLimit];
        this._seed = seed;
    }

    internal bool MightContain(ReadOnlySpan<byte> key) => this.Find(this.Identify(key)) >= 0;

    internal bool TryAdd(ReadOnlySpan<byte> key) {
        Entry entry = this.Identify(key);
        int equal = this.Find(entry);
        if(equal >= 0) {
            ref Slot match = ref this._slots[equal];
            if(match.Count == int.MaxValue) return false;
            match = match with { Count = match.Count + 1 };
            return true;
        }

        Slot current = new(entry.Fingerprint, 1);
        if(this.StoreIfEmpty(entry.First, current) || this.StoreIfEmpty(entry.Second, current)) return true;

        uint choice = (uint)entry.Hash | 1u;
        int bucket = (entry.Hash >> 63) == 0 ? entry.First : entry.Second;
        for(int step = 0; step < this._undo.Length; step++) {
            choice ^= choice << 13;
            choice ^= choice >> 17;
            choice ^= choice << 5;
            int index = bucket * SlotsPerBucket + (int)(choice & (SlotsPerBucket - 1));
            Slot evicted = this._slots[index];
            this._undo[step] = new(index, evicted);
            this._slots[index] = current;
            current = evicted;
            bucket = this.Alternate(bucket, current.Fingerprint);
            if(this.StoreIfEmpty(bucket, current)) return true;
        }

        for(int step = this._undo.Length - 1; step >= 0; step--) {
            Undo undo = this._undo[step];
            this._slots[undo.Index] = undo.Previous;
        }
        return false;
    }

    // The exact owner must prove one outstanding successful insertion of this exact identity.
    // A positive MightContain result is never evidence that removal is safe.
    internal bool RemoveKnownPresent(ReadOnlySpan<byte> key) {
        int index = this.Find(this.Identify(key));
        if(index < 0) return false;
        Slot slot = this._slots[index];
        this._slots[index] = slot.Count == 1 ? default : slot with { Count = slot.Count - 1 };
        return true;
    }

    internal Slot[] SnapshotForVerification() => (Slot[])this._slots.Clone();

    private Entry Identify(ReadOnlySpan<byte> key) {
        ulong hash = XxHash64.HashToUInt64(key, this._seed);
        ushort fingerprint = (ushort)(hash >> 32);
        int first = (int)(hash & (uint)this._mask);
        return new(hash, fingerprint, first, this.Alternate(first, fingerprint));
    }

    private int Alternate(int bucket, ushort fingerprint) {
        uint mix = unchecked((uint)fingerprint * 0x9E3779B9u);
        mix ^= mix >> 16;
        // XOR with the same nonzero displacement gives the other bucket in either direction.
        return bucket ^ (int)((mix | 1u) & (uint)this._mask);
    }

    private int Find(Entry entry) {
        int first = this.Find(entry.First, entry.Fingerprint);
        return first >= 0 ? first : this.Find(entry.Second, entry.Fingerprint);
    }

    private int Find(int bucket, ushort fingerprint) {
        int start = bucket * SlotsPerBucket;
        for(int i = start; i < start + SlotsPerBucket; i++) {
            Slot slot = this._slots[i];
            if(slot.Count != 0 && slot.Fingerprint == fingerprint) return i;
        }
        return -1;
    }

    private bool StoreIfEmpty(int bucket, Slot slot) {
        int start = bucket * SlotsPerBucket;
        for(int i = start; i < start + SlotsPerBucket; i++) {
            if(this._slots[i].Count != 0) continue;
            this._slots[i] = slot;
            return true;
        }
        return false;
    }

    internal readonly record struct Slot(ushort Fingerprint, int Count);
    private readonly record struct Entry(ulong Hash, ushort Fingerprint, int First, int Second);
    private readonly record struct Undo(int Index, Slot Previous);
}
