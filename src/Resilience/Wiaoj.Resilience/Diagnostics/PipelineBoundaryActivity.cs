using System.Diagnostics;

namespace Wiaoj.Resilience.Diagnostics;

// Diagnostic listeners are application code. Keep them out of operation
// outcome handling and retain ownership even if a started callback throws
// after Activity.Start has already changed the current activity.
internal readonly struct PipelineBoundaryActivity(Activity? span, Activity? previous) : IDisposable {
    public Activity? Span => span;

    public static PipelineBoundaryActivity Start(ActivitySource source, string name) {
        if(!source.HasListeners()) {
            return default;
        }

        Activity? previous = Activity.Current;
        Activity? candidate = null;
        try {
            candidate = source.CreateActivity(name, ActivityKind.Internal);
            candidate?.Start();
            return new PipelineBoundaryActivity(candidate, previous);
        }
        catch(Exception error) when(error is not (OutOfMemoryException or AccessViolationException)) {
            StopAndRestore(candidate, previous);
            return default;
        }
    }

    public void Dispose() {
        if(span is not null) {
            StopAndRestore(span, previous);
        }
    }

    internal static void StopAndRestore(Activity? candidate, Activity? previous) {
        try {
            candidate?.Dispose();
        }
        catch(Exception error) when(error is not (OutOfMemoryException or AccessViolationException)) {
            // A stopped listener can throw before the framework restores Activity.Current.
        }
        finally {
            if(!ReferenceEquals(Activity.Current, previous)) {
                try {
                    Activity.Current = previous;
                }
                catch(Exception error) when(error is not (OutOfMemoryException or AccessViolationException)) {
                    // The ambient value is assigned before CurrentChanged subscribers run.
                }
            }
        }
    }
}
