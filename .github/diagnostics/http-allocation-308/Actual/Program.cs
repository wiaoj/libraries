using System.Runtime.InteropServices;
using Wiaoj.Http;

if(args.Length != 1 || args[0] is not ("limit" or "scan")) {
    return 2;
}

const int Iterations = 1000;
long delta;
if(args[0] == "limit") {
    RequestPreconditions input = new() { IfNoneMatch = "\"v1\",\"second\"" };
    EntityTag tag = EntityTag.Strong("v1");
    PreconditionEvaluationOptions options = new() { Limits = new HttpInputLimits(3, 1) };
    var status = PreconditionEvaluator.TryEvaluate(input,
        new PreconditionFacts(PreconditionMethod.GetOrHead, true, new RepresentationValidators(tag)), options, out _);
    if(status != HttpParseStatus.LimitExceeded) {
        return 3;
    }

    for(int i = 0; i < Iterations; i++)
        _ = PreconditionEvaluator.TryEvaluate(input, new PreconditionFacts(PreconditionMethod.GetOrHead, true, new RepresentationValidators(tag)), options, out _);
    long before = GC.GetAllocatedBytesForCurrentThread();
    for(int i = 0; i < Iterations; i++)
        _ = PreconditionEvaluator.TryEvaluate(input, new PreconditionFacts(PreconditionMethod.GetOrHead, true, new RepresentationValidators(tag)), options, out _);
    delta = GC.GetAllocatedBytesForCurrentThread() - before;
} else {
    EntityTag tag = EntityTag.Strong("v1");
    RequestPreconditions input = new() { IfMatch = "\"other\", \"v1\"", IfNoneMatch = "W/\"v1\"" };
    if(Evaluate(input, new PreconditionFacts(PreconditionMethod.GetOrHead, true, new RepresentationValidators(tag))) != PreconditionResult.NotModified) {
        return 3;
    }

    for(int i = 0; i < Iterations; i++)
        _ = Evaluate(input, new PreconditionFacts(PreconditionMethod.GetOrHead, true, new RepresentationValidators(tag)));
    long before = GC.GetAllocatedBytesForCurrentThread();
    for(int i = 0; i < Iterations; i++)
        _ = Evaluate(input, new PreconditionFacts(PreconditionMethod.GetOrHead, true, new RepresentationValidators(tag)));
    delta = GC.GetAllocatedBytesForCurrentThread() - before;
}

Console.WriteLine($"{args[0]}|{RuntimeInformation.FrameworkDescription}|{delta}");
return 0;

static PreconditionResult Evaluate(in RequestPreconditions input, in PreconditionFacts facts) {
    PreconditionEvaluator.TryEvaluate(input, facts, PreconditionEvaluationOptions.Default, out PreconditionResult result);
    return result;
}
