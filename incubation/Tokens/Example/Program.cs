using Wiaoj.Tokens;

// Typed lookup only: the host still validates an already-authenticated caller.
ReferenceHandle<Report> handle = ReferenceHandle<Report>.Create();
Dictionary<ReferenceHandle<Report>, string> ownerByReference = new() { [handle] = "example-owner" };
bool CanRead(string candidate, string authenticatedSubject) =>
    ReferenceHandle<Report>.TryParse(candidate, out var lookup) &&
    ownerByReference.TryGetValue(lookup, out string? owner) &&
    StringComparer.Ordinal.Equals(owner, authenticatedSubject);

if(args.Length == 1 && args[0] == "--verify") {
    const string canonical = "r1.report.AAAAAAAAAAAAAAAAAAAAAA";
    Check(ReferenceHandle<Report>.TryParse(canonical, out var fromWire) && fromWire.Export() == canonical);
    Check(!ReferenceHandle<Job>.TryParse(canonical, out _));
    Check(!ReferenceHandle<Report>.TryParse("r2.report.AAAAAAAAAAAAAAAAAAAAAA", out _));
    Check(!ReferenceHandle<Report>.TryParse("r1.Report.AAAAAAAAAAAAAAAAAAAAAA", out _));
    Check(!ReferenceHandle<Report>.TryParse("r1.report.AAAAAAAAAAAAAAAAAAAAA!", out _));
    Check(!ReferenceHandle<Report>.TryParse("r1.report.AAAAAAAAAAAAAAAAAAAAAB", out _));
    Check(!ReferenceHandle<Report>.TryParse(canonical + "=", out _));
    Check(!ReferenceHandle<Report>.TryParse(canonical.AsSpan(..^1), out _));
    Check(ReferenceHandle<Report>.TryParse(handle.Export(), out var parsed) && parsed == handle);
    Check(!handle.ToString().Contains(handle.Export(), StringComparison.Ordinal));
    Check(CanRead(handle.Export(), "example-owner"));
    Check(!CanRead(handle.Export(), "another-subject"));
    string different = handle.Export()[..^1] + (handle.Export()[^1] == 'A' ? "Q" : "A");
    Check(!CanRead(different, "example-owner"));
    Check(ownerByReference.Remove(handle) && !CanRead(handle.Export(), "example-owner"));
    Console.WriteLine("14 opaque reference checks passed.");
    return 0;
}

bool expectedOwnerOnly = CanRead(handle.Export(), "example-owner") && !CanRead(handle.Export(), "another-subject");
Console.WriteLine(expectedOwnerOnly
    ? "Reference matched only an already-authorized owner." : "Reference verification failed.");
return expectedOwnerOnly ? 0 : 1;

static void Check(bool result) {
    if(!result) throw new InvalidOperationException("Unexpected reference result.");
}

sealed class Report : IReferencePurpose { public static string Name => "report"; }
sealed class Job : IReferencePurpose { public static string Name => "job"; }
