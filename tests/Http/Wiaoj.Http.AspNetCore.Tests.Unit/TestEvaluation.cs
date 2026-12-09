namespace Wiaoj.Http.AspNetCore.Tests.Unit;

internal static class TestEvaluation {
    public static HttpPreconditionOutcome Evaluate<T>(in T headers, in PreconditionFacts facts, HttpPreconditionOptions options) where T : IPreconditionHeaders {
        var status = PreconditionEvaluator.TryEvaluate(headers, facts, options, out var result);
        if(status != HttpReadStatus.Success) throw new ArgumentException("Test evaluation exceeded configured limits.", nameof(headers));
        return result;
    }
}
