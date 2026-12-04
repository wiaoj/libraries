namespace Wiaoj.Webhooks.Tests.Integration;

internal static class JobStatusWaiter {
    internal static async Task<WebhookJobRecord?> WaitForJobStatusAsync(
        IWebhookStore store,
        WebhookJobId jobId,
        WebhookJobStatus targetStatus,
        TimeSpan timeout,
        CancellationToken testCancellation) {
        using CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(testCancellation);
        cts.CancelAfter(timeout);

        try {
            while(!cts.IsCancellationRequested) {
                WebhookJobRecord? job = await store.GetJobAsync(jobId, testCancellation);
                if(job is not null && job.Status == targetStatus) {
                    return job;
                }
                await Task.Delay(25, cts.Token);
            }
        }
        catch(OperationCanceledException) when(!testCancellation.IsCancellationRequested) { }

        return await store.GetJobAsync(jobId, testCancellation);
    }
}
