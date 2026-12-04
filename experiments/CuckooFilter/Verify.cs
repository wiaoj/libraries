using System.Buffers.Binary;
using Wiaoj.Experiments.Membership;

Reject(() => new CuckooFilter(0, 1, 0));
Reject(() => new CuckooFilter(19, 1, 0));
Reject(() => new CuckooFilter(1, 0, 0));
Reject(() => new CuckooFilter(1, 513, 0));
foreach(long seed in new long[] { 0, 17, -90123 }) {
    Ledger full = new(1, 16, seed);
    bool failed = false;
    for(int i = 0; i < 256; i++) {
        CuckooFilter.Slot[] before = full.Filter.SnapshotForVerification();
        if(full.Add(i)) continue;
        Check(before.Count(slot => slot.Count > 0) == 8, "both buckets full");
        Check(before.AsSpan().SequenceEqual(full.Filter.SnapshotForVerification()), "rollback restores everything");
        Check(!full.Keys.Contains(i) && full.Keys.All(full.MightContain), "previously accepted keys survive failure");
        failed = true;
        break;
    }
    Check(failed, "force a complete kick walk");

    Ledger colliding = new(1, 16, seed);
    Check(colliding.Add(0), "original accepted");
    int alias = Enumerable.Range(1, 2_000_000).First(colliding.MightContain);
    Check(!colliding.Remove(alias) && colliding.MightContain(0), "exact ledger rejects discovered false positive");
    Check(colliding.Add(alias) && colliding.Add(alias), "alias and repeated occurrences accepted");
    Check(colliding.Remove(0), "original exact member removed");
    Check(colliding.Remove(alias) && colliding.MightContain(alias), "second occurrence remains");
    Check(colliding.Remove(alias) && !colliding.MightContain(alias), "last removal frees fingerprint");
    Check(!colliding.Remove(alias), "an occurrence cannot be removed twice");
}

Ledger partial = new(7, 48, 19);
int relocated = 0;
for(int i = 0; i < 512; i++) {
    CuckooFilter.Slot[] before = partial.Filter.SnapshotForVerification();
    bool inserted = partial.Add(i);
    CuckooFilter.Slot[] after = partial.Filter.SnapshotForVerification();
    if(!inserted) {
        Check(before.AsSpan().SequenceEqual(after), "rollback on partial table");
    }
    else if(before.Where((slot, index) => slot.Count != 0 && slot.Fingerprint != after[index].Fingerprint).Any()) {
        relocated++;
    }
}
Check(relocated > 0 && partial.Keys.All(partial.MightContain), "successful relocations preserve members");
foreach(int key in partial.Keys.Where(key => key % 2 == 0).ToArray()) {
    Check(partial.Remove(key), "remove a proven member");
}
Check(partial.Keys.All(partial.MightContain), "other exact members survive deletions");
Console.WriteLine($"Passed all deterministic Cuckoo checks: 3 saturation/collision seeds; {relocated} successful relocation insertions; {partial.Keys.Count()} retained identities.");

static void Check(bool condition, string name) {
    if(!condition) throw new InvalidOperationException(name);
}

static void Reject(Action action) {
    try { action(); }
    catch(ArgumentOutOfRangeException) { return; }
    throw new InvalidOperationException("Expected invalid configuration rejection.");
}

internal sealed class Ledger(int bucketPower, int kickLimit, long seed) {
    private readonly Dictionary<int, int> _members = [];
    internal CuckooFilter Filter { get; } = new(bucketPower, kickLimit, seed);
    internal IEnumerable<int> Keys => this._members.Keys;

    internal bool Add(int value) {
        Span<byte> bytes = stackalloc byte[sizeof(int)];
        BinaryPrimitives.WriteInt32BigEndian(bytes, value);
        if(!this.Filter.TryAdd(bytes)) return false;
        this._members[value] = this._members.GetValueOrDefault(value) + 1;
        return true;
    }

    internal bool Remove(int value) {
        if(!this._members.TryGetValue(value, out int count)) return false;
        Span<byte> bytes = stackalloc byte[sizeof(int)];
        BinaryPrimitives.WriteInt32BigEndian(bytes, value);
        if(!this.Filter.RemoveKnownPresent(bytes)) throw new InvalidOperationException("Filter lost a tracked member.");
        if(count == 1) this._members.Remove(value);
        else this._members[value] = count - 1;
        return true;
    }

    internal bool MightContain(int value) {
        Span<byte> bytes = stackalloc byte[sizeof(int)];
        BinaryPrimitives.WriteInt32BigEndian(bytes, value);
        return this.Filter.MightContain(bytes);
    }
}
