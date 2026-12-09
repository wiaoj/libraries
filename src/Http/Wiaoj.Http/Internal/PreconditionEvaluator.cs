using Wiaoj.Http.Internal;
using Wiaoj.Preconditions;
using System.Globalization;

namespace Wiaoj.Http;

internal readonly record struct RequestPreconditions : IPreconditionHeaders {
    public string? IfMatch { get; init; }
    public string? IfNoneMatch { get; init; }
    public string? IfUnmodifiedSince { get; init; }
    public string? IfModifiedSince { get; init; }
    public RequestPreconditions(string? IfMatch, string? IfNoneMatch, string? IfUnmodifiedSince, string? IfModifiedSince) {
        this.IfMatch=IfMatch; this.IfNoneMatch=IfNoneMatch; this.IfUnmodifiedSince=IfUnmodifiedSince; this.IfModifiedSince=IfModifiedSince;
    }
    public void Deconstruct(out string? ifMatch, out string? ifNoneMatch, out string? ifUnmodifiedSince, out string? ifModifiedSince) {
        ifMatch=IfMatch; ifNoneMatch=IfNoneMatch; ifUnmodifiedSince=IfUnmodifiedSince; ifModifiedSince=IfModifiedSince;
    }
    public int GetCount(PreconditionHeader header) => Value(header) is null ? 0 : 1;
    public string? GetValue(PreconditionHeader header, int index) => index == 0 && GetCount(header) != 0 ? Value(header) : throw new ArgumentOutOfRangeException(nameof(index));
    private string? Value(PreconditionHeader header) => header switch {
        PreconditionHeader.IfMatch => IfMatch, PreconditionHeader.IfNoneMatch => IfNoneMatch,
        PreconditionHeader.IfUnmodifiedSince => IfUnmodifiedSince, PreconditionHeader.IfModifiedSince => IfModifiedSince,
        _ => throw new ArgumentOutOfRangeException(nameof(header))
    };
}

/// <summary>RFC 9110 section 13.2.2, after ordinary routing/authorization checks. Range/If-Range is outside this evaluator.</summary>
internal static class PreconditionEvaluator {
    /// <summary>Evaluate raw header lines against the selected representation without partial results on limit failures.</summary>
    public static HttpReadStatus TryEvaluate<THeaders>(
        in THeaders conditions, in PreconditionFacts facts, HttpPreconditionOptions options,
        out HttpPreconditionOutcome result) where THeaders : IPreconditionHeaders {
        Preca.ThrowIfNull(options, static () => new ArgumentNullException(nameof(options)));
        bool isGetOrHead = facts.Method == PreconditionMethod.GetOrHead;
        bool resourceExists = facts.ResourceExists;
        var validators = facts.Validators;
        var limits=options.Limits;
        var current=validators.EntityTag;
        var lastModified=validators.LastModified;
        result = HttpPreconditionOutcome.Continue;
        if(!ReferenceEquals(limits,HttpInputLimits.Unlimited)) {
            long characters = 0, items = 0;
            for(int h = 0; h < 4; h++) {
                var header = (PreconditionHeader)h;
                int count = conditions.GetCount(header);
                for(int i = 0; i < count; i++) {
                    var value = conditions.GetValue(header, i).AsSpan();
                    characters += value.Length;
                    if(!limits.Allows(characters, items)) return HttpReadStatus.LimitExceeded;
                    items += h < 2 ? EntityTag.CountConditions(value,limits.MaxItems) : 1;
                    if(!limits.Allows(characters, items)) return HttpReadStatus.LimitExceeded;
                }
            }
        }
        long? modified = resourceExists ? lastModified?.ToUnixTimeSeconds() : null;
        if(conditions.GetCount(PreconditionHeader.IfMatch) > 0) {
            if(!Matches(conditions, PreconditionHeader.IfMatch, resourceExists, current, true)) { result = HttpPreconditionOutcome.PreconditionFailed; return HttpReadStatus.Success; }
        } else if(modified is { } m && TryDate(conditions, PreconditionHeader.IfUnmodifiedSince, options.TimeProvider, out long unmodified) && m > unmodified) {
            result = HttpPreconditionOutcome.PreconditionFailed; return HttpReadStatus.Success;
        }
        if(conditions.GetCount(PreconditionHeader.IfNoneMatch) > 0) {
            if(Matches(conditions, PreconditionHeader.IfNoneMatch, resourceExists, current, false))
                result = isGetOrHead ? HttpPreconditionOutcome.NotModified : HttpPreconditionOutcome.PreconditionFailed;
        } else if(isGetOrHead && modified is { } m && TryDate(conditions, PreconditionHeader.IfModifiedSince, options.TimeProvider, out long since) && m <= since)
            result = HttpPreconditionOutcome.NotModified;
        return HttpReadStatus.Success;
    }
    private static bool Matches<T>(in T conditions, PreconditionHeader header, bool exists, EntityTag current, bool strong) where T : IPreconditionHeaders {
        if(!exists) return false;
        for(int i = 0, count = conditions.GetCount(header); i < count; i++) {
            string? value = conditions.GetValue(header, i);
            if(EntityTag.IsAny(value) || EntityTag.MatchesCondition(value, current, strong)) return true;
        }
        return false;
    }
    private const int FutureYearWindow = 50;
    private const int YearsPerCentury = 100;
    private const int Rfc850YearOffset = 9;
    private const int Rfc850DateOffset = 2;
    private const int Rfc850SuffixLength = 24;
    private const int Rfc850DayMonthLength = 7;
    private const int ShortYearLength = 2;
    private const int FullYearLength = 4;
    private const string ExpandedDateFormat = "dd-MMM-yyyy HH:mm:ss 'GMT'";
    private static readonly string[] DateFormats = ["r", "ddd MMM d HH:mm:ss yyyy", "ddd MMM  d HH:mm:ss yyyy"];
    private static readonly string[] DayNames = ["Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday", "Sunday"];
    internal static bool TryDate<T>(in T conditions, PreconditionHeader header, TimeProvider clock, out long seconds) where T : IPreconditionHeaders {
        seconds = 0;
        if(conditions.GetCount(header) != 1) return false;
        var value = conditions.GetValue(header, 0).AsSpan().Trim(HttpSyntax.OptionalWhitespace);
        if(DateTimeOffset.TryParseExact(value, DateFormats, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var date)) {
            seconds = date.ToUnixTimeSeconds(); return true;
        }
        int comma = value.IndexOf(HttpSyntax.ListSeparator);
        int yearIndex = comma + Rfc850YearOffset;
        if(comma < 0 || value.Length != comma + Rfc850SuffixLength || !IsDayName(value[..comma]) ||
            !int.TryParse(value.Slice(yearIndex, ShortYearLength), NumberStyles.None, CultureInfo.InvariantCulture, out int shortYear)) return false;
        var now = clock.GetUtcNow();
        var cutoff = now.Year <= DateTime.MaxValue.Year - FutureYearWindow ? now.AddYears(FutureYearWindow) : DateTimeOffset.MaxValue;
        int year = cutoff.Year / YearsPerCentury * YearsPerCentury + shortYear;
        if(year > cutoff.Year) year -= YearsPerCentury;
        Span<char> expanded = stackalloc char[Rfc850SuffixLength];
        value.Slice(comma + Rfc850DateOffset, Rfc850DayMonthLength).CopyTo(expanded);
        year.TryFormat(expanded.Slice(Rfc850DayMonthLength, FullYearLength), out _, "D4", CultureInfo.InvariantCulture);
        value[(yearIndex + ShortYearLength)..].CopyTo(expanded[(Rfc850DayMonthLength + FullYearLength)..]);
        if(!DateTimeOffset.TryParseExact(expanded, ExpandedDateFormat, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out date)) return false;
        if(date > cutoff) {
            int pastYear = date.Year - YearsPerCentury;
            if(pastYear < 1 || date.Day > DateTime.DaysInMonth(pastYear,date.Month)) return false;
            date = new DateTimeOffset(pastYear,date.Month,date.Day,date.Hour,date.Minute,date.Second,TimeSpan.Zero);
        }
        seconds = date.ToUnixTimeSeconds(); return true;
    }
    private static bool IsDayName(ReadOnlySpan<char> value) {
        foreach(string name in DayNames) if(value.SequenceEqual(name)) return true;
        return false;
    }
}

/// <summary>Validators of the selected representation. Absent metadata is distinct from absent configuration.</summary>
internal readonly record struct RepresentationValidators {
    public EntityTag EntityTag { get; init; }
    public DateTimeOffset? LastModified { get; init; }
    public RepresentationValidators(EntityTag entityTag) { EntityTag = entityTag; }
    public RepresentationValidators(DateTimeOffset lastModified) { LastModified = lastModified; }
    public RepresentationValidators(EntityTag entityTag, DateTimeOffset lastModified) { EntityTag = entityTag; LastModified = lastModified; }
}

/// <summary>The method distinction used by HTTP conditional requests.</summary>
internal enum PreconditionMethod {
    Other,
    GetOrHead,
    Query
}

/// <summary>Facts established after routing, checks and representation selection.</summary>
internal readonly struct PreconditionFacts {
    public PreconditionMethod Method { get; }
    public bool ResourceExists { get; }
    public RepresentationValidators Validators { get; }

    public PreconditionFacts(PreconditionMethod method, bool resourceExists, RepresentationValidators validators) {
        if(!Enum.IsDefined(method)) throw new ArgumentOutOfRangeException(nameof(method));
        Method = method;
        ResourceExists = resourceExists;
        Validators = validators;
    }
}
