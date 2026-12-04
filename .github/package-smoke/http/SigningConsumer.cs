using Microsoft.Extensions.DependencyInjection;
using Wiaoj.Pagination;
using Wiaoj.Pagination.Signing;

var services = new ServiceCollection();
IPaginationBuilder builder = services.AddPagination();
if (!ReferenceEquals(services, builder.Services) || services.Count != 0)
    throw new InvalidOperationException("The transport-neutral builder registered an implicit feature.");

var key = new KeysetCursorSigningKey("key-old", Enumerable.Range(0, 32).Select(static n => (byte)n).ToArray());
var policy = new KeysetCursorSigning("catalog.v1", key);
byte[] data = [1, 2, 3, 4];
CursorToken signed = policy.BeginPage().Sign(data);
const string expected = "UwEHa2V5LW9sZAECAwREGhhTLlYMgXeBfyl8UuOr4rGh08dianLaIGnZYmiBYg";
if (signed.Value != expected || !policy.TryVerify(CursorToken.Parse(expected), out byte[] output) || !output.AsSpan().SequenceEqual(data))
    throw new InvalidOperationException("The signing package did not round-trip the unchanged v1 wire envelope.");

Console.WriteLine("Signing-only local NuGet consumer verified the v1 golden cursor.");
