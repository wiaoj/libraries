using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace Wiaoj.Concurrency.Tests.Unit;

public sealed class AsyncLazyDeepEdgeCaseTests {

    [Fact(DisplayName = "Edge Case 1: Factory kendisini çağırırsa sistem kilitlenir (Deadlock).")]
    public async Task GetValueAsync_CircularDependency_CausesDeadlock() {
        AsyncLazy<string>? lazy = null;

        // Kendi kendini çağıran zehirli bir factory
        lazy = new AsyncLazy<string>(async (ct) => {
            await Task.Delay(10);

            // DİKKAT: Factory henüz bitmeden, değerini kendisinden istiyor!
            // Bu bir mimari hatadır ve deadlock ile sonuçlanmalıdır.
            return await lazy!.GetValueAsync();
        });

        // 1 saniye içinde bitmezse timeout atacak
        Task timeoutTask = Task.Delay(1000, TestContext.Current.CancellationToken);
        Task<string> lazyTask = lazy.GetValueAsync(TestContext.Current.CancellationToken).AsTask();

        Task completedTask = await Task.WhenAny(lazyTask, timeoutTask);

        // Assert: İşlem asla bitmemeli, Task.Delay (Timeout) kazanmalı.
        // Senin mimarinde bu durum sonsuz beklemeye (deadlock) yol açar.
        Assert.Equal(timeoutTask, completedTask);
    }

    [Fact(DisplayName = "Edge Case 2: İki thread aynı task'i beklerken biri iptal ederse, ikisi de iptal olmalıdır.")]
    public async Task GetValueAsync_SharedTaskCanceledByOne_ThrowsForBoth() {
        // İptal edilmeyi bekleyen uzun bir işlem
        AsyncLazy<string> lazy = new(async (ct) => {
            await Task.Delay(5000, ct);
            return "Başarılı";
        });

        using CancellationTokenSource cts1 = new();
        // cts2 hiçbir zaman iptal edilmeyecek
        using CancellationTokenSource cts2 = new();

        // Thread 1 (İptal edebilen)
        Task<string> task1 = lazy.GetValueAsync(cts1.Token).AsTask();

        // Thread 2 (İptal etmeyecek olan ama aynı sonuca bağlanan)
        Task<string> task2 = lazy.GetValueAsync(cts2.Token).AsTask();

        // Sadece Thread 1 işlemi iptal ediyor!
        cts1.Cancel();

        // Assert: Thread 1 iptal hatası almalı
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await task1);

        // KRİTİK ASSERT: İşlem altyapıda iptal edildiği için, iptal talebinde bulunmayan
        // Thread 2 de beklemede kalmamalı ve iptal hatası (veya factory'den gelen hatayı) almalıdır.
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await task2);
    }

    // Dispose edildiğinde bilerek patlayan sahte bir sınıf
    private class ExplodingDisposable : IAsyncDisposable {
        public ValueTask DisposeAsync() {
            throw new OutOfMemoryException("Dispose sırasında kritik bellek hatası!");
        }
    }

    [Fact(DisplayName = "Edge Case 3: İçteki nesne Dispose sırasında patlarsa, AsyncLazy bunu yutmalı ve uygulamayı çökertmemelidir.")]
    public async Task DisposeAsync_WhenInnerObjectThrows_SwallowsException() {
        ExplodingDisposable explodingObject = new();
        AsyncLazy<ExplodingDisposable> lazy = new(explodingObject);

        // Nesneyi kullanıyoruz (Initialize)
        await lazy.GetValueAsync(TestContext.Current.CancellationToken);

        // Action: Sistemi kapatıyoruz
        // Eğer sınıfındaki try-catch mekanizması (Debug.WriteLine kısmı) olmasaydı
        // bu satır OutOfMemoryException fırlatıp testi (ve gerçekte uygulamayı) patlatırdı.
        Exception? exception = await Record.ExceptionAsync(async () => await lazy.DisposeAsync());

        // Assert: AsyncLazy, hatayı yuttuğu için dışarıya Exception sızmamalıdır (null olmalıdır).
        Assert.Null(exception);
    }

    [Fact(DisplayName = "Edge Case 4: Factory çalıştıktan sonra delegate bellekten temizlenmeli (Garbage Collection).")]
    public async Task ExecuteFactoryAsync_AfterCompletion_ClearsFactoryReference() {
        CancellationToken runnerToken = TestContext.Current.CancellationToken;
        using CancellationTokenSource guard = CancellationTokenSource.CreateLinkedTokenSource(runnerToken);
        guard.CancelAfter(TimeSpan.FromSeconds(10));
        TaskCompletionSource factoryGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        (AsyncLazy<int> lazy, WeakReference capture) = CreateLazyWithCapturedPayload(factoryGate.Task);

        Task<int> pending = lazy.GetValueAsync(guard.Token).AsTask();
        try {
            Assert.False(pending.IsCompleted);
            GC.Collect();
            Assert.True(capture.IsAlive, "The pending factory should still own its captured payload.");

            factoryGate.TrySetResult();
            Assert.Equal(32, await pending.WaitAsync(guard.Token));

            // Completion wakes awaiters asynchronously; the producer can still be unwinding on another thread.
            // Give temporary stack roots time to disappear, but never let collection of the Lazy itself pass the test.
            long started = Stopwatch.GetTimestamp();
            while(capture.IsAlive && Stopwatch.GetElapsedTime(started) < TimeSpan.FromSeconds(3)) {
                GC.Collect();
                if(capture.IsAlive) await Task.Delay(10, guard.Token);
            }
            Assert.False(capture.IsAlive, "The completed AsyncLazy retained the factory's captured payload.");
        }
        finally {
            factoryGate.TrySetResult();
            GC.KeepAlive(lazy);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (AsyncLazy<int> Lazy, WeakReference Capture) CreateLazyWithCapturedPayload(Task release) {
        byte[] payload = new byte[32];
        return (new AsyncLazy<int>(async token => {
            await release.WaitAsync(token);
            return payload.Length;
        }), new WeakReference(payload));
    }
}