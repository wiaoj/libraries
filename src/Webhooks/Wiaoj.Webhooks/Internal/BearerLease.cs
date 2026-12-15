using System.Net;
using System.Net.Http.Headers;

namespace Wiaoj.Webhooks.Internal;

internal sealed class BearerLease(string token, DateTimeOffset refreshAt, Action<BearerLease> invalidate, Func<BearerLease, Uri, bool> permits) : PreparedRequestAuthorization {
    internal DateTimeOffset RefreshAt => refreshAt;
    internal override bool IsAuthenticated => true;
    internal override bool Permits(Uri target) => permits(this, target);
    internal override void Attach(HttpRequestMessage request) {
        if(request.RequestUri is not { } target || !this.Permits(target)
            || request.Headers.Contains("Authorization") || request.Headers.Contains("Host"))
            throw new InvalidOperationException("Prepared request authorization no longer applies.");
        request.Headers.Authorization = new("Bearer", token);
    }

    internal override void Observe(HttpResponseMessage response) {
        if(response.StatusCode != HttpStatusCode.Unauthorized) return;
        foreach(AuthenticationHeaderValue challenge in response.Headers.WwwAuthenticate) {
            if(!challenge.Scheme.Equals("Bearer", StringComparison.OrdinalIgnoreCase)
                || challenge.Parameter is not string parameters) continue;

            // Do not match an error embedded in a quoted realm or description.
            foreach(string field in ChallengeFields(parameters)) {
                if(!NameValueHeaderValue.TryParse(field.Trim(), out var pair)) break;
                if(pair.Name.Equals("error", StringComparison.OrdinalIgnoreCase)
                    && pair.Value is "invalid_token" or "\"invalid_token\"") {
                    invalidate(this);
                    return;
                }
            }
        }
    }

    private static IEnumerable<string> ChallengeFields(string parameters) {
        int start = 0;
        bool quoted = false;
        for(int i = 0; i < parameters.Length; i++) {
            switch(parameters[i]) {
                case '\\' when quoted: i++; break;
                case '"': quoted = !quoted; break;
                case ',' when !quoted:
                    yield return parameters[start..i];
                    start = i + 1;
                    break;
            }
        }
        if(!quoted) yield return parameters[start..];
    }
}
