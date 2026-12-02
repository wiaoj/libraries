using Wiaoj.Http.Internal;
using System.Globalization;

namespace Wiaoj.Http;

public enum PreconditionResult { Continue, NotModified, PreconditionFailed }
public enum PreconditionHeader { IfMatch, IfNoneMatch, IfUnmodifiedSince, IfModifiedSince }

/// <summary>A transport-independent view of header lines. A present empty header has one empty value.</summary>
public interface IPreconditionHeaders {
    int GetCount(PreconditionHeader header);
    string? GetValue(PreconditionHeader header, int index);
}

public readonly record struct RequestPreconditions : IPreconditionHeaders {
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
public static class PreconditionEvaluator {
    public static PreconditionResult Evaluate(in RequestPreconditions conditions, bool isGetOrHead, bool resourceExists)
        => EvaluateCore(conditions,isGetOrHead,resourceExists,default, PreconditionEvaluationOptions.Default);
    public static HttpParseStatus TryEvaluate(in RequestPreconditions conditions, out PreconditionResult result, bool isGetOrHead, bool resourceExists)
        => TryEvaluateCore(conditions,out result,isGetOrHead,resourceExists,default, PreconditionEvaluationOptions.Default);
    public static PreconditionResult Evaluate(in RequestPreconditions conditions, bool isGetOrHead, bool resourceExists, EntityTag current)
        => EvaluateCore(conditions,isGetOrHead,resourceExists,new RepresentationValidators(current), PreconditionEvaluationOptions.Default);
    public static HttpParseStatus TryEvaluate(in RequestPreconditions conditions, out PreconditionResult result, bool isGetOrHead, bool resourceExists, EntityTag current)
        => TryEvaluateCore(conditions,out result,isGetOrHead,resourceExists,new RepresentationValidators(current), PreconditionEvaluationOptions.Default);
    public static PreconditionResult Evaluate(in RequestPreconditions conditions, bool isGetOrHead, bool resourceExists, DateTimeOffset lastModified)
        => EvaluateCore(conditions,isGetOrHead,resourceExists,new RepresentationValidators(lastModified), PreconditionEvaluationOptions.Default);
    public static HttpParseStatus TryEvaluate(in RequestPreconditions conditions, out PreconditionResult result, bool isGetOrHead, bool resourceExists, DateTimeOffset lastModified)
        => TryEvaluateCore(conditions,out result,isGetOrHead,resourceExists,new RepresentationValidators(lastModified), PreconditionEvaluationOptions.Default);
    public static PreconditionResult Evaluate(in RequestPreconditions conditions, bool isGetOrHead, bool resourceExists, EntityTag current, DateTimeOffset lastModified)
        => EvaluateCore(conditions,isGetOrHead,resourceExists,new RepresentationValidators(current,lastModified), PreconditionEvaluationOptions.Default);
    public static HttpParseStatus TryEvaluate(in RequestPreconditions conditions, out PreconditionResult result, bool isGetOrHead, bool resourceExists, EntityTag current, DateTimeOffset lastModified)
        => TryEvaluateCore(conditions,out result,isGetOrHead,resourceExists,new RepresentationValidators(current,lastModified), PreconditionEvaluationOptions.Default);
    public static PreconditionResult Evaluate(in RequestPreconditions conditions, bool isGetOrHead, bool resourceExists, RepresentationValidators validators)
        => EvaluateCore(conditions,isGetOrHead,resourceExists,validators, PreconditionEvaluationOptions.Default);
    public static HttpParseStatus TryEvaluate(in RequestPreconditions conditions, out PreconditionResult result, bool isGetOrHead, bool resourceExists, RepresentationValidators validators)
        => TryEvaluateCore(conditions,out result,isGetOrHead,resourceExists,validators, PreconditionEvaluationOptions.Default);
    public static PreconditionResult Evaluate(in RequestPreconditions conditions, bool isGetOrHead, bool resourceExists, RepresentationValidators validators, PreconditionEvaluationOptions options)
        => EvaluateCore(conditions,isGetOrHead,resourceExists,validators, options);
    public static HttpParseStatus TryEvaluate(in RequestPreconditions conditions, out PreconditionResult result, bool isGetOrHead, bool resourceExists, RepresentationValidators validators, PreconditionEvaluationOptions options)
        => TryEvaluateCore(conditions,out result,isGetOrHead,resourceExists,validators, options);
    public static PreconditionResult Evaluate<THeaders>(in THeaders conditions, bool isGetOrHead, bool resourceExists) where THeaders : IPreconditionHeaders
        => EvaluateCore(conditions,isGetOrHead,resourceExists,default, PreconditionEvaluationOptions.Default);
    public static HttpParseStatus TryEvaluate<THeaders>(in THeaders conditions, out PreconditionResult result, bool isGetOrHead, bool resourceExists) where THeaders : IPreconditionHeaders
        => TryEvaluateCore(conditions,out result,isGetOrHead,resourceExists,default, PreconditionEvaluationOptions.Default);
    public static PreconditionResult Evaluate<THeaders>(in THeaders conditions, bool isGetOrHead, bool resourceExists, EntityTag current) where THeaders : IPreconditionHeaders
        => EvaluateCore(conditions,isGetOrHead,resourceExists,new RepresentationValidators(current), PreconditionEvaluationOptions.Default);
    public static HttpParseStatus TryEvaluate<THeaders>(in THeaders conditions, out PreconditionResult result, bool isGetOrHead, bool resourceExists, EntityTag current) where THeaders : IPreconditionHeaders
        => TryEvaluateCore(conditions,out result,isGetOrHead,resourceExists,new RepresentationValidators(current), PreconditionEvaluationOptions.Default);
    public static PreconditionResult Evaluate<THeaders>(in THeaders conditions, bool isGetOrHead, bool resourceExists, DateTimeOffset lastModified) where THeaders : IPreconditionHeaders
        => EvaluateCore(conditions,isGetOrHead,resourceExists,new RepresentationValidators(lastModified), PreconditionEvaluationOptions.Default);
    public static HttpParseStatus TryEvaluate<THeaders>(in THeaders conditions, out PreconditionResult result, bool isGetOrHead, bool resourceExists, DateTimeOffset lastModified) where THeaders : IPreconditionHeaders
        => TryEvaluateCore(conditions,out result,isGetOrHead,resourceExists,new RepresentationValidators(lastModified), PreconditionEvaluationOptions.Default);
    public static PreconditionResult Evaluate<THeaders>(in THeaders conditions, bool isGetOrHead, bool resourceExists, EntityTag current, DateTimeOffset lastModified) where THeaders : IPreconditionHeaders
        => EvaluateCore(conditions,isGetOrHead,resourceExists,new RepresentationValidators(current,lastModified), PreconditionEvaluationOptions.Default);
    public static HttpParseStatus TryEvaluate<THeaders>(in THeaders conditions, out PreconditionResult result, bool isGetOrHead, bool resourceExists, EntityTag current, DateTimeOffset lastModified) where THeaders : IPreconditionHeaders
        => TryEvaluateCore(conditions,out result,isGetOrHead,resourceExists,new RepresentationValidators(current,lastModified), PreconditionEvaluationOptions.Default);
    public static PreconditionResult Evaluate<THeaders>(in THeaders conditions, bool isGetOrHead, bool resourceExists, RepresentationValidators validators) where THeaders : IPreconditionHeaders
        => EvaluateCore(conditions,isGetOrHead,resourceExists,validators, PreconditionEvaluationOptions.Default);
    public static HttpParseStatus TryEvaluate<THeaders>(in THeaders conditions, out PreconditionResult result, bool isGetOrHead, bool resourceExists, RepresentationValidators validators) where THeaders : IPreconditionHeaders
        => TryEvaluateCore(conditions,out result,isGetOrHead,resourceExists,validators, PreconditionEvaluationOptions.Default);
    public static PreconditionResult Evaluate<THeaders>(in THeaders conditions, bool isGetOrHead, bool resourceExists, RepresentationValidators validators, PreconditionEvaluationOptions options) where THeaders : IPreconditionHeaders
        => EvaluateCore(conditions,isGetOrHead,resourceExists,validators,options);
    public static HttpParseStatus TryEvaluate<THeaders>(in THeaders conditions, out PreconditionResult result, bool isGetOrHead, bool resourceExists, RepresentationValidators validators, PreconditionEvaluationOptions options) where THeaders : IPreconditionHeaders
        => TryEvaluateCore(conditions,out result,isGetOrHead,resourceExists,validators,options);
    private static PreconditionResult EvaluateCore<THeaders>(in THeaders conditions, bool isGetOrHead, bool resourceExists, RepresentationValidators validators, PreconditionEvaluationOptions options) where THeaders : IPreconditionHeaders {
        if(TryEvaluateCore(conditions,out var result,isGetOrHead,resourceExists,validators,options)==HttpParseStatus.LimitExceeded)
            throw new ArgumentException("HTTP input exceeds configured limits.",nameof(conditions));
        return result;
    }
    private static HttpParseStatus TryEvaluateCore<THeaders>(in THeaders conditions, out PreconditionResult result, bool isGetOrHead, bool resourceExists, RepresentationValidators validators, PreconditionEvaluationOptions options) where THeaders : IPreconditionHeaders {
        ArgumentNullException.ThrowIfNull(options);
        var limits=options.Limits;
        var current=validators.EntityTag;
        var lastModified=validators.LastModified;
        result = PreconditionResult.Continue;
        if(!ReferenceEquals(limits,HttpInputLimits.Unlimited)) {
            long characters = 0, items = 0;
            for(int h = 0; h < 4; h++) {
                var header = (PreconditionHeader)h;
                int count = conditions.GetCount(header);
                for(int i = 0; i < count; i++) {
                    var value = conditions.GetValue(header, i).AsSpan();
                    characters += value.Length;
                    if(!limits.Allows(characters, items)) return HttpParseStatus.LimitExceeded;
                    items += h < 2 ? EntityTag.CountConditions(value,limits.MaxItems) : 1;
                    if(!limits.Allows(characters, items)) return HttpParseStatus.LimitExceeded;
                }
            }
        }
        long? modified = resourceExists ? lastModified?.ToUnixTimeSeconds() : null;
        if(conditions.GetCount(PreconditionHeader.IfMatch) > 0) {
            if(!Matches(conditions, PreconditionHeader.IfMatch, resourceExists, current, true)) { result = PreconditionResult.PreconditionFailed; return HttpParseStatus.Success; }
        } else if(modified is { } m && TryDate(conditions, PreconditionHeader.IfUnmodifiedSince, options.TimeProvider, out long unmodified) && m > unmodified) {
            result = PreconditionResult.PreconditionFailed; return HttpParseStatus.Success;
        }
        if(conditions.GetCount(PreconditionHeader.IfNoneMatch) > 0) {
            if(Matches(conditions, PreconditionHeader.IfNoneMatch, resourceExists, current, false))
                result = isGetOrHead ? PreconditionResult.NotModified : PreconditionResult.PreconditionFailed;
        } else if(isGetOrHead && modified is { } m && TryDate(conditions, PreconditionHeader.IfModifiedSince, options.TimeProvider, out long since) && m <= since)
            result = PreconditionResult.NotModified;
        return HttpParseStatus.Success;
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
    private static bool TryDate<T>(in T conditions, PreconditionHeader header, TimeProvider clock, out long seconds) where T : IPreconditionHeaders {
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
