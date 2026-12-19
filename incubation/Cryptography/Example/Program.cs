using Wiaoj.Cryptography;

byte[] abc = Convert.FromHexString("BA7816BF8F01CFEA414140DE5DAE2223B00361A396177A9CB410FF61F20015AD");
if(args.Length == 1 && args[0] == "--verify") {
    byte[] empty = Convert.FromHexString("E3B0C44298FC1C149AFBF4C8996FB92427AE41E4649B934CA495991B7852B855");
    Check(Sha256Integrity.Matches("abc"u8, abc));
    Check(Sha256Integrity.Matches([], empty));
    Check(!Sha256Integrity.Matches("abd"u8, abc));
    Check(!Sha256Integrity.Matches("abc"u8, abc.AsSpan(1)));
    using MemoryStream stream = new("xabc"u8.ToArray());
    stream.Position = 1;
    Check(!Sha256Integrity.MatchesStream(stream, []));
    Check(stream.Position == 1);
    Check(Sha256Integrity.MatchesStream(stream, abc));
    Check(stream.CanRead && stream.Position == 4);
    stream.Position = 0;
    Check(!Sha256Integrity.MatchesStream(stream, abc));
    Console.WriteLine("9 SHA-256 integrity checks passed.");
    return 0;
}

if(args.Length != 2 || args[1].Length != 64) {
    Console.Error.WriteLine("Usage: Example <file> <trusted 64-character hex digest> | --verify");
    return 2;
}
byte[] digest;
try { digest = Convert.FromHexString(args[1]); }
catch(FormatException) { Console.Error.WriteLine("Invalid SHA-256 hex digest."); return 2; }
using FileStream file = File.OpenRead(args[0]);
bool matches = Sha256Integrity.MatchesStream(file, digest);
Console.WriteLine(matches ? "Digest matches." : "Digest mismatch.");
return matches ? 0 : 1;

static void Check(bool ok) {
    if(!ok) throw new InvalidOperationException("Unexpected SHA-256 verification result.");
}
