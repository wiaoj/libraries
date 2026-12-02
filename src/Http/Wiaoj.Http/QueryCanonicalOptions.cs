namespace Wiaoj.Http;

public enum QueryNullValueHandling { Empty, KeyOnly, Omit }

/// <summary>Query semantics belong to the application. Default preserves key case and repeated value order.</summary>
public sealed record QueryCanonicalOptions {
    public bool LowercaseKeys { get; init; }
    public bool SortValues { get; init; }
    private readonly QueryNullValueHandling _nullValues;
    public QueryNullValueHandling NullValues { get => _nullValues; init => _nullValues = Enum.IsDefined(value) ? value : throw new ArgumentOutOfRangeException(nameof(NullValues)); }
    public static QueryCanonicalOptions Default { get; } = new();
    public static QueryCanonicalOptions CaseInsensitiveSorted { get; } = new() { LowercaseKeys = true, SortValues = true };
}
