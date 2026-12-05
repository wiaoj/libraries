using Wiaoj.Results;

namespace Wiaoj.Incubation.ResultErrorUnion;

internal static class NegativeCases {
    // Missing LegacyError must be rejected by the compiler (warnings are errors).
    internal static string Incomplete(BuiltInError error) => error switch {
        NotFound => "not-found",
        Validation => "validation",
        null => "uninitialized",
    };

    // Migration must choose an explicit typed factory or the named compatibility case.
    internal static BuiltInError RawErrorIsNotACase(Error error) => error;
}
