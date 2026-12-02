using System.Globalization;
using Microsoft.AspNetCore.Http;

namespace Wiaoj.Pagination.AspNetCore;

/// <summary>Binds optional page/size query values to an Int64 page request, with explicit HTTP defaults.</summary>
/// <remarks>Use directly in Minimal APIs, without AsParameters. Duplicate, empty or malformed values return 400.</remarks>
public readonly record struct PageParameters {
    /// <summary>Gets the bound core request.</summary>
    public PageRequest Request { get; }
    /// <summary>Gets the one-based Int64 page number.</summary>
    public long Page => Request.Page;
    /// <summary>Gets the bounded Int32 page capacity.</summary>
    public int Size => Request.Size;
    private PageParameters(PageRequest request) { Request = request; }
    /// <summary>Binds a page request; absent page/size use page 1 and PageRequest.DefaultSize.</summary>
    public static ValueTask<PageParameters> BindAsync(HttpContext context) {
        ArgumentNullException.ThrowIfNull(context);
        var query = context.Request.Query;
        long page = 1; int size = PageRequest.DefaultSize;
        if(query.TryGetValue(PaginationParameters.Page, out var pages)) {
            if(pages.Count != 1 || string.IsNullOrEmpty(pages[0]) || !long.TryParse(pages[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out page)) throw Invalid(PaginationParameters.Page);
        }
        if(query.TryGetValue(PaginationParameters.Size, out var sizes)) {
            if(sizes.Count != 1 || string.IsNullOrEmpty(sizes[0]) || !int.TryParse(sizes[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out size)) throw Invalid(PaginationParameters.Size);
        }
        return ValueTask.FromResult(new PageParameters(new(page, size)));
    }
    /// <summary>Returns the bound core request.</summary>
    public PageRequest ToPageRequest() => Request;
    /// <summary>Converts bound parameters to the core request.</summary>
    public static implicit operator PageRequest(PageParameters parameters) => parameters.Request;
    private static BadHttpRequestException Invalid(string name) => new($"Invalid pagination parameter '{name}'.", StatusCodes.Status400BadRequest);
}
