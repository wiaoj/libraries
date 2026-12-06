using System;
using System.Collections.Generic;
using System.Text;

namespace Wiaoj.Concurrency.Tests.Unit;

public class AsyncAutoResetEventTests {
    [Fact]
    public async Task Set_ReleasesOnlyOneWaiter() {
        var autoResetEvent = new AsyncAutoResetEvent(false);
        int releaseCount = 0;

        // 5 tane görev başlatıyoruz, hepsi sinyal bekliyor.
        var waitingTasks = Enumerable.Range(0, 5).Select(async _ => {
            await autoResetEvent.WaitAsync();
            Interlocked.Increment(ref releaseCount);
        }).ToList();

        // 1. Sinyal
        autoResetEvent.Set();
        await Task.Delay(50, TestContext.Current.CancellationToken); // Context switch için minik bekleme
        Assert.Equal(1, releaseCount); // Sadece 1 kişi uyanmalı

        // 2. Sinyal
        autoResetEvent.Set();
        await Task.Delay(50, TestContext.Current.CancellationToken);
        Assert.Equal(2, releaseCount); // Şimdi 2. kişi uyanmalı

        // Kalanları temizleyelim (test takılmasın)
        autoResetEvent.Set();
        autoResetEvent.Set();
        autoResetEvent.Set();

        await Task.WhenAll(waitingTasks);
        Assert.Equal(5, releaseCount);
    }

    [Fact]
    public async Task One_signal_skips_cancelled_waiters_and_releases_the_first_live_waiter() {
        AsyncAutoResetEvent signal = new();
        using CancellationTokenSource canceled = new();
        Task cancelled = signal.WaitAsync(canceled.Token);
        Task first = signal.WaitAsync(TestContext.Current.CancellationToken);
        Task second = signal.WaitAsync(TestContext.Current.CancellationToken);

        canceled.Cancel();
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled);
        Assert.Equal(canceled.Token, error.CancellationToken);

        signal.Set();
        Assert.True(first.IsCompletedSuccessfully);
        Assert.False(second.IsCompleted);
        signal.Set();
        Assert.True(second.IsCompletedSuccessfully);
    }

    [Fact]
    public async Task Signal_is_retained_when_every_waiter_cancels() {
        AsyncAutoResetEvent signal = new();
        using CancellationTokenSource canceled = new();
        Task first = signal.WaitAsync(canceled.Token);
        Task second = signal.WaitAsync(canceled.Token);
        canceled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => second);

        signal.Set();
        signal.Set();
        Assert.True(signal.WaitAsync(TestContext.Current.CancellationToken).IsCompletedSuccessfully);
        Assert.False(signal.WaitAsync(TestContext.Current.CancellationToken).IsCompleted);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Precancelled_wait_neither_consumes_a_signal_nor_enters_the_queue(bool initiallySet) {
        AsyncAutoResetEvent signal = new(initiallySet);
        using CancellationTokenSource canceled = new();
        canceled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => signal.WaitAsync(canceled.Token));

        Task live = signal.WaitAsync(TestContext.Current.CancellationToken);
        Assert.Equal(initiallySet, live.IsCompletedSuccessfully);
        if(!initiallySet) {
            signal.Set();
            Assert.True(live.IsCompletedSuccessfully);
        }
    }

    [Fact]
    public async Task Racing_cancel_and_set_deliver_the_signal_exactly_once() {
        CancellationToken testToken = TestContext.Current.CancellationToken;
        for(int round = 0; round < 100; round++) {
            AsyncAutoResetEvent signal = new();
            using CancellationTokenSource stopped = new();
            Task first = signal.WaitAsync(stopped.Token);
            Task second = signal.WaitAsync(testToken);
            TaskCompletionSource start = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Task cancel = Task.Run(async () => {
                await start.Task.WaitAsync(testToken);
                stopped.Cancel();
            }, testToken);
            Task set = Task.Run(async () => {
                await start.Task.WaitAsync(testToken);
                signal.Set();
            }, testToken);

            start.SetResult();
            await Task.WhenAll(cancel, set);
            Assert.True(first.IsCompleted);
            Assert.NotEqual(first.IsCompletedSuccessfully, second.IsCompletedSuccessfully);
            if(first.IsCanceled) {
                Assert.True(second.IsCompletedSuccessfully);
            } else {
                signal.Set();
                Assert.True(second.IsCompletedSuccessfully);
            }
            Assert.Equal(0, signal.PendingWaiterCount);
        }
    }

    [Fact]
    public async Task Cancellation_only_churn_does_not_retain_waiters() {
        AsyncAutoResetEvent signal = new();
        for(int round = 0; round < 100; round++) {
            using CancellationTokenSource stopped = new();
            Task waiter = signal.WaitAsync(stopped.Token);
            stopped.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiter);
            Assert.Equal(0, signal.PendingWaiterCount);
        }
    }
}