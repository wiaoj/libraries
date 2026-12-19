using System.Diagnostics;
using System.Runtime.ExceptionServices;
using Wiaoj.Resilience.Diagnostics;

namespace Wiaoj.Resilience;

/// <summary>Opt-in terminal fallback and overall deadline helpers for existing resilience pipelines.</summary>
public static class ResiliencePipelineDeadlineExtensions {
    private static readonly TimeSpan MaximumTimerDuration = TimeSpan.FromMilliseconds(uint.MaxValue - 1L);

    /// <summary>Runs the pipeline and at most one caller-selected fallback for an eligible terminal outcome.</summary>
    /// <remarks>Fallback is outside the pipeline, so its result or exception does not start retries or another fallback.</remarks>
    public static ValueTask<TResult> ExecuteWithFallbackAsync<TResult>(
        this IResiliencePipeline pipeline, string key, Func<CancellationToken, ValueTask<TResult>> operation,
        ResilienceFallback<TResult> fallback, CancellationToken cancellationToken) {
        ValidateOperation(pipeline, key, operation);
        Preca.ThrowIfNull(fallback);
        return ExecuteCore(ct => pipeline.ExecuteAsync(key, operation, ct), fallback, null, cancellationToken);
    }

    /// <summary>Runs the whole pipeline, including retries and delays, within one total time budget.</summary>
    /// <remarks>
    /// Requests cancellation and stops waiting for pending asynchronous work at the deadline. Work that ignores
    /// cancellation may continue, and synchronous work before the first asynchronous yield cannot be interrupted.
    /// </remarks>
    public static ValueTask<TResult> ExecuteWithinAsync<TResult>(
        this IResiliencePipeline pipeline, string key, Func<CancellationToken, ValueTask<TResult>> operation,
        TimeSpan totalTimeout, TimeProvider timeProvider, CancellationToken cancellationToken) {
        ValidateOperation(pipeline, key, operation);
        ValidateDeadline(totalTimeout, timeProvider);
        Deadline deadline = new(totalTimeout, TimeSpan.Zero, timeProvider);
        return ExecuteCore(ct => pipeline.ExecuteAsync(key, operation, ct), null, deadline, cancellationToken);
    }

    /// <summary>Runs a non-returning pipeline operation with one overall time budget.</summary>
    /// <remarks>Cancellation and waiting behavior is the same as for operations returning a result.</remarks>
    public static async ValueTask ExecuteWithinAsync(
        this IResiliencePipeline pipeline, string key, Func<CancellationToken, ValueTask> operation,
        TimeSpan totalTimeout, TimeProvider timeProvider, CancellationToken cancellationToken) {
        ValidateOperation(pipeline, key, operation);
        ValidateDeadline(totalTimeout, timeProvider);
        Deadline deadline = new(totalTimeout, TimeSpan.Zero, timeProvider);
        await ExecuteCore(async ct => {
            await pipeline.ExecuteAsync(key, operation, ct).ConfigureAwait(false);
            return true;
        }, null, deadline, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Runs the pipeline with one deadline that reserves part of its time for an eligible fallback.</summary>
    /// <remarks>
    /// The primary pipeline may spend at most totalTimeout minus fallbackReserve. Fallback may use the remaining
    /// time only, and is never run after caller cancellation. A delegate that ignores cancellation can outlive
    /// the deadline; only select timeout fallback when overlapping work is safe for that operation.
    /// </remarks>
    public static ValueTask<TResult> ExecuteWithinAsync<TResult>(
        this IResiliencePipeline pipeline, string key, Func<CancellationToken, ValueTask<TResult>> operation,
        TimeSpan totalTimeout, TimeSpan fallbackReserve, ResilienceFallback<TResult> fallback,
        TimeProvider timeProvider, CancellationToken cancellationToken) {
        ValidateOperation(pipeline, key, operation);
        Preca.ThrowIfNull(fallback);
        ValidateDeadline(totalTimeout, timeProvider);
        Preca.ThrowIfNegativeOrZero(fallbackReserve);
        Preca.ThrowIfGreaterThanOrEqualTo(fallbackReserve.Ticks, totalTimeout.Ticks, nameof(fallbackReserve));
        Deadline deadline = new(totalTimeout, fallbackReserve, timeProvider);
        return ExecuteCore(ct => pipeline.ExecuteAsync(key, operation, ct), fallback, deadline, cancellationToken);
    }

    private static void ValidateOperation(
        IResiliencePipeline pipeline, string key, Delegate operation) {
        Preca.ThrowIfNull(pipeline);
        Preca.ThrowIfNullOrWhiteSpace(key);
        Preca.ThrowIfNull(operation);
    }

    private static void ValidateDeadline(TimeSpan totalTimeout, TimeProvider timeProvider) {
        Preca.ThrowIfNegativeOrZero(totalTimeout);
        Preca.ThrowIfGreaterThan(totalTimeout.Ticks, MaximumTimerDuration.Ticks, nameof(totalTimeout));
        Preca.ThrowIfNull(timeProvider);
    }

    private static async ValueTask<TResult> ExecuteCore<TResult>(
        Func<CancellationToken, ValueTask<TResult>> primary, ResilienceFallback<TResult>? fallback,
        Deadline? deadline, CancellationToken cancellationToken) {
        cancellationToken.ThrowIfCancellationRequested();
        using PipelineBoundaryActivity trace = ResilienceTracing.StartPipelineBoundary();
        Activity? activity = trace.Span;
        TResult result = default!;
        Exception? failure = null;
        try {
            result = await RunStage(primary, deadline, primaryStage: true, activity, fallbackFromException: false, cancellationToken).ConfigureAwait(false);
        } catch(Exception error) when(error is not (OutOfMemoryException or AccessViolationException)) {
            failure = error;
        }
        cancellationToken.ThrowIfCancellationRequested();

        if(deadline is { } time && time.Remaining(primaryStage: false) <= TimeSpan.Zero) {
            throw CreateTimeout(primaryStage: false, TimeSpan.Zero, activity);
        }

        Func<CancellationToken, ValueTask<TResult>>? alternative;
        try {
            cancellationToken.ThrowIfCancellationRequested();
            alternative = failure is { } exception ? fallback?.Select(exception) : fallback?.Select(result);
        } catch(Exception error) when(error is not (OutOfMemoryException or AccessViolationException)) {
            cancellationToken.ThrowIfCancellationRequested();
            if(deadline is { } afterSelectionError && afterSelectionError.Remaining(primaryStage: false) <= TimeSpan.Zero) {
                throw CreateTimeout(primaryStage: false, TimeSpan.Zero, activity);
            }
            throw;
        }
        if(alternative is not null) {
            return await RunStage(alternative, deadline, primaryStage: false, activity, fallbackFromException: failure is not null, cancellationToken).ConfigureAwait(false);
        }
        cancellationToken.ThrowIfCancellationRequested();
        if(deadline is { } afterSelection && afterSelection.Remaining(primaryStage: false) <= TimeSpan.Zero) {
            throw CreateTimeout(primaryStage: false, TimeSpan.Zero, activity);
        }
        if(failure is not null) {
            ExceptionDispatchInfo.Throw(failure);
        }
        return result;
    }

    private static async ValueTask<TResult> RunStage<TResult>(
        Func<CancellationToken, ValueTask<TResult>> operation, Deadline? deadline, bool primaryStage,
        Activity? activity, bool fallbackFromException, CancellationToken cancellationToken) {
        cancellationToken.ThrowIfCancellationRequested();
        if(deadline is not { } time) {
            try {
                if(!primaryStage) {
                    ResilienceTracing.RecordFallbackStarted(activity, fallbackFromException);
                }
                TResult undelimitedResult = await operation(cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                return undelimitedResult;
            } catch(Exception error) when(cancellationToken.IsCancellationRequested && error is not (OutOfMemoryException or AccessViolationException)) {
                cancellationToken.ThrowIfCancellationRequested();
                throw;
            }
        }

        TimeSpan remaining = time.Remaining(primaryStage);
        if(remaining <= TimeSpan.Zero) {
            throw CreateTimeout(primaryStage, time.FallbackReserve, activity);
        }

        using CancellationTokenSource stageTimer = new(remaining, time.Clock);
        CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, stageTimer.Token);
        Task<TResult>? pending = null;
        TResult result;
        try {
            linked.Token.ThrowIfCancellationRequested();
            if(!primaryStage) {
                ResilienceTracing.RecordFallbackStarted(activity, fallbackFromException);
            }
            ValueTask<TResult> work = operation(linked.Token);
            if(work.IsCompletedSuccessfully) {
                result = work.Result;
            } else {
                pending = work.AsTask();
                result = await pending.WaitAsync(linked.Token).ConfigureAwait(false);
            }
        } catch(Exception error) when(error is not (OutOfMemoryException or AccessViolationException)) {
            // A blocking delegate can cross the cutoff and throw a non-cancellation exception
            // before the timer callback has had a chance to run.
            if(cancellationToken.IsCancellationRequested) {
                cancellationToken.ThrowIfCancellationRequested();
            }
            if(stageTimer.IsCancellationRequested || time.Remaining(primaryStage) <= TimeSpan.Zero) {
                throw CreateTimeout(primaryStage, time.FallbackReserve, activity);
            }
            throw;
        } finally {
            ReleaseLinkedToken(linked, pending);
        }

        cancellationToken.ThrowIfCancellationRequested();
        if(stageTimer.IsCancellationRequested || time.Remaining(primaryStage) <= TimeSpan.Zero) {
            throw CreateTimeout(primaryStage, time.FallbackReserve, activity);
        }
        return result;
    }

    private static TimeoutException CreateTimeout(bool primaryStage, TimeSpan reserve, Activity? activity) {
        bool primaryCutoff = primaryStage && reserve > TimeSpan.Zero;
        ResilienceTracing.MarkPipelineDeadline(activity, primaryCutoff);
        return new TimeoutException(primaryCutoff
            ? "The primary resilience time budget expired."
            : "The total resilience deadline expired.");
    }

    private static void ReleaseLinkedToken(CancellationTokenSource linked, Task? pending) {
        if(pending is not null && !pending.IsCompleted) {
            // The stage timer can stop, but detached work may still use the cancelled token.
            _ = pending.ContinueWith(static (finished, owner) => {
                _ = finished.Exception;
                if(owner is CancellationTokenSource source) {
                    source.Dispose();
                }
            }, linked, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        } else {
            _ = pending?.Exception;
            linked.Dispose();
        }
    }

    private readonly record struct Deadline {
        private readonly long _started;
        private readonly TimeSpan _totalTimeout;
        public TimeSpan FallbackReserve { get; }
        public TimeProvider Clock { get; }

        public Deadline(TimeSpan totalTimeout, TimeSpan fallbackReserve, TimeProvider clock) {
            this._totalTimeout = totalTimeout;
            this.FallbackReserve = fallbackReserve;
            this.Clock = clock;
            this._started = clock.GetTimestamp();
        }

        public TimeSpan Remaining(bool primaryStage) {
            TimeSpan allowance = primaryStage ? this._totalTimeout - this.FallbackReserve : this._totalTimeout;
            return allowance - this.Clock.GetElapsedTime(this._started);
        }
    }
}
