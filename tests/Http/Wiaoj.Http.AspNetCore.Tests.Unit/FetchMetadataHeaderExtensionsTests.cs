using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;

namespace Wiaoj.Http.AspNetCore.Tests.Unit;

public sealed class FetchMetadataHeaderExtensionsTests {
    [Fact]
    public void Header_names_are_case_insensitive_and_all_four_readers_preserve_wire_values() {
        IHeaderDictionary headers = new HeaderDictionary {
            ["sEC-fETCh-siTe"] = "none",
            ["sec-fetch-mode"] = "navigate",
            ["SEC-FETCH-DEST"] = "empty",
            ["Sec-Fetch-User"] = "?0"
        };

        Assert.Equal(FetchSite.None, headers.ReadFetchSite().Value);
        Assert.Equal(FetchMode.Navigate, headers.ReadFetchMode().Value);
        Assert.Equal(FetchDestination.Empty, headers.ReadFetchDestination().Value);
        Assert.True(headers.ReadFetchUser() is HttpSuccess<bool>(false));
        Assert.Equal(FetchSite.None, headers.ReadFetchSite(null).Value);
        Assert.Equal(FetchMode.Navigate, headers.ReadFetchMode(null).Value);
        Assert.Equal(FetchDestination.Empty, headers.ReadFetchDestination(null).Value);
        Assert.True(headers.ReadFetchUser(null) is HttpSuccess<bool>(false));
        Assert.Equal(4, headers.Count);
    }

    [Fact]
    public void Adapter_distinguishes_absent_from_a_present_key_with_no_value() {
        IHeaderDictionary absent = new HeaderDictionary();
        IHeaderDictionary presentEmpty = new HeaderDictionary(new Dictionary<string, StringValues> {
            ["Sec-Fetch-Site"] = StringValues.Empty,
            ["Sec-Fetch-Mode"] = StringValues.Empty,
            ["Sec-Fetch-Dest"] = StringValues.Empty,
            ["Sec-Fetch-User"] = StringValues.Empty
        });

        AssertCases(absent, typeof(HttpAbsent));
        AssertCases(presentEmpty, typeof(HttpInvalid));
    }

    [Fact]
    public void Physical_repeats_and_merged_lists_are_both_rejected() {
        IHeaderDictionary repeats = new HeaderDictionary {
            ["Sec-Fetch-Site"] = new StringValues(["same-origin", "same-origin"]),
            ["Sec-Fetch-Mode"] = new StringValues(["cors", "navigate"]),
            ["Sec-Fetch-Dest"] = new StringValues(["image", "script"]),
            ["Sec-Fetch-User"] = new StringValues(["?1", "?0"])
        };
        IHeaderDictionary joined = new HeaderDictionary {
            ["Sec-Fetch-Site"] = "same-origin,same-origin",
            ["Sec-Fetch-Mode"] = "cors, navigate",
            ["Sec-Fetch-Dest"] = "image, script",
            ["Sec-Fetch-User"] = "?1, ?0"
        };

        AssertCases(repeats, typeof(HttpInvalid));
        AssertCases(joined, typeof(HttpInvalid));
    }

    [Fact]
    public void Limits_and_unsupported_tokens_preserve_core_cases() {
        IHeaderDictionary headers = new HeaderDictionary {
            ["Sec-Fetch-Site"] = "FUTURE",
            ["Sec-Fetch-Mode"] = "FUTURE",
            ["Sec-Fetch-Dest"] = "FUTURE",
            ["Sec-Fetch-User"] = "?1"
        };

        Assert.True(headers.ReadFetchSite() is HttpUnsupported);
        Assert.True(headers.ReadFetchMode() is HttpUnsupported);
        Assert.True(headers.ReadFetchDestination() is HttpUnsupported);
        Assert.True(headers.ReadFetchUser().Value);

        var noCharacters = new HttpInputLimits(0, 1);
        Assert.True(headers.ReadFetchSite(noCharacters) is HttpLimitExceeded);
        Assert.True(headers.ReadFetchMode(noCharacters) is HttpLimitExceeded);
        Assert.True(headers.ReadFetchDestination(noCharacters) is HttpLimitExceeded);
        Assert.True(headers.ReadFetchUser(noCharacters) is HttpLimitExceeded);
    }

    private static void AssertCase<T>(HttpResult<T> result, Type expectedCase) where T : notnull {
        Assert.Equal(expectedCase, result switch {
            HttpAbsent => typeof(HttpAbsent),
            HttpInvalid => typeof(HttpInvalid),
            _ => throw new InvalidOperationException("Unexpected result case.")
        });
        Assert.False(result.TryGetValue(out _));
        Assert.Throws<InvalidOperationException>(() => result.Value);
    }

    private static void AssertCases(IHeaderDictionary headers, Type expectedCase) {
        AssertCase(headers.ReadFetchSite(), expectedCase);
        AssertCase(headers.ReadFetchMode(), expectedCase);
        AssertCase(headers.ReadFetchDestination(), expectedCase);
        AssertCase(headers.ReadFetchUser(), expectedCase);
    }
}
