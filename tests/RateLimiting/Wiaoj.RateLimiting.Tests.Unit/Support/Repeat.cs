namespace Wiaoj.RateLimiting.Tests.Unit.Support;

/// <summary>Runs a test body several times and names the failing iteration.</summary>
internal static class Repeat {
    /// <summary>Runs <paramref name="test"/> exactly <paramref name="count"/> times.</summary>
    public static Task Times(int count, Func<Task> test) => Times(count, _ => test());

    /// <summary>Runs <paramref name="test"/> exactly <paramref name="count"/> times, passing the 1-based iteration.</summary>
    public static async Task Times(int count, Func<int, Task> test) {
        for(int iteration = 1; iteration <= count; iteration++) {
            try {
                await test(iteration);
            }
            catch(Exception error) when(error is not OutOfMemoryException) {
                throw new InvalidOperationException($"Iteration {iteration} of {count} failed.", error);
            }
        }
    }
}
