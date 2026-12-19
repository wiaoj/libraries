using Wiaoj.RateLimiting;
using Wiaoj.RateLimiting.Tests.Unit.Support;

namespace Wiaoj.RateLimiting.Tests.Unit;

public sealed class OfflinePolicyComparisonTests {
    [Fact]
    public async Task AsyncEvaluationOnlyReadsTheValidatedSnapshot() {
        OfflinePolicyComparison.Row[] rows = [new(TimeSpan.Zero, 0, 1, true), new(TimeSpan.Zero, 1, 1, true)];
        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        List<int> observed = [];
        CancellationToken ct = TestContext.Current.CancellationToken;
        Task<OfflinePolicyComparison.Summary> result = OfflinePolicyComparison.CompareAsync(rows, async (row, token) => {
            observed.Add(row.Partition);
            if(row.Partition == 0) {
                entered.SetResult();
                await release.Task.WaitAsync(token);
            }
            return RateLimitDecision.Allowed();
        }, ct);
        await entered.Task.WaitAsync(ct);
        rows[1] = new(TimeSpan.Zero, OfflinePolicyComparison.PartitionCount, 0, false);
        release.SetResult();

        Assert.Equal(new OfflinePolicyComparison.Summary(2, 2, 0, 0, 0, 0), await result);
        Assert.Equal([0, 1], observed);

        var sample = OfflinePolicyComparison.SyntheticRows;
        sample[0] = default;
        Assert.Equal(3, OfflinePolicyComparison.SyntheticRows[0].Cost);
    }

    [Fact]
    public async Task StricterCandidateHasIndependentStateAndReplaysAcrossWindows() {
        var rows = OfflinePolicyComparison.SyntheticRows;
        var summary = await OfflinePolicyComparison.CompareFixedWindowAsync(rows, 3, TimeSpan.FromMinutes(1),
            TestContext.Current.CancellationToken);
        Assert.Equal(new OfflinePolicyComparison.Summary(5, 5, 1, 0, 0, 0), summary);
        Assert.Equal(summary, await OfflinePolicyComparison.CompareFixedWindowAsync(rows, 3, TimeSpan.FromMinutes(1),
            TestContext.Current.CancellationToken)); // A new run never reuses this candidate's debt.
        Assert.Equal(new OfflinePolicyComparison.Summary(5, 5, 0, 0, 0, 0),
            await OfflinePolicyComparison.CompareFixedWindowAsync(rows, 5, TimeSpan.FromMinutes(1),
                TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task AmbiguousCandidateQuarantinesOnlyItsOwnPartition() {
        OfflinePolicyComparison.Row[] rows = [
            new(TimeSpan.Zero, 0, 1, true), new(TimeSpan.Zero, 1, 1, false),
            new(TimeSpan.Zero, 0, 1, true), new(TimeSpan.Zero, 1, 1, true)
        ];
        List<int> evaluated = [];
        var summary = await OfflinePolicyComparison.CompareAsync(rows, (row, _) => {
            evaluated.Add(row.Partition);
            return ValueTask.FromResult(row.Partition == 0
                ? RateLimitDecision.Denied(RateLimitRejectionReason.StoreUnavailable)
                : RateLimitDecision.Allowed());
        }, TestContext.Current.CancellationToken);
        Assert.Equal(new OfflinePolicyComparison.Summary(4, 2, 0, 1, 1, 1), summary);
        Assert.Equal([0, 1, 1], evaluated);
    }

    [Fact]
    public async Task CancellationDoesNotReturnAnApparentlyCompleteReport() {
        using var canceled = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        int calls = 0;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => OfflinePolicyComparison.CompareAsync(
            OfflinePolicyComparison.SyntheticRows, (_, token) => {
                Assert.Equal(canceled.Token, token);
                calls++;
                canceled.Cancel();
                return ValueTask.FromResult(RateLimitDecision.Allowed());
            }, canceled.Token));
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task InvalidBatchIsRejectedBeforeEvaluatingAnything() {
        OfflinePolicyComparison.Row[] backward = [new(TimeSpan.FromSeconds(1), 0, 1, true), new(TimeSpan.Zero, 0, 1, true)];
        OfflinePolicyComparison.Row[] tooMany = new OfflinePolicyComparison.Row[OfflinePolicyComparison.MaxRows + 1];
        OfflinePolicyComparison.Row[] invalidPartition = [new(TimeSpan.Zero, OfflinePolicyComparison.PartitionCount, 1, true)];
        foreach(var batch in new[] { backward, tooMany, invalidPartition })
            await Assert.ThrowsAsync<ArgumentException>(() => OfflinePolicyComparison.CompareAsync(batch,
                (_, _) => throw new InvalidOperationException("Unvalidated evaluation"),
                TestContext.Current.CancellationToken));
    }
}
