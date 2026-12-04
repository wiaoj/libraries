using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Wiaoj.Pagination;
using Wiaoj.Pagination.Signing;
using Wiaoj.Querying.Pagination.EntityFrameworkCore.Tests.Integration.Fixtures;
using Wiaoj.Security;
using Wiaoj.Security.Testing;

namespace Wiaoj.Querying.Pagination.EntityFrameworkCore.Tests.Integration;

[Trait("Category", "Integration")]
public sealed class SecurityCursorRotationTests {
    [Fact]
    public async Task Managed_security_version_rotates_in_place_and_verifies_previous_keys_until_removal() {
        CancellationToken ct = TestContext.Current.CancellationToken;
        HostApplicationBuilder builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
        builder.Logging.ClearProviders();
        builder.Services.AddWiaojSecurity().AddManagedProtector<CursorContext>();
        builder.Services.Replace(ServiceDescriptor.Singleton<IMasterKeyProvider, FakeMasterKeyProvider>());
        InMemoryEncryptionKeyStore store = new();
        builder.Services.Replace(ServiceDescriptor.Singleton<IEncryptionKeyStore>(store));
        builder.Services.AddSingleton(services => KeysetCursorSigning.FromSecurity(
            "test.managed.assets", services.GetRequiredService<ISubkeyDeriver<CursorContext>>()));
        using IHost host = builder.Build();
        await host.StartAsync(ct);

        ISubkeyDeriver<CursorContext> deriver = host.Services.GetRequiredService<ISubkeyDeriver<CursorContext>>();
        KeysetCursorSigning signing = host.Services.GetRequiredService<KeysetCursorSigning>();
        var (db, connection, recorder) = AssetContext.Create();
        await using var ownedConnection = connection;
        await using var ownedDb = db;
        db.Assets.AddRange(new() { Id = 17, Priority = 3 }, new() { Id = 11, Priority = 3 }, new() { Id = 5, Priority = 2 });
        await db.SaveChangesAsync(ct);

        CursorResult<AssetSummary> original = await FetchAsync(signing, CursorToken.Empty);
        Assert.Equal("1", KeyId(original.Metadata.StartCursor));
        Assert.Equal("1", KeyId(original.Metadata.EndCursor));
        Assert.Equal(original.Metadata.EndCursor, (await FetchAsync(signing, CursorToken.Empty)).Metadata.EndCursor);

        await using(AsyncServiceScope scope = host.Services.CreateAsyncScope()) {
            await scope.ServiceProvider.GetRequiredService<KeyRotationService<CursorContext>>().ForceRotateAsync(ct);
        }

        CursorResult<AssetSummary> rotated = await FetchAsync(signing, CursorToken.Empty);
        Assert.Equal("2", KeyId(rotated.Metadata.StartCursor));
        Assert.Equal("2", KeyId(rotated.Metadata.EndCursor));
        Assert.NotEqual(original.Metadata.EndCursor, rotated.Metadata.EndCursor);
        CursorResult<AssetSummary> fromPrevious = await FetchAsync(signing, CursorToken.Parse(original.Metadata.EndCursor.Value));
        Assert.Equal(5L, Assert.Single(fromPrevious.Items.AsSpan().ToArray()).Id);
        Assert.Equal("2", KeyId(fromPrevious.Metadata.EndCursor));

        KeysetCursorSigning otherScope = KeysetCursorSigning.FromSecurity("test.other.assets", deriver);
        QueryValidationException purposeError = await Assert.ThrowsAsync<QueryValidationException>(
            () => FetchAsync(otherScope, rotated.Metadata.EndCursor));
        Assert.Equal(QueryValidationErrorCode.InvalidCursor, Assert.Single(purposeError.Errors).ErrorCode);

        EncryptionKeyRecord current = Assert.Single(await store.LoadKeysAsync(nameof(CursorContext), ct), key => !key.IsRetired);
        store.Clear();
        await store.SaveKeyAsync(current, ct);
        await Assert.IsType<ManagedSecretProtector<CursorContext>>(deriver).ReloadAsync(ct);

        recorder.Commands.Clear();
        QueryValidationException retirementError = await Assert.ThrowsAsync<QueryValidationException>(
            () => FetchAsync(signing, original.Metadata.EndCursor));
        Assert.Equal(QueryValidationErrorCode.InvalidCursor, Assert.Single(retirementError.Errors).ErrorCode);
        Assert.Empty(recorder.Commands);
        Assert.Equal(fromPrevious.Metadata.EndCursor, (await FetchAsync(signing, rotated.Metadata.EndCursor)).Metadata.EndCursor);

        await host.StopAsync(ct);

        Task<CursorResult<AssetSummary>> FetchAsync(KeysetCursorSigning policy, CursorToken token) =>
            db.Assets.AsNoTracking().ToCursorResultAsync(QueryRequest.Parse("sort=-Priority"), new KeysetAssetSchema(),
                new CursorRequest(token, 2), policy, ct);
    }

    [Fact]
    public void Invalid_policy_configuration_keeps_argument_contracts() {
        KeysetCursorSigningKey key = new("current", new byte[32]);
        Assert.Throws<ArgumentNullException>("deriver", () => KeysetCursorSigning.FromSecurity<CursorContext>("scope", null!));
        Assert.Throws<ArgumentNullException>("purpose", () => new KeysetCursorSigning(null!, key));
        Assert.Throws<ArgumentNullException>("activeKey", () => new KeysetCursorSigning("scope", null!));
        Assert.Throws<ArgumentNullException>("id", () => new KeysetCursorSigningKey(null!, new byte[32]));
        Assert.Throws<ArgumentException>("purpose", () => new KeysetCursorSigning("not valid", key));
        Assert.Throws<ArgumentException>("verificationKeys", () => new KeysetCursorSigning("scope", key, [key]));
        Assert.Throws<ArgumentException>("id", () => new KeysetCursorSigningKey("not valid", new byte[32]));
        Assert.Throws<ArgumentException>("secret", () => new KeysetCursorSigningKey("v1", new byte[31]));
    }

    private static string KeyId(CursorToken cursor) {
        byte[] bytes = cursor.ToBytes();
        return Encoding.ASCII.GetString(bytes.AsSpan(3, bytes[2]));
    }

    private sealed class CursorContext : ISecretContext;
}
