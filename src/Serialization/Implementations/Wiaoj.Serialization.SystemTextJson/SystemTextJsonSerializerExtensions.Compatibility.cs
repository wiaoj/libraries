using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Current = Wiaoj.Serialization.SystemTextJsonSerializerExtensions;

namespace Wiaoj.Serialization.DependencyInjection;

/// <summary>
/// Where these methods were before they moved to <see cref="Current"/>, kept so an assembly built against the old
/// namespace — a published Tyto package, say — still binds to them at run time.
/// </summary>
/// <remarks>
/// Plain static methods, not extensions, so source written today sees only <see cref="Current"/>: a caller compiled
/// before the move binds by type, name and signature, none of which an extension's attribute is part of.
/// </remarks>
[EditorBrowsable(EditorBrowsableState.Never)]
[Obsolete("Moved to Wiaoj.Serialization.SystemTextJsonSerializerExtensions; kept for assemblies built before the move.")]
public static class SystemTextJsonSerializerExtensions {
    /// <inheritdoc cref="Current.UseSystemTextJson(ISerializationBuilder)"/>
    public static ISerializerConfigurator<KeylessRegistration> UseSystemTextJson(ISerializationBuilder builder) => Current.UseSystemTextJson(builder);
    /// <inheritdoc cref="Current.UseSystemTextJson(ISerializationBuilder, JsonSerializerOptions)"/>
    public static ISerializerConfigurator<KeylessRegistration> UseSystemTextJson(ISerializationBuilder builder, JsonSerializerOptions options) => Current.UseSystemTextJson(builder, options);
    /// <inheritdoc cref="Current.UseSystemTextJson(ISerializationBuilder, IJsonTypeInfoResolver)"/>
    public static ISerializerConfigurator<KeylessRegistration> UseSystemTextJson(ISerializationBuilder builder, IJsonTypeInfoResolver resolver) => Current.UseSystemTextJson(builder, resolver);
    /// <inheritdoc cref="Current.UseSystemTextJson(ISerializationBuilder, Action{JsonSerializerOptions})"/>
    public static ISerializerConfigurator<KeylessRegistration> UseSystemTextJson(ISerializationBuilder builder, Action<JsonSerializerOptions> configure) => Current.UseSystemTextJson(builder, configure);
    /// <inheritdoc cref="Current.UseSystemTextJson{TKey}(ISerializationBuilder)"/>
    public static ISerializerConfigurator<TKey> UseSystemTextJson<TKey>(ISerializationBuilder builder) where TKey : ISerializerKey => Current.UseSystemTextJson<TKey>(builder);
    /// <inheritdoc cref="Current.UseSystemTextJson{TKey}(ISerializationBuilder, JsonSerializerOptions)"/>
    public static ISerializerConfigurator<TKey> UseSystemTextJson<TKey>(ISerializationBuilder builder, JsonSerializerOptions options) where TKey : ISerializerKey => Current.UseSystemTextJson<TKey>(builder, options);
    /// <inheritdoc cref="Current.UseSystemTextJson{TKey}(ISerializationBuilder, IJsonTypeInfoResolver)"/>
    public static ISerializerConfigurator<TKey> UseSystemTextJson<TKey>(ISerializationBuilder builder, IJsonTypeInfoResolver resolver) where TKey : ISerializerKey => Current.UseSystemTextJson<TKey>(builder, resolver);
    /// <inheritdoc cref="Current.UseSystemTextJson{TKey,TContext}(ISerializationBuilder)"/>
    public static ISerializerConfigurator<TKey> UseSystemTextJson<TKey, TContext>(ISerializationBuilder builder) where TKey : ISerializerKey where TContext : JsonSerializerContext, new() => Current.UseSystemTextJson<TKey, TContext>(builder);
    /// <inheritdoc cref="Current.UseSystemTextJson{TKey}(ISerializationBuilder, Action{JsonSerializerOptions})"/>
    public static ISerializerConfigurator<TKey> UseSystemTextJson<TKey>(ISerializationBuilder builder, Action<JsonSerializerOptions> configure) where TKey : ISerializerKey => Current.UseSystemTextJson<TKey>(builder, configure);
    /// <inheritdoc cref="Current.TryUseSystemTextJson(ISerializationBuilder)"/>
    public static ISerializerConfigurator<KeylessRegistration> TryUseSystemTextJson(ISerializationBuilder builder) => Current.TryUseSystemTextJson(builder);
    /// <inheritdoc cref="Current.TryUseSystemTextJson(ISerializationBuilder, JsonSerializerOptions)"/>
    public static ISerializerConfigurator<KeylessRegistration> TryUseSystemTextJson(ISerializationBuilder builder, JsonSerializerOptions options) => Current.TryUseSystemTextJson(builder, options);
    /// <inheritdoc cref="Current.TryUseSystemTextJson(ISerializationBuilder, IJsonTypeInfoResolver)"/>
    public static ISerializerConfigurator<KeylessRegistration> TryUseSystemTextJson(ISerializationBuilder builder, IJsonTypeInfoResolver resolver) => Current.TryUseSystemTextJson(builder, resolver);
    /// <inheritdoc cref="Current.TryUseSystemTextJson(ISerializationBuilder, Action{JsonSerializerOptions})"/>
    public static ISerializerConfigurator<KeylessRegistration> TryUseSystemTextJson(ISerializationBuilder builder, Action<JsonSerializerOptions> configure) => Current.TryUseSystemTextJson(builder, configure);
    /// <inheritdoc cref="Current.TryUseSystemTextJson{TKey}(ISerializationBuilder)"/>
    public static ISerializerConfigurator<TKey> TryUseSystemTextJson<TKey>(ISerializationBuilder builder) where TKey : ISerializerKey => Current.TryUseSystemTextJson<TKey>(builder);
    /// <inheritdoc cref="Current.TryUseSystemTextJson{TKey}(ISerializationBuilder, JsonSerializerOptions)"/>
    public static ISerializerConfigurator<TKey> TryUseSystemTextJson<TKey>(ISerializationBuilder builder, JsonSerializerOptions options) where TKey : ISerializerKey => Current.TryUseSystemTextJson<TKey>(builder, options);
    /// <inheritdoc cref="Current.TryUseSystemTextJson{TKey}(ISerializationBuilder, IJsonTypeInfoResolver)"/>
    public static ISerializerConfigurator<TKey> TryUseSystemTextJson<TKey>(ISerializationBuilder builder, IJsonTypeInfoResolver resolver) where TKey : ISerializerKey => Current.TryUseSystemTextJson<TKey>(builder, resolver);
    /// <inheritdoc cref="Current.TryUseSystemTextJson{TKey,TContext}(ISerializationBuilder)"/>
    public static ISerializerConfigurator<TKey> TryUseSystemTextJson<TKey, TContext>(ISerializationBuilder builder) where TKey : ISerializerKey where TContext : JsonSerializerContext, new() => Current.TryUseSystemTextJson<TKey, TContext>(builder);
    /// <inheritdoc cref="Current.TryUseSystemTextJson{TKey}(ISerializationBuilder, Action{JsonSerializerOptions})"/>
    public static ISerializerConfigurator<TKey> TryUseSystemTextJson<TKey>(ISerializationBuilder builder, Action<JsonSerializerOptions> configure) where TKey : ISerializerKey => Current.TryUseSystemTextJson<TKey>(builder, configure);
    /// <inheritdoc cref="Current.UseSystemTextJson{TKey}(ISerializerConfigurator{TKey}, Action{JsonSerializerOptions})"/>
    public static ISerializerConfigurator<TKey> UseSystemTextJson<TKey>(ISerializerConfigurator<TKey> configurator, Action<JsonSerializerOptions> configure) where TKey : ISerializerKey => Current.UseSystemTextJson(configurator, configure);
    /// <inheritdoc cref="Current.ReplaceSystemTextJson{TKey}(ISerializationBuilder, Action{JsonSerializerOptions})"/>
    public static ISerializerConfigurator<TKey> ReplaceSystemTextJson<TKey>(ISerializationBuilder builder, Action<JsonSerializerOptions> configure) where TKey : ISerializerKey => Current.ReplaceSystemTextJson<TKey>(builder, configure);
    /// <inheritdoc cref="Current.ReplaceSystemTextJson{TKey}(ISerializerConfigurator{TKey}, Action{JsonSerializerOptions})"/>
    public static ISerializerConfigurator<TKey> ReplaceSystemTextJson<TKey>(ISerializerConfigurator<TKey> builder, Action<JsonSerializerOptions> configure) where TKey : ISerializerKey => Current.ReplaceSystemTextJson(builder, configure);
    /// <inheritdoc cref="Current.ReplaceSystemTextJson{TKey}(ISerializerConfigurator{TKey}, JsonSerializerOptions)"/>
    public static ISerializerConfigurator<TKey> ReplaceSystemTextJson<TKey>(ISerializerConfigurator<TKey> builder, JsonSerializerOptions options) where TKey : ISerializerKey => Current.ReplaceSystemTextJson(builder, options);
}
