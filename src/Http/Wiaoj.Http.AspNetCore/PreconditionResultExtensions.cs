#pragma warning disable IDE0130 // Namespace does not match folder structure
namespace Wiaoj.Http;
#pragma warning restore IDE0130

/// <summary>Conveniences for the result of HandlePreconditions.</summary>
public static class PreconditionResultExtensions {
    extension(HttpResult<PreconditionDecision> result) {
        /// <summary>Whether the normal response/mutation path must stop. Default and unexpected cases throw.</summary>
        public bool IsHandled => result switch {
            HttpSuccess<PreconditionDecision> success => success.Value switch {
                PreconditionDecision.Continue => false,
                PreconditionDecision.NotModified or PreconditionDecision.PreconditionFailed => true,
                _ => throw new InvalidOperationException("Unknown precondition decision.")
            },
            HttpLimitExceeded => true,
            HttpAbsent or HttpInvalid or HttpUnsupported or HttpNotAcceptable => throw new InvalidOperationException("Unexpected precondition result."),
            null => throw new InvalidOperationException("No precondition decision has been evaluated.")
        };
    }
}
