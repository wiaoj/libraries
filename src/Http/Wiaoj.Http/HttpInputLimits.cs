namespace Wiaoj.Http;

/// <summary>Opt-in work limits. Counts raw list elements (including malformed/empty elements),
/// or decoded query pairs and their total key/value characters. Transport byte limits remain server configuration.</summary>
public sealed class HttpInputLimits {
    public static HttpInputLimits Unlimited { get; } = new(int.MaxValue,int.MaxValue);
    public int MaxCharacters { get; }
    public int MaxItems { get; }
    public HttpInputLimits(int maxCharacters, int maxItems) {
        ArgumentOutOfRangeException.ThrowIfNegative(maxCharacters);
        ArgumentOutOfRangeException.ThrowIfNegative(maxItems);
        MaxCharacters = maxCharacters; MaxItems = maxItems;
    }
    public bool Allows(long characters, long items) => characters >= 0 && items >= 0 && characters <= MaxCharacters && items <= MaxItems;
}
