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
        Assert.False(headers.ReadFetchUser().Value);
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

        AssertStatus(absent, HttpValueParseStatus.Absent);
        AssertStatus(presentEmpty, HttpValueParseStatus.Invalid);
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

        AssertStatus(repeats, HttpValueParseStatus.Invalid);
        AssertStatus(joined, HttpValueParseStatus.Invalid);
    }

    [Fact]
    public void Limits_and_unsupported_tokens_preserve_core_statuses() {
        IHeaderDictionary headers = new HeaderDictionary {
            ["Sec-Fetch-Site"] = "FUTURE",
            ["Sec-Fetch-Mode"] = "FUTURE",
            ["Sec-Fetch-Dest"] = "FUTURE",
            ["Sec-Fetch-User"] = "?1"
        };

        Assert.Equal(HttpValueParseStatus.Unsupported, headers.ReadFetchSite().Status);
        Assert.Equal(HttpValueParseStatus.Unsupported, headers.ReadFetchMode().Status);
        Assert.Equal(HttpValueParseStatus.Unsupported, headers.ReadFetchDestination().Status);
        Assert.True(headers.ReadFetchUser().Value);

        var noCharacters = new HttpInputLimits(0, 1);
        Assert.Equal(HttpValueParseStatus.LimitExceeded, headers.ReadFetchSite(noCharacters).Status);
        Assert.Equal(HttpValueParseStatus.LimitExceeded, headers.ReadFetchMode(noCharacters).Status);
        Assert.Equal(HttpValueParseStatus.LimitExceeded, headers.ReadFetchDestination(noCharacters).Status);
        Assert.Equal(HttpValueParseStatus.LimitExceeded, headers.ReadFetchUser(noCharacters).Status);
    }

    private static void AssertStatus(IHeaderDictionary headers, HttpValueParseStatus status) {
        Assert.Equal(status, headers.ReadFetchSite().Status);
        Assert.Equal(status, headers.ReadFetchMode().Status);
        Assert.Equal(status, headers.ReadFetchDestination().Status);
        Assert.Equal(status, headers.ReadFetchUser().Status);
    }
}
