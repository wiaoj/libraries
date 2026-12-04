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
        await Task.Delay(50); // Context switch için minik bekleme
        Assert.Equal(1, releaseCount); // Sadece 1 kişi uyanmalı

        // 2. Sinyal
        autoResetEvent.Set();
        await Task.Delay(50);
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
        Task first = signal.WaitAsync();
        Task second = signal.WaitAsync();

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
        Assert.True(signal.WaitAsync().IsCompletedSuccessfully);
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
}