using Wiaoj.Preconditions;

namespace Wiaoj.Querying;

/// <summary>Configures nullable cursor sort keys with codecs for their underlying types.</summary>
public static class NullableCursorRuleExtensions {
    /// <summary>Allows a nullable field to be used as a cursor sort key.</summary>
    /// <typeparam name="TEntity">The entity the field belongs to.</typeparam>
    /// <typeparam name="TKey">The underlying value type of the field.</typeparam>
    /// <param name="rule">The rule for the nullable field.</param>
    /// <param name="codec">The codec for present values. The cursor handles nulls separately.</param>
    /// <returns>The property rule builder for method chaining.</returns>
    public static PropertyRuleBuilder<TEntity, TKey?> AsCursor<TEntity, TKey>(
        this PropertyRuleBuilder<TEntity, TKey?> rule, QueryKeyCodec<TKey> codec) where TKey : struct {
        Preca.ThrowIfNull(rule);
        Preca.ThrowIfNull(codec);
        return rule.SetCursorCodec(codec);
    }
}
