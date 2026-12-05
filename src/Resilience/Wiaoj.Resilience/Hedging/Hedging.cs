namespace Wiaoj.Resilience;

/// <summary>Runs an explicitly replay-safe operation against at most two distinct, caller-selected endpoints.</summary>
public static class Hedging {
    /// <summary>Starts the primary and, if still eligible, one delayed and budgeted secondary.</summary>
    /// <typeparam name="TResult">The materialized result. Do not return a stream or other attempt-owned resource.</typeparam>
    /// <param name="replaySafety">The caller's explicit confirmation that concurrent replay is safe.</param>
    /// <param name="primary">The normal endpoint.</param>
    /// <param name="secondary">An independently owned alternate endpoint with a distinct key.</param>
    /// <param name="options">The single monotonic deadline, delay, and extra-attempt budget.</param>
    /// <param name="classify">A fast, side-effect-free classifier of returned results, including quota rejection.</param>
    /// <param name="cancellationToken">Cancels the caller's selection and requests cancellation of started work.</param>
    /// <returns>A result and a separate signal that all started callbacks have stopped.</returns>
    /// <remarks>
    /// The first acceptable outcome observed wins; simultaneously observed acceptable outcomes prefer the
    /// primary and a confirmed quota rejection takes precedence. A later loser cannot change a published result.
    /// If no attempt returns an acceptable outcome, the primary result or exception is retained.
    /// Callbacks are expected to yield promptly, to finish their own resources before returning, and to honor
    /// cancellation where possible. A selection does not imply that an uncooperative attempt has stopped.
    /// </remarks>
    public static HedgeExecution<TResult> Start<TResult>(
        HedgeReplaySafety replaySafety,
        HedgeEndpoint<TResult> primary,
        HedgeEndpoint<TResult> secondary,
        HedgeOptions options,
        Func<TResult, HedgeOutcome> classify,
        CancellationToken cancellationToken) {
        Preca.ThrowIfNull(primary);
        Preca.ThrowIfNull(secondary);
        Preca.ThrowIfNull(options);
        Preca.ThrowIfNull(classify);
        Preca.ThrowIf<HedgeReplaySafety, ArgumentOutOfRangeException>(
            condition: replaySafety != HedgeReplaySafety.ReplaySafe, state: replaySafety,
            exceptionFactory: static value => new ArgumentOutOfRangeException(
                nameof(replaySafety), value, "Hedging requires explicit replay safety."));
        Preca.ThrowIf<string, ArgumentException>(
            condition: StringComparer.Ordinal.Equals(primary.EndpointKey, secondary.EndpointKey),
            state: secondary.EndpointKey,
            exceptionFactory: static _ => new ArgumentException("A distinct secondary endpoint is required.", nameof(secondary)));

        Runner<TResult> runner = new(primary, secondary, options, classify, cancellationToken);
        return runner.Start();
    }

    private sealed class Runner<TResult>(
        HedgeEndpoint<TResult> primary,
        HedgeEndpoint<TResult> secondary,
        HedgeOptions options,
        Func<TResult, HedgeOutcome> classify,
        CancellationToken callerToken) {

        private readonly CancellationTokenSource _work = new();
        private readonly CancellationTokenSource _timers = new();
        private readonly TaskCompletionSource<TResult> _result = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _drained = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private Task<Attempt>? _primary;
        private Task<Attempt>? _secondary;
        private Task<bool>? _admission;
        private Task? _deadlineTimer;
        private Task? _delayTimer;

        public HedgeExecution<TResult> Start() {
            _ = this.CoordinateAsync();
            return new(this._result.Task, this._drained.Task);
        }

        private async Task CoordinateAsync() {
            try {
                TResult result = await this.SelectAsync().ConfigureAwait(false);
                this._result.TrySetResult(result);
            }
            catch(OperationCanceledException) when(callerToken.IsCancellationRequested) {
                this._result.TrySetCanceled(callerToken);
            }
            catch(Exception error) {
                this._result.TrySetException(error);
            }
            finally {
                // Request cancellation without running a caller's cancellation callbacks inline.
                Task cancel = this._work.CancelAsync();
                this._timers.Cancel();
                // The result is already settled; this phase observes all callbacks without
                // making the caller relinquish a losing attempt's resources prematurely.
                await ObserveAsync(cancel).ConfigureAwait(false);
                await ObserveAsync(this._primary).ConfigureAwait(false);
                await ObserveAsync(this._secondary).ConfigureAwait(false);
                await ObserveAsync(this._admission).ConfigureAwait(false);
                await ObserveAsync(this._deadlineTimer).ConfigureAwait(false);
                await ObserveAsync(this._delayTimer).ConfigureAwait(false);
                this._work.Dispose();
                this._timers.Dispose();
                this._drained.TrySetResult();
            }
        }

        private async Task<TResult> SelectAsync() {
            callerToken.ThrowIfCancellationRequested();
            long started = options.TimeProvider.GetTimestamp();
            Task deadline = this.WaitUntilAsync(started, options.TotalTimeout);
            Task delay = this.WaitUntilAsync(started, options.HedgeDelay);
            this._deadlineTimer = deadline;
            this._delayTimer = delay;
            TaskCompletionSource callerStopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
            using CancellationTokenRegistration registration = callerToken.UnsafeRegister(static state => {
                if(state is TaskCompletionSource completion)
                    completion.TrySetResult();
            }, callerStopped);

            this.ThrowIfStopped(started, deadline);
            Task<Attempt> primaryTask = this.InvokeAsync(primary);
            this._primary = primaryTask;

            Attempt? primaryOutcome = null;
            Attempt? secondaryOutcome = null;
            HedgeOutcome primaryDisposition = HedgeOutcome.Reject;
            HedgeOutcome secondaryDisposition = HedgeOutcome.Reject;
            bool admissionResolved = false;
            bool allowed = false;

            while(true) {
                this.ThrowIfStopped(started, deadline);
                if(primaryOutcome is null && primaryTask.IsCompleted) {
                    primaryOutcome = await primaryTask.ConfigureAwait(false);
                    primaryDisposition = this.Classify(primaryOutcome);
                }

                if(secondaryOutcome is null && this._secondary is { IsCompleted: true } secondaryTask) {
                    secondaryOutcome = await secondaryTask.ConfigureAwait(false);
                    secondaryDisposition = this.Classify(secondaryOutcome);
                }
                this.ThrowIfStopped(started, deadline);

                if(primaryDisposition == HedgeOutcome.QuotaRejected && primaryOutcome is Attempt.Returned primaryQuota)
                    return primaryQuota.Value;
                if(secondaryDisposition == HedgeOutcome.QuotaRejected && secondaryOutcome is Attempt.Returned secondaryQuota)
                    return secondaryQuota.Value;
                if(primaryDisposition == HedgeOutcome.Accept && primaryOutcome is Attempt.Returned primaryWinner)
                    return primaryWinner.Value;
                if(secondaryDisposition == HedgeOutcome.Accept && secondaryOutcome is Attempt.Returned secondaryWinner)
                    return secondaryWinner.Value;

                if(primaryOutcome is not null && (secondaryOutcome is not null || (admissionResolved && !allowed)))
                    return await CompletePrimaryAsync(primaryOutcome).ConfigureAwait(false);

                if(this._admission is null && delay.IsCompleted) {
                    await delay.ConfigureAwait(false);
                    this.ThrowIfStopped(started, deadline);
                    if(primaryOutcome is null && primaryTask.IsCompleted)
                        continue;
                    this._admission = this.AdmitAsync();
                    continue;
                }

                if(!admissionResolved && this._admission is { IsCompleted: true } admission) {
                    // Like Retry, a custom budget fault is not an admission to a new attempt.
                    allowed = await admission.ConfigureAwait(false);
                    admissionResolved = true;
                    continue;
                }

                if(admissionResolved && allowed && this._secondary is null) {
                    this.ThrowIfStopped(started, deadline);
                    if(primaryOutcome is null && primaryTask.IsCompleted)
                        continue;
                    this._secondary = this.InvokeAsync(secondary);
                    continue;
                }

                List<Task> signals = [callerStopped.Task, deadline];
                if(primaryOutcome is null)
                    signals.Add(primaryTask);
                if(secondaryOutcome is null && this._secondary is { } secondaryPending)
                    signals.Add(secondaryPending);
                if(this._admission is null)
                    signals.Add(delay);
                else if(!admissionResolved)
                    signals.Add(this._admission);
                await Task.WhenAny(signals).ConfigureAwait(false);
            }
        }

        private void ThrowIfStopped(long started, Task deadline) {
            callerToken.ThrowIfCancellationRequested();
            if(deadline.IsFaulted)
                deadline.GetAwaiter().GetResult();
            if(options.TimeProvider.GetElapsedTime(started) >= options.TotalTimeout)
                throw new TimeoutException("The total hedging deadline expired.");
        }

        private async Task WaitUntilAsync(long started, TimeSpan limit) {
            while(true) {
                TimeSpan remaining = limit - options.TimeProvider.GetElapsedTime(started);
                if(remaining <= TimeSpan.Zero)
                    return;
                // Task.Delay uses millisecond resolution. Rounding up avoids launching or
                // expiring before a caller's fractional-millisecond boundary.
                TimeSpan wait = TimeSpan.FromMilliseconds(Math.Ceiling(remaining.TotalMilliseconds));
                await Task.Delay(wait, options.TimeProvider, this._timers.Token).ConfigureAwait(false);
            }
        }

        private async Task<bool> AdmitAsync() =>
            await options.Budget.TrySpendAsync(this._work.Token).ConfigureAwait(false);

        private HedgeOutcome Classify(Attempt attempt) {
            if(attempt is not Attempt.Returned returned)
                return HedgeOutcome.Reject;
            HedgeOutcome outcome = classify(returned.Value);
            return outcome switch {
                HedgeOutcome.Accept or HedgeOutcome.Reject or HedgeOutcome.QuotaRejected => outcome,
                _ => throw new InvalidOperationException("The hedge classifier returned an unknown outcome."),
            };
        }

        private static Task<TResult> CompletePrimaryAsync(Attempt attempt) => attempt switch {
            Attempt.Returned returned => Task.FromResult(returned.Value),
            Attempt.Faulted faulted => Task.FromException<TResult>(faulted.Error),
            _ => throw new InvalidOperationException("The primary attempt is missing its outcome."),
        };

        private async Task<Attempt> InvokeAsync(HedgeEndpoint<TResult> endpoint) {
            try {
                TResult value = await endpoint.Attempt(this._work.Token).ConfigureAwait(false);
                return new Attempt.Returned(value);
            }
            catch(Exception error) {
                return new Attempt.Faulted(error);
            }
        }

        private static async Task ObserveAsync(Task? task) {
            if(task is null)
                return;
            try {
                await task.ConfigureAwait(false);
            }
            catch(Exception) {
                // A fault after selection must be observed, not republished or retried.
            }
        }

        private abstract record Attempt {
            public sealed record Returned(TResult Value) : Attempt;
            public sealed record Faulted(Exception Error) : Attempt;
        }
    }
}
