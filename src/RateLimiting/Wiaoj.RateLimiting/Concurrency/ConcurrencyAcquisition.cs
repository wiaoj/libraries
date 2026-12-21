using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

using Wiaoj.Preconditions;

#pragma warning disable IDE0130 // Namespace does not match folder structure - Public API is intentionally grouped under the package root namespace; folders only organize the implementation.
namespace Wiaoj.RateLimiting;
#pragma warning restore IDE0130 // Namespace does not match folder structure

/// <summary>Returns an owned permit or a rejection. A default result is an unspecified rejection.</summary>
/// <remarks>Rejection equality includes the scope. Compare the extracted rejection alone to ignore scope.</remarks>
[Union]
public readonly struct ConcurrencyAcquisition : IUnion {
    private readonly IConcurrencyPermit? _permit;
    private readonly RateLimitRejection _rejection;

    /// <summary>Transfers ownership of the permit to the recipient.</summary>
    public ConcurrencyAcquisition(IConcurrencyPermit permit) {
        Preca.ThrowIfNull(permit);
        this._permit = permit;
    }

    /// <summary>Reports a refusal without transferring any resource.</summary>
    public ConcurrencyAcquisition(RateLimitRejection rejection) => this._rejection = rejection;

    internal ConcurrencyAcquisition(RateLimitRejection rejection, int scope) : this(rejection) => RejectedScope = scope;

    internal ConcurrencyAcquisition(RateLimitRejection rejection, int scope, int depth) : this(rejection, scope) =>
        RejectedDepth = depth;

    /// <summary>Depth of the refusing rule when supplied. The root has depth zero.</summary>
    public int? RejectedDepth { get; }

    /// <summary>Zero-based preorder index of the refusing rule when supplied. The root is zero.</summary>
    public int? RejectedScope { get; }

    /// <summary>Gets the permit or boxed rejection. Prefer typed patterns.</summary>
    public object Value => this._permit is null ? this._rejection : this._permit;

    /// <summary>Every result has a case.</summary>
    public bool HasValue => true;

    /// <summary>Extracts the same permit reference from every copy of this result.</summary>
    public bool TryGetValue([NotNullWhen(true)] out IConcurrencyPermit? permit) {
        permit = this._permit;
        return permit is not null;
    }

    /// <summary>Extracts a rejection without boxing.</summary>
    public bool TryGetValue(out RateLimitRejection rejection) {
        rejection = this._rejection;
        return this._permit is null;
    }
}
