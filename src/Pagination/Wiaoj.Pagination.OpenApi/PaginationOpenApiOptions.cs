using Wiaoj.Preconditions;

namespace Wiaoj.Pagination.OpenApi;

/// <summary>Controls how offset-paging query parameters are documented.</summary>
/// <remarks>These settings affect OpenAPI only. They do not change request binding.</remarks>
public sealed class PaginationOpenApiOptions {
    /// <summary>Gets or sets the name the endpoint accepts for the page number.</summary>
    public string PageName { get; set; } = PaginationParameters.Page;

    /// <summary>Gets or sets the name the endpoint accepts for the page size.</summary>
    public string SizeName { get; set; } = PaginationParameters.Size;

    /// <summary>Gets or sets whether case-only matches are renamed to the configured spelling. Defaults to true.</summary>
    public bool RewriteCasing { get; set; } = true;

    internal void Validate() {
        Preca.ThrowIfNullOrWhiteSpace(this.PageName);
        Preca.ThrowIfNullOrWhiteSpace(this.SizeName);
        Preca.ThrowIf(this.PageName.Equals(this.SizeName, StringComparison.OrdinalIgnoreCase),
            "The offset page and size parameter names must be different.");
    }
}
