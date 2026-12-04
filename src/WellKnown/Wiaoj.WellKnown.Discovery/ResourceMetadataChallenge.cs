using Wiaoj.Http;
using Wiaoj.Preconditions;

namespace Wiaoj.WellKnown.Discovery;

/// <summary>
/// Finds the RFC 9728 <c>resource_metadata</c> parameter in <c>WWW-Authenticate</c> challenges.
/// </summary>
/// <remarks>
/// §5.1 allows the parameter on any scheme — <c>Bearer</c>, <c>DPoP</c> — and beside any other parameter, so the header is
/// read as RFC 9110 §11.6.1 challenges: parameter names are case-insensitive, values are tokens or quoted strings, and a
/// comma inside a quoted string does not end the parameter.
/// </remarks>
public static class ResourceMetadataChallenge {
    /// <summary>The parameter name defined by RFC 9728 §5.1.</summary>
    public const string ParameterName = "resource_metadata";

    /// <summary>
    /// Returns the <c>resource_metadata</c> URL advertised by <paramref name="response"/>, or null when it advertises none.
    /// </summary>
    /// <param name="response">A response, normally a 401.</param>
    /// <returns>The advertised URL as written, or null.</returns>
    /// <exception cref="OAuthDiscoveryException">
    /// The challenge list has malformed syntax or advertises ambiguous metadata.
    /// </exception>
    public static string? Find(HttpResponseMessage response) {
        Preca.ThrowIfNull(response);

        return response.Headers.NonValidated.TryGetValues("WWW-Authenticate", out System.Net.Http.Headers.HeaderStringValues values)
            ? Find(values)
            : null;
    }

    /// <summary>
    /// Returns the <c>resource_metadata</c> URL in <paramref name="headerValues"/>, or null when there is none.
    /// </summary>
    /// <param name="headerValues">The <c>WWW-Authenticate</c> field values.</param>
    /// <returns>The advertised URL as written, or null.</returns>
    /// <exception cref="OAuthDiscoveryException">The challenge list has malformed syntax or advertises ambiguous metadata.</exception>
    public static string? Find(IEnumerable<string> headerValues) {
        Preca.ThrowIfNull(headerValues);

        if(!AuthenticationChallenges.TryParse(headerValues, out IReadOnlyList<AuthenticationChallenge>? challenges)) {
            throw new OAuthDiscoveryException(OAuthDiscoveryFailure.MalformedChallenge,
                "The WWW-Authenticate field is not a valid authentication challenge list.");
        }

        string? found = null;
        foreach(AuthenticationChallenge challenge in challenges) {
            HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);
            foreach(AuthenticationChallengeParameter parameter in challenge.Parameters) {
                bool isMetadata = parameter.Name.Equals(ParameterName, StringComparison.OrdinalIgnoreCase);
                bool duplicate = !names.Add(parameter.Name);
                if(!isMetadata) {
                    if(duplicate) {
                        throw new OAuthDiscoveryException(OAuthDiscoveryFailure.MalformedChallenge,
                            "An authentication challenge repeats the same parameter name.");
                    }
                    continue;
                }

                if(duplicate || (found is not null && !found.Equals(parameter.Value, StringComparison.Ordinal))) {
                    throw new OAuthDiscoveryException(OAuthDiscoveryFailure.AmbiguousChallenge,
                        "The response repeats resource_metadata in one challenge or advertises different metadata URLs.");
                }

                found = parameter.Value;
            }
        }

        return found;
    }
}
