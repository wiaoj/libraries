using System;
using System.Buffers;
using System.Diagnostics;
using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using Wiaoj.Serialization;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
using ServiceProvider services = new ServiceCollection()
    .AddSerializers()
    .BuildServiceProvider();
MeasureFormat("BSON", services.GetRequiredService<ISerializer<BsonKey>>());
MeasureFormat("YAML", services.GetRequiredService<ISerializer<YamlKey>>());

static void MeasureFormat(string format, ISerializer serializer) {
    Console.WriteLine($"## {format}");
    Console.WriteLine("| Bytes on wire | Input | ns/op median | allocated B/op median |");
    Console.WriteLine("| ---: | --- | ---: | ---: |");
    foreach(int characters in new[] { 512, 8_192, 65_536 }) {
        var item = new Record { Text = new string('x', characters - 1) + "ş" };
        byte[] bytes = serializer.Serialize(item);
        var single = new ReadOnlySequence<byte>(bytes);
        ReadOnlySequence<byte> split = Split(bytes, Math.Min(4_096, bytes.Length / 2));
        Run("array", () => serializer.Deserialize<Record>(bytes));
        Run("one segment", () => serializer.Deserialize<Record>(single));
        Run("multiple segments", () => serializer.Deserialize<Record>(split));

        void Run(string input, Func<Record?> read) {
            if(read()?.Text != item.Text) {
                throw new InvalidOperationException($"{format} {input} did not preserve the original record.");
            }

            (double ns, double allocated) = Measure(read);
            Console.WriteLine($"| {bytes.Length} | {input} | {ns:F1} | {allocated:F1} |");
        }
    }
}

static (double Nanoseconds, double Allocated) Measure(Func<Record?> read) {
    const int samples = 7, iterations = 100;
    for(int i = 0; i < 256; i++) {
        _ = read();
    }

    double[] times = new double[samples];
    double[] allocations = new double[samples];
    int sink = 0;
    for(int sample = 0; sample < samples; sample++) {
        long allocated = GC.GetAllocatedBytesForCurrentThread();
        long started = Stopwatch.GetTimestamp();
        for(int i = 0; i < iterations; i++) {
            sink ^= read()!.Text.Length;
        }

        times[sample] = Stopwatch.GetElapsedTime(started).TotalNanoseconds / iterations;
        allocations[sample] = (GC.GetAllocatedBytesForCurrentThread() - allocated) / (double)iterations;
    }

    GC.KeepAlive(sink);
    Array.Sort(times);
    Array.Sort(allocations);
    return (times[samples / 2], allocations[samples / 2]);
}

static ReadOnlySequence<byte> Split(byte[] bytes, int size) {
    Segment first = new(bytes.AsMemory(0, size));
    Segment last = first;
    for(int offset = size; offset < bytes.Length; offset += size) {
        last = last.Append(bytes.AsMemory(offset, Math.Min(size, bytes.Length - offset)));
    }

    return new ReadOnlySequence<byte>(first, 0, last, last.Memory.Length);
}

internal readonly struct BsonKey : ISerializerKey;
internal readonly struct YamlKey : ISerializerKey;

public sealed class Record {
    public string Text { get; set; } = string.Empty;
}

internal sealed class Segment : ReadOnlySequenceSegment<byte> {
    public Segment(ReadOnlyMemory<byte> memory) => this.Memory = memory;

    public Segment Append(ReadOnlyMemory<byte> memory) {
        Segment next = new(memory) { RunningIndex = this.RunningIndex + this.Memory.Length };
        this.Next = next;
        return next;
    }
}

internal static class Registration {
    internal static IServiceCollection AddSerializers(this IServiceCollection services) {
        services.AddWiaojSerializer(static serialization => {
            serialization.UseBson<BsonKey>();
            serialization.UseYamlDotNet<YamlKey>();
        });
        return services;
    }
}
