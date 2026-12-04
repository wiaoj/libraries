using BenchmarkDotNet.Running;

// BenchmarkDotNet 0.15.8 cannot validate .NET 11 for its generated-project toolchain.
string[] arguments = args.Any(argument => argument is "--inProcess" or "-i")
    ? args : [.. args, "--inProcess"];

return BenchmarkSwitcher.FromAssembly(typeof(Program).Assembly).Run(arguments)
    .Any(summary => summary.HasCriticalValidationErrors || summary.Reports.Any(report => !report.Success)) ? 1 : 0;
