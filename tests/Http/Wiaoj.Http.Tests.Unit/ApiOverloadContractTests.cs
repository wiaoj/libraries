using System.Reflection;

namespace Wiaoj.Http.Tests.Unit;

public sealed class ApiOverloadContractTests {
    [Fact]
    public void Core_has_no_optional_parameters_other_than_cancellation_tokens() {
        AssertNoOptionalParameters(typeof(EntityTag).Assembly);
    }
    [Fact]
    public void Query_overloads_preserve_policy_and_reject_null_configuration() {
        KeyValuePair<string,string?>[] pairs=[new("Z","2"),new("Z","1"),new("a","ü")];
        var limits=new HttpInputLimits(100,3);
        var options=QueryCanonicalOptions.CaseInsensitiveSorted;
        Assert.Equal(QueryCanonical.Build(pairs,QueryCanonicalOptions.Default,HttpInputLimits.Unlimited),QueryCanonical.Build(pairs));
        Assert.Equal(QueryCanonical.Build(pairs,QueryCanonicalOptions.Default,limits),QueryCanonical.Build(pairs,limits));
        Assert.Equal(QueryCanonical.Build(pairs,options,HttpInputLimits.Unlimited),QueryCanonical.Build(pairs,options));
        Assert.Equal(HttpParseStatus.Success,QueryCanonical.TryBuild(pairs,out var plain));
        Assert.Equal(QueryCanonical.Build(pairs),plain);
        Assert.Equal(HttpParseStatus.Success,QueryCanonical.TryBuild(pairs,out var bounded,limits));
        Assert.Equal(plain,bounded);
        Assert.Equal(HttpParseStatus.Success,QueryCanonical.TryBuild(pairs,out var canonical,options));
        Assert.Equal("a=%C3%BC&z=1&z=2",canonical);
        Assert.Throws<ArgumentNullException>(()=>QueryCanonical.Build(pairs,(QueryCanonicalOptions)null!));
        Assert.Throws<ArgumentNullException>(()=>QueryCanonical.Build(pairs,(HttpInputLimits)null!));
        Assert.Throws<ArgumentNullException>(()=>new PreconditionEvaluationOptions { Limits=null! });
        Assert.Throws<ArgumentNullException>(()=>new PreconditionEvaluationOptions { TimeProvider=null! });
    }
    [Fact]
    public void Header_parser_overloads_have_identical_explicit_defaults() {
        const string language="tr,en;q=.5";
        var limits=new HttpInputLimits(100,3);
        var expected=AcceptLanguageHeader.Parse(language).ToArray();
        Assert.Equal(expected,AcceptLanguageHeader.Parse(language.AsSpan()).ToArray());
        Assert.Equal(expected,AcceptLanguageHeader.Parse(language,limits).ToArray());
        Assert.Equal(expected,AcceptLanguageHeader.Parse(language.AsSpan(),limits).ToArray());
        Assert.Equal(HttpParseStatus.Success,AcceptLanguageHeader.TryParse(language,out var ranges));
        Assert.Equal(expected,ranges.ToArray());
        const string tags="\"v1\",W/\"v2\"";
        var parsed=EntityTag.ParseList(tags).ToArray();
        Assert.Equal(parsed,EntityTag.ParseList(tags,HttpParseMode.Strict).ToArray());
        Assert.Equal(parsed,EntityTag.ParseList(tags,limits).ToArray());
        Assert.Equal(parsed,EntityTag.ParseList(tags,limits,HttpParseMode.Strict).ToArray());
        Assert.Equal(HttpParseStatus.Success,EntityTag.TryParseList(tags,out var a));Assert.Equal(parsed,a.ToArray());
        Assert.Equal(HttpParseStatus.Success,EntityTag.TryParseList(tags,out var b,HttpParseMode.Strict));Assert.Equal(parsed,b.ToArray());
        Assert.Equal(HttpParseStatus.Success,EntityTag.TryParseList(tags,out var c,limits));Assert.Equal(parsed,c.ToArray());
        Assert.Equal(HttpParseStatus.Success,EntityTag.TryParseList(tags,out var d,limits,HttpParseMode.Strict));Assert.Equal(parsed,d.ToArray());
        Assert.True(EntityTag.TryParse("\"v1\"".AsSpan(),out var strict,HttpParseMode.Strict));
        Assert.Equal(EntityTag.Strong("v1"),strict);
        Assert.Throws<ArgumentNullException>(()=>AcceptLanguageHeader.Parse(language,null!));
        Assert.Throws<ArgumentNullException>(()=>EntityTag.ParseList(tags,(HttpInputLimits)null!));
    }
    [Fact]
    public void One_raw_evaluator_accepts_header_views_and_explicit_facts() {
        Assert.Equal("TryEvaluate", Assert.Single(typeof(PreconditionEvaluator).GetMethods(
            BindingFlags.DeclaredOnly | BindingFlags.Public | BindingFlags.Static)).Name);
        var headers = new RequestPreconditions { IfNoneMatch = "*" };
        var existing = new PreconditionFacts(PreconditionMethod.GetOrHead, true, default);
        Assert.Equal(HttpParseStatus.Success, PreconditionEvaluator.TryEvaluate(headers, existing, PreconditionEvaluationOptions.Default, out var result));
        Assert.Equal(PreconditionResult.NotModified, result);
        Assert.Equal(HttpParseStatus.Success, PreconditionEvaluator.TryEvaluate(new HeaderView(headers),
            new PreconditionFacts(PreconditionMethod.Query, true, default), PreconditionEvaluationOptions.Default, out result));
        Assert.Equal(PreconditionResult.PreconditionFailed, result);
        Assert.Throws<ArgumentOutOfRangeException>("method", () => new PreconditionFacts((PreconditionMethod)99, true, default));
        Assert.Throws<ArgumentNullException>("options", () => PreconditionEvaluator.TryEvaluate(headers, existing, null!, out _));
        Assert.Throws<ArgumentNullException>("value", () => new PreconditionEvaluationOptions { Limits = null! });
    }
    private readonly struct HeaderView(RequestPreconditions conditions) : IPreconditionHeaders {
        public int GetCount(PreconditionHeader header)=>conditions.GetCount(header);
        public string? GetValue(PreconditionHeader header,int index)=>conditions.GetValue(header,index);
    }
    internal static void AssertNoOptionalParameters(Assembly assembly) {
        var offenders = assembly.GetTypes().SelectMany(type => type.GetMethods(BindingFlags.DeclaredOnly|BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Static|BindingFlags.Instance).Cast<MethodBase>()
            .Concat(type.GetConstructors(BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Static|BindingFlags.Instance)))
            .SelectMany(method => method.GetParameters().Where(p => (p.IsOptional || p.HasDefaultValue) && p.ParameterType != typeof(CancellationToken)).Select(p=>$"{method.DeclaringType!.Name}.{method.Name}: {p.Name}"));
        Assert.Empty(offenders);
    }
}
