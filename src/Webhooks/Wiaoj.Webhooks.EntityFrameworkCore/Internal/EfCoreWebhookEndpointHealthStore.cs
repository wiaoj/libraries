using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Wiaoj.Webhooks.EntityFrameworkCore.Internal;

internal sealed class EfCoreWebhookEndpointHealthStore<TDbContext>(IServiceScopeFactory scopeFactory)
    : IWebhookEndpointHealthStore where TDbContext : DbContext {
    private const int MaxConcurrencyRetries = 7;

    public async ValueTask<WebhookEndpointHealth?> GetAsync(string destinationKey, CancellationToken cancellationToken) {
        await using var lease = this.Open();
        return (await lease.Context.Set<WebhookEndpointHealthEntity>().AsNoTracking()
            .SingleOrDefaultAsync(row => row.Key == destinationKey, cancellationToken).ConfigureAwait(false))?.Snapshot();
    }

    public async ValueTask<WebhookEndpointHealthUpdate> UpdateAsync(string destinationKey,
        Func<WebhookEndpointHealth?, WebhookEndpointHealth?> update, CancellationToken cancellationToken) {
        for(int retry = 0; ; retry++) {
            await using var lease = this.Open();
            DbSet<WebhookEndpointHealthEntity> rows = lease.Context.Set<WebhookEndpointHealthEntity>();
            WebhookEndpointHealthEntity? row = await rows.SingleOrDefaultAsync(x => x.Key == destinationKey, cancellationToken)
                .ConfigureAwait(false);
            WebhookEndpointHealth? before = row?.Snapshot();
            WebhookEndpointHealth? after = update(before);
            if(after == before) {
                return new(before, after);
            }
            bool inserting = row is null;
            if(after is null) {
                rows.Remove(row!);
            }
            else {
                if(row is null) {
                    row = new() { Key = destinationKey };
                    rows.Add(row);
                }
                row.Status = after.Status;
                row.ConsecutivePermanentFailures = after.ConsecutivePermanentFailures;
                row.FailureSince = after.FailureSince;
                row.Revision = after.Revision;
            }
            try {
                await lease.Context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                return new(before, after);
            }
            catch(DbUpdateConcurrencyException) when(retry < MaxConcurrencyRetries) {
                // Reapply the pure transform to the winner's committed snapshot.
            }
            catch(DbUpdateException) when(inserting && retry < MaxConcurrencyRetries) {
                if(await this.GetAsync(destinationKey, cancellationToken).ConfigureAwait(false) is null) {
                    throw;
                }
            }
        }
    }

    private WebhookDbContextLease<TDbContext> Open() =>
        WebhookDbContextLease<TDbContext>.Open<WebhookEndpointHealthEntity>(scopeFactory, "ApplyWebhookEndpointHealth");
}

internal sealed class WebhookEndpointHealthEntity {
    public string Key { get; set; } = string.Empty;
    public WebhookEndpointStatus Status { get; set; }
    public int ConsecutivePermanentFailures { get; set; }
    public DateTimeOffset? FailureSince { get; set; }
    public Guid Revision { get; set; }

    public WebhookEndpointHealth Snapshot() => new(this.Status, this.ConsecutivePermanentFailures, this.FailureSince, this.Revision);
}
