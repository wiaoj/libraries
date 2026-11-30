using Microsoft.Extensions.Time.Testing;

namespace Wiaoj.Resilience.Tests.Unit.Helpers;

internal static class FakeTimeHelper {
    public static async Task<T> RunToCompletionAsync<T>(
        FakeTimeProvider timeProvider,
        Func<ValueTask<T>> action,
        TimeSpan? step = null) {
        TimeSpan advanceStep = step ?? TimeSpan.FromMilliseconds(20);
        Task<T> task = action().AsTask();
        int guard = 0;

        while(!task.IsCompleted) {
            if(++guard > 20_000) {
                throw new TimeoutException("Test execution did not complete within FakeTimeProvider iteration guard.");
            }

            timeProvider.Advance(advanceStep);
            await Task.Delay(1);
        }

        return await task;
    }

    public static async Task RunToCompletionAsync(
        FakeTimeProvider timeProvider,
        Func<ValueTask> action,
        TimeSpan? step = null) {
        TimeSpan advanceStep = step ?? TimeSpan.FromMilliseconds(20);
        Task task = action().AsTask();
        int guard = 0;

        while(!task.IsCompleted) {
            if(++guard > 20_000) {
                throw new TimeoutException("Test execution did not complete within FakeTimeProvider iteration guard.");
            }

            timeProvider.Advance(advanceStep);
            await Task.Delay(1);
        }

        await task;
    }
}