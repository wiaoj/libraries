namespace Wiaoj.Ddd.EntityFrameworkCore;

/// <summary>Convenience extensions for <see cref="IDddEfCoreOptionsBuilder"/>.</summary>
public static class DddEfCoreOptionsBuilderExtensions {
    /// <summary>
    /// Uses System.Text.Json as the serializer for Outbox messages with default options.
    /// </summary>
    public static IDddEfCoreOptionsBuilder UseSystemTextJson(this IDddEfCoreOptionsBuilder builder) {
        ArgumentNullException.ThrowIfNull(builder);
        return builder.UseSystemTextJson(_ => { });
    }
}
