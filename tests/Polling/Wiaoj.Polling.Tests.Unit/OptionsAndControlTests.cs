using Microsoft.Extensions.DependencyInjection;
using Wiaoj.Polling.Tests.Unit.Infrastructure;

namespace Wiaoj.Polling.Tests.Unit;

public sealed class OptionsAndControlTests {
    [Fact]
    public void AddPoller_DuplicateName_Throws() {
        ServiceCollection services = new();
        Assert.Throws<InvalidOperationException>(() =>
            services.AddWiaojPolling(p => {
                p.AddPoller("dup", _ => ValueTask.FromResult(PollResult.Idle));
                p.AddPoller("dup", _ => ValueTask.FromResult(PollResult.Idle));
            }));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void AddPoller_BlankName_Throws(string name) {
        ServiceCollection services = new();
        Assert.Throws<ArgumentException>(() =>
            services.AddWiaojPolling(p =>
                p.AddPoller(name, _ => ValueTask.FromResult(PollResult.Idle))));
    }

    [Fact]
    public void PollOptions_InvalidValues_Throw() {
        AssertValidationThrows(o => o.Leader("   "));
        AssertValidationThrows(o => o.Leader("key", TimeSpan.Zero));
        AssertValidationThrows(o => o.FollowerRetry = TimeSpan.Zero);
        AssertValidationThrows(o => o.InitialDelay = TimeSpan.FromSeconds(-1));
        AssertValidationThrows(o => o.ErrorBackoff = TimeSpan.Zero);
        AssertValidationThrows(o => {
            o.ErrorBackoff = TimeSpan.FromSeconds(10);
            o.MaxErrorBackoff = TimeSpan.FromSeconds(5);
        });
        AssertValidationThrows(o => o.ShutdownGracePeriod = TimeSpan.FromSeconds(-2));
        AssertValidationThrows(o => o.Jitter = -0.1);
        AssertValidationThrows(o => o.Jitter = 1.1);
        AssertValidationThrows(o => o.Jitter = double.NaN);
        AssertValidationThrows(o => o.ActiveInterval = TimeSpan.Zero);
        AssertValidationThrows(o => o.IdleMin = TimeSpan.Zero);
        AssertValidationThrows(o => {
            o.IdleMin = TimeSpan.FromSeconds(10);
            o.MaxSleep = TimeSpan.FromSeconds(5);
        });

        static void AssertValidationThrows(Action<PollOptions> mutate) {
            ServiceCollection services = new();
            Assert.ThrowsAny<Exception>(() =>
                services.AddWiaojPolling(p =>
                    p.AddPoller("test", _ => ValueTask.FromResult(PollResult.Idle), mutate)));
        }
    }

    [Fact]
    public void ItemPollOptions_InvalidValues_Throw() {
        AssertItemValidationThrows(o => o.Fetch = null);
        AssertItemValidationThrows(o => o.DueAt = null);
        AssertItemValidationThrows(o => o.Key = null);
        AssertItemValidationThrows(o => o.Handle = null);
        AssertItemValidationThrows(o => o.RefreshEvery = TimeSpan.Zero);
        AssertItemValidationThrows(o => {
            o.RefreshEvery = TimeSpan.FromSeconds(30);
            o.LookAhead = TimeSpan.FromSeconds(30);
        });
        AssertItemValidationThrows(o => o.MaxIdleCheck = TimeSpan.Zero);
        AssertItemValidationThrows(o => o.MaxBatch = 0);
        AssertItemValidationThrows(o => o.MaxConcurrency = 0);

        static void AssertItemValidationThrows(Action<ItemPollOptions<DummyItem>> mutate) {
            ServiceCollection services = new();
            Assert.Throws<InvalidOperationException>(() =>
                services.AddWiaojPolling(p =>
                    p.AddItemPoller<DummyItem>("items", o => {
                        o.Fetch = (_, _, _, _) => Task.FromResult<List<DummyItem>>([]);
                        o.DueAt = x => x.Due;
                        o.Key = x => x.Id;
                        o.Handle = (_, _, _) => Task.CompletedTask;
                        mutate(o);
                    })));
        }
    }

    [Fact]
    public async Task Control_UnknownPoller_And_InvalidateOnNonItemPoller_Throw() {
        await using PollingTestHarness harness = PollingTestHarness.Create(p =>
            p.AddPoller("worker", _ => ValueTask.FromResult(PollResult.Idle)));

        Assert.Throws<ArgumentException>(() => harness.Control.Wake("missing"));
        Assert.Throws<ArgumentException>(() => harness.Control.GetStatus("missing"));
        Assert.Throws<InvalidOperationException>(() => harness.ItemControl.Invalidate("worker", 1));
    }

    private sealed record DummyItem(int Id, DateTimeOffset Due);
}
