using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Wiaoj.Ddd.ValueObjects;

namespace Wiaoj.Ddd.EntityFrameworkCore.ValueConverters;
/// <summary>
/// Converts strongly-typed IDs (implementing IId) to their underlying primitive type and vice versa.
/// </summary>
public sealed class StronglyTypedIdValueConverter<TId, TValue> : ValueConverter<TId, TValue>
    where TId : IId<TId, TValue>
    where TValue : notnull {

    /// <summary>Creates a converter using the provider's default mapping hints.</summary>
    public StronglyTypedIdValueConverter() : this(null) { }

    /// <summary>Creates a converter with optional provider mapping hints for the underlying database value.</summary>
    public StronglyTypedIdValueConverter(ConverterMappingHints? mappingHints)
        : base(
            id => id.Value,
            value => CreateFromValue(value),
            mappingHints) { }

    private static TId CreateFromValue(TValue value) {
        return TId.From(value);
    }
}