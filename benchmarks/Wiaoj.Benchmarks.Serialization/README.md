# Serialization sequence baseline

```bash
dotnet run -c Release --project benchmarks/Wiaoj.Benchmarks.Serialization
```

Deserializes the same valid record from a byte array, a one-segment array-backed
sequence and a split sequence for each format. Payload and segments are created
before measuring; each row checks the decoded result. Medians of seven samples
show time and allocated bytes on the executing thread, not peak memory. Compare
array against sequence within the same format, payload and run. The synthetic
single-field model is not a throughput guarantee. The probe sets no threshold
and is not included in the solution or ordinary test suite.
