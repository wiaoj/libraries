using System.Globalization;

namespace Wiaoj.Http.Tests.Unit;

public sealed class TypedPreconditionTests {
    [Fact]
    public void Tag_conditions_distinguish_wildcard_and_copy_ordered_tags_without_deduplication() {
        EntityTag[] tags = [EntityTag.Strong("*"), EntityTag.Weak("a,b"), EntityTag.Strong(""), EntityTag.Strong("*")];
        var condition = EntityTagCondition.Of(tags);
        tags[0] = default;
        Assert.Equal("\"*\", W/\"a,b\", \"\", \"*\"", condition.ToString());
        Assert.False(condition.IsAny); Assert.Equal(4, condition.Count);
        Assert.Equal(condition.ToArray(), EntityTag.ParseList(condition.ToString()).ToArray());
        Assert.Equal(4, ((System.Collections.IEnumerable)condition).Cast<object>().Count());
        Assert.Equal("*", EntityTagCondition.Any.ToString()); Assert.True(EntityTagCondition.Any.IsAny); Assert.Empty(EntityTagCondition.Any);
        Assert.False(EntityTag.IsAny(EntityTagCondition.Of(EntityTag.Strong("*")).ToString()));
    }
    [Fact]
    public void Invalid_conditions_and_output_limits_fail_during_construction() {
        Assert.Throws<ArgumentException>(() => EntityTagCondition.Of());
        Assert.Throws<ArgumentException>(() => EntityTagCondition.Of(default(EntityTag)));
        Assert.Throws<ArgumentException>(() => EntityTagCondition.Of(EntityTag.Strong("ok"), default));
        Assert.Throws<ArgumentNullException>(() => EntityTagCondition.Of(null!, EntityTag.Strong("a")));
        Assert.Equal("\"a\"", EntityTagCondition.Of(new HttpInputLimits(3, 1), EntityTag.Strong("a")).ToString());
        Assert.Throws<ArgumentException>(() => EntityTagCondition.Of(new HttpInputLimits(2, 1), EntityTag.Strong("a")));
        Assert.Throws<ArgumentException>(() => EntityTagCondition.Of(new HttpInputLimits(3, 0), EntityTag.Strong("a")));
        Assert.Throws<ArgumentException>(() => EntityTag.Strong("a\r\nX: value"));
        Assert.False(EntityTag.TryParse("w/\"a\"", out _));
    }
    [Fact]
    public void Constructed_conditions_have_expected_strong_weak_and_existence_semantics() {
        var conditions = new[] { EntityTagCondition.Any, EntityTagCondition.Of(EntityTag.Strong("v1")), EntityTagCondition.Of(EntityTag.Weak("v1")), EntityTagCondition.Of(EntityTag.Strong("other")), EntityTagCondition.Of(EntityTag.Strong("v1,x"), EntityTag.Strong("v1")) };
        foreach(bool read in new[] { false, true })
        foreach(bool exists in new[] { false, true })
        foreach(var current in new[] { EntityTag.Strong("v1"), EntityTag.Weak("v1"), default(EntityTag) })
        foreach(var condition in conditions) {
            bool weakMatch = exists && (condition.IsAny || condition.Any(t => t.WeaklyMatches(current)));
            bool strongMatch = exists && (condition.IsAny || condition.Any(t => t.StronglyMatches(current)));
            var none = HttpPreconditions.Empty.WithIfNoneMatch(condition);
            var match = HttpPreconditions.Empty.WithIfMatch(condition);
            Assert.Equal(weakMatch ? read ? HttpPreconditionOutcome.NotModified : HttpPreconditionOutcome.PreconditionFailed : HttpPreconditionOutcome.Continue,
                TestEvaluation.Evaluate(none, new PreconditionFacts((read ? PreconditionMethod.GetOrHead : PreconditionMethod.Other), exists, new RepresentationValidators(current)), HttpPreconditionOptions.Default));
            Assert.Equal(strongMatch ? HttpPreconditionOutcome.Continue : HttpPreconditionOutcome.PreconditionFailed,
                TestEvaluation.Evaluate(match, new PreconditionFacts((read ? PreconditionMethod.GetOrHead : PreconditionMethod.Other), exists, new RepresentationValidators(current)), HttpPreconditionOptions.Default));
            Assert.Equal(TestEvaluation.Evaluate(match.ToRaw(), new PreconditionFacts((read ? PreconditionMethod.GetOrHead : PreconditionMethod.Other), exists, new RepresentationValidators(current)), HttpPreconditionOptions.Default), TestEvaluation.Evaluate(match, new PreconditionFacts((read ? PreconditionMethod.GetOrHead : PreconditionMethod.Other), exists, new RepresentationValidators(current)), HttpPreconditionOptions.Default));
            Assert.Equal(TestEvaluation.Evaluate(none.ToRaw(), new PreconditionFacts((read ? PreconditionMethod.GetOrHead : PreconditionMethod.Other), exists, new RepresentationValidators(current)), HttpPreconditionOptions.Default), TestEvaluation.Evaluate(none, new PreconditionFacts((read ? PreconditionMethod.GetOrHead : PreconditionMethod.Other), exists, new RepresentationValidators(current)), HttpPreconditionOptions.Default));
        }
    }
    [Fact]
    public void Dates_are_utc_second_precision_and_typed_and_raw_precedence_agree() {
        var lastModified = new DateTimeOffset(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);
        var offset = lastModified.ToOffset(TimeSpan.FromHours(5.5)).AddTicks(9999999);
        var value = HttpPreconditions.Empty.WithIfModifiedSince(offset).WithIfUnmodifiedSince(offset)
            .WithIfMatch(EntityTagCondition.Of(EntityTag.Strong("v1"))).WithIfNoneMatch(EntityTagCondition.Of(EntityTag.Weak("other")));
        Assert.Equal("Wed, 02 Dec 2026 12:00:00 GMT", value.ToRaw().IfModifiedSince);
        Assert.Equal(value.ToRaw().IfModifiedSince, value.ToRaw().IfUnmodifiedSince);
        Assert.Equal(HttpPreconditionOutcome.Continue, TestEvaluation.Evaluate(value, new PreconditionFacts(PreconditionMethod.GetOrHead, true, new RepresentationValidators(EntityTag.Strong("v1"), lastModified)), HttpPreconditionOptions.Default)); // If-None-Match overrides IMS.
        var stale = value.WithIfUnmodifiedSince(lastModified.AddDays(-1));
        Assert.Equal(HttpPreconditionOutcome.Continue, TestEvaluation.Evaluate(stale, new PreconditionFacts(PreconditionMethod.GetOrHead, true, new RepresentationValidators(EntityTag.Strong("v1"), lastModified)), HttpPreconditionOptions.Default)); // If-Match overrides IUS.
        var mismatch = value.WithIfMatch(EntityTagCondition.Of(EntityTag.Strong("other")));
        Assert.Equal(HttpPreconditionOutcome.PreconditionFailed, TestEvaluation.Evaluate(mismatch, new PreconditionFacts(PreconditionMethod.GetOrHead, true, new RepresentationValidators(EntityTag.Strong("v1"), lastModified)), HttpPreconditionOptions.Default));
        foreach(var v in new[] { value, stale, mismatch, value.WithoutIfMatch(), value.WithoutIfNoneMatch(), value.WithoutIfMatch().WithoutIfNoneMatch() })
        foreach(bool read in new[] { false, true })
        foreach(bool exists in new[] { false, true })
            Assert.Equal(TestEvaluation.Evaluate(v.ToRaw(), new PreconditionFacts((read ? PreconditionMethod.GetOrHead : PreconditionMethod.Other), exists, new RepresentationValidators(EntityTag.Strong("v1"), lastModified)), HttpPreconditionOptions.Default), TestEvaluation.Evaluate(v, new PreconditionFacts((read ? PreconditionMethod.GetOrHead : PreconditionMethod.Other), exists, new RepresentationValidators(EntityTag.Strong("v1"), lastModified)), HttpPreconditionOptions.Default));
    }
    [Fact]
    public void Absent_and_raw_present_empty_are_distinct_and_fluent_values_are_immutable() {
        var empty = HttpPreconditions.Empty;
        var created = empty.WithIfMatch(EntityTagCondition.Any).WithIfNoneMatch(EntityTagCondition.Any)
            .WithIfModifiedSince(DateTimeOffset.MinValue).WithIfUnmodifiedSince(DateTimeOffset.MaxValue);
        Assert.Equal(0, empty.GetCount(PreconditionHeader.IfMatch));
        Assert.Equal(1, created.GetCount(PreconditionHeader.IfMatch));
        Assert.Equal("Mon, 01 Jan 0001 00:00:00 GMT", created.ToRaw().IfModifiedSince);
        Assert.Equal("Fri, 31 Dec 9999 23:59:59 GMT", created.ToRaw().IfUnmodifiedSince);
        var removed = created.WithoutIfMatch().WithoutIfNoneMatch().WithoutIfModifiedSince().WithoutIfUnmodifiedSince();
        Assert.Equal(default, removed.ToRaw());
        Assert.Equal(1, new RequestPreconditions { IfMatch = "" }.GetCount(PreconditionHeader.IfMatch));
        Assert.Throws<ArgumentNullException>(() => empty.WithIfMatch(null!)); Assert.Throws<ArgumentNullException>(() => empty.WithIfNoneMatch(null!));
        Assert.Throws<ArgumentOutOfRangeException>(() => empty.GetValue(PreconditionHeader.IfMatch, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => created.GetValue(PreconditionHeader.IfMatch, 1));
    }
    [Fact]
    public void Dates_ignore_current_culture_and_serialize_pre_epoch_fractional_seconds_correctly() {
        var old = CultureInfo.CurrentCulture;
        try {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("ar-SA");
            var date = DateTimeOffset.UnixEpoch.AddTicks(-1);
            var set = HttpPreconditions.Empty.WithIfModifiedSince(date);
            Assert.Equal("Wed, 31 Dec 1969 23:59:59 GMT", set.ToRaw().IfModifiedSince);
            Assert.Equal(HttpPreconditionOutcome.NotModified, TestEvaluation.Evaluate(set, new PreconditionFacts(PreconditionMethod.GetOrHead, true, new RepresentationValidators(date)), HttpPreconditionOptions.Default));
        } finally { CultureInfo.CurrentCulture = old; }
    }
    [Fact]
    public void Aggregate_limits_apply_to_typed_fields_before_an_early_evaluation_result() {
        var set = HttpPreconditions.Empty.WithIfMatch(EntityTagCondition.Of(EntityTag.Strong("other")))
            .WithIfNoneMatch(EntityTagCondition.Of(EntityTag.Strong("a,b"), EntityTag.Weak("x")))
            .WithIfModifiedSince(DateTimeOffset.UnixEpoch);
        var raw = set.ToRaw();
        int length = raw.IfMatch!.Length + raw.IfNoneMatch!.Length + raw.IfModifiedSince!.Length;
        Assert.Equal(HttpReadStatus.Success, PreconditionEvaluator.TryEvaluate(set, new PreconditionFacts(PreconditionMethod.GetOrHead, true, default(RepresentationValidators)), new HttpPreconditionOptions { Limits = new(length, 4) }, out var result));
        Assert.Equal(HttpPreconditionOutcome.PreconditionFailed, result);
        foreach(var limits in new[] { new HttpInputLimits(length - 1, 4), new HttpInputLimits(length, 3) }) {
            Assert.Equal(HttpReadStatus.LimitExceeded, PreconditionEvaluator.TryEvaluate(set, new PreconditionFacts(PreconditionMethod.GetOrHead, true, default(RepresentationValidators)), new HttpPreconditionOptions { Limits = limits }, out _));
        }
    }
    [Fact]
    public async Task Immutable_values_can_be_formatted_and_evaluated_concurrently() {
        var condition = EntityTagCondition.Of(EntityTag.Strong("a,b"), EntityTag.Weak("v1"));
        var set = HttpPreconditions.Empty.WithIfNoneMatch(condition);
        var language = AcceptLanguage.Create(new AcceptLanguagePreference(LanguageTag.Parse("tr-TR")), AcceptLanguagePreference.Wildcard(HttpQuality.Zero));
        var links = LinkHeader.Create(HttpLink.Create("/items?p=2", "next"));
        await Task.WhenAll(Enumerable.Range(0, 16).Select(_ => Task.Run(() => {
            Span<char> buffer = stackalloc char[128];
            for(int i = 0; i < 100; i++) {
                Assert.True(language.TryFormat(buffer, out int written)); Assert.Equal("tr-TR, *;q=0", new string(buffer[..written]));
                Assert.True(links.TryFormat(buffer, out written)); Assert.Equal("</items?p=2>; rel=\"next\"", new string(buffer[..written]));
                Assert.Equal(HttpPreconditionOutcome.NotModified, TestEvaluation.Evaluate(set, new PreconditionFacts(PreconditionMethod.GetOrHead, true, new RepresentationValidators(EntityTag.Strong("v1"))), HttpPreconditionOptions.Default));
            }
        }, TestContext.Current.CancellationToken)));
    }
}
