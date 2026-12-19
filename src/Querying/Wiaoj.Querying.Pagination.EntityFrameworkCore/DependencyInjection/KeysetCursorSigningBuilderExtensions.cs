using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Wiaoj.Pagination;
using Wiaoj.Preconditions;
using Wiaoj.Security;

#pragma warning disable IDE0130 // Namespace does not match folder structure
namespace Wiaoj.Querying;
#pragma warning restore IDE0130 // Namespace does not match folder structure

/// <summary>Composes the optional Pagination.Signing registration with the Querying builder.</summary>
public static class KeysetCursorSigningBuilderExtensions {
    /// <summary>Registers a named signing profile backed by the selected Security context.</summary>
    public static IQueryingBuilder AddKeysetCursorSigning<TContext>(
        this IQueryingBuilder builder,
        string profileName,
        IConfigurationSection configuration) where TContext : ISecretContext {
        Preca.ThrowIfNull(builder);
        builder.Services.AddPagination().AddKeysetCursorSigning<TContext>(profileName, configuration);
        return builder;
    }

    /// <summary>Registers a typed signing profile backed by the selected Security context.</summary>
    public static IQueryingBuilder AddKeysetCursorSigning<TProfile, TContext>(
        this IQueryingBuilder builder,
        IConfigurationSection configuration)
        where TProfile : class
        where TContext : ISecretContext {
        Preca.ThrowIfNull(builder);
        builder.Services.AddPagination().AddKeysetCursorSigning<TProfile, TContext>(configuration);
        return builder;
    }
}
