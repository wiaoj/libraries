namespace Wiaoj.Resilience.Tests.Unit.Helpers;

public sealed class TestPauseGateTests {
    [Fact]
    public async Task Secondary_cleanup_error_is_attached_without_replacing_the_original() {
        var gate = new TestPauseGate(TimeSpan.FromSeconds(5));
        var original = new InvalidOperationException("First test assertion.");
        var cleanup = new InvalidOperationException("Cleanup also failed.");
        await gate.ResumeAndDrainAsync(Task.FromException(cleanup), original);
        Assert.Same(cleanup, original.Data[TestPauseGate.CleanupFailureDataKey]);

        Assert.Same(cleanup, await Assert.ThrowsAsync<InvalidOperationException>(() =>
            gate.ResumeAndDrainAsync(Task.FromException(cleanup), originalFailure: null)));
    }
}
