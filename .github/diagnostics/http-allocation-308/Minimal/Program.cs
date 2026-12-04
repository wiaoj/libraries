using System.Runtime.InteropServices;

const int Iterations = 1000;
Headers input = new("\"v1\",\"second\"");
Limits limits = new(3, 1);
if(!Probe.LimitExceeded(input, limits)) {
    return 3;
}

for(int i = 0; i < Iterations; i++)
    _ = Probe.LimitExceeded(input, limits);
long before = GC.GetAllocatedBytesForCurrentThread();
for(int i = 0; i < Iterations; i++)
    _ = Probe.LimitExceeded(input, limits);
long delta = GC.GetAllocatedBytesForCurrentThread() - before;

Console.WriteLine($"minimal|{RuntimeInformation.FrameworkDescription}|{delta}");
return 0;

interface IHeaders {
    int Count(int index);
    string? Value(int index);
}

readonly record struct Headers(string IfNoneMatch) : IHeaders {
    public int Count(int index) => index == 1 ? 1 : 0;
    public string? Value(int index) => index == 1 ? IfNoneMatch : null;
}

sealed record Limits(int MaxCharacters, int MaxItems) {
    public bool Allows(long characters, long items) =>
        characters >= 0 && items >= 0 && characters <= MaxCharacters && items <= MaxItems;
}

static class Probe {
    public static bool LimitExceeded<T>(in T conditions, Limits limits) where T : IHeaders {
        ArgumentNullException.ThrowIfNull(limits);
        long characters = 0, items = 0;
        for(int h = 0; h < 4; h++) {
            int count = conditions.Count(h);
            for(int i = 0; i < count; i++) {
                ReadOnlySpan<char> value = conditions.Value(h).AsSpan();
                characters += value.Length;
                if(!limits.Allows(characters, items)) {
                    return true;
                }

                items++;
                if(!limits.Allows(characters, items)) {
                    return true;
                }
            }
        }

        return false;
    }
}
