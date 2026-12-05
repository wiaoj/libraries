using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Wiaoj.Ddd.ValueObjects;

namespace Wiaoj.Ddd.EntityFrameworkCore.ValueConverters;
/// <summary>
/// Converts the custom RowVersion struct to a byte array for database storage.
/// </summary>
public class RowVersionConverter : ValueConverter<RowVersion, byte[]> {
    /// <summary>Creates a converter that reads row versions from database bytes and writes their underlying bytes.</summary>
    public RowVersionConverter()
        : base(
            v => v.Value,
            v => RowVersion.From(v)) { }
}