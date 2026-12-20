namespace Wiaoj.Preconditions;

/// <summary>Classifies exceptions that best-effort cleanup or instrumentation must not swallow.</summary>
public static class ExceptionFilters {
    /// <summary>Whether the exception is a fatal runtime failure that must propagate.</summary>
    /// <param name="exception">The exception to classify.</param>
    /// <returns>
    /// <see langword="true"/> for <see cref="OutOfMemoryException"/> and <see cref="AccessViolationException"/>;
    /// otherwise <see langword="false"/>.
    /// </returns>
    public static bool IsFatal(Exception exception) =>
        exception is OutOfMemoryException or AccessViolationException;
}
