using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Microsoft.EntityFrameworkCore.ValueGeneration;

namespace Wiaoj.Identifiers.EntityFrameworkCore;

/// <summary>Stores a GUID-backed identifier as its raw <see cref="Guid"/> value.</summary>
/// <typeparam name="TId">The identifier type.</typeparam>
public sealed class GuidIdentifierValueConverter<TId> : ValueConverter<TId, Guid> where TId : struct, IGuidIdentifier<TId> {
    /// <summary>Creates a converter that preserves the identifier's kind validation on reads.</summary>
    public GuidIdentifierValueConverter() : base(id => id.ToGuid(), value => FromGuid(value)) {
    }

    private static TId FromGuid(Guid value) => TId.FromGuid(value);
}

internal sealed class GuidIdentifierValueGenerator<TId> : ValueGenerator<TId> where TId : struct, IGuidIdentifier<TId> {
    public override bool GeneratesTemporaryValues => false;

    public override TId Next(EntityEntry entry) => TId.New();
}
