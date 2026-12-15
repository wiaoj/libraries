using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Wiaoj.Polling.Tests.Unit.Infrastructure;

namespace Wiaoj.Polling.Tests.Unit;

public sealed class PollingLogsTests {
    [Fact]
    public async Task Pause_and_resume_emit_stable_structured_events() {
        using var provider = new CapturingProvider();
        await using var harness = PollingTestHarness.Create(
            p => p.AddPoller("log-target", (CancellationToken _) => ValueTask.FromResult(PollResult.Idle)),
            s => s.AddLogging(b => b.AddProvider(provider)));

        harness.Control.Pause("log-target");
        harness.Control.Resume("log-target");

        Assert.Collection(provider.Events,
            paused => {
                Assert.Equal(1000, paused.Id.Id);
                Assert.Equal("'log-target' paused.", paused.Message);
                Assert.Equal(LogLevel.Information, paused.Level);
                Assert.Equal("log-target", paused.Fields["Poller"]);
            },
            resumed => {
                Assert.Equal(1001, resumed.Id.Id);
                Assert.Equal("'log-target' resumed.", resumed.Message);
                Assert.Equal(LogLevel.Information, resumed.Level);
                Assert.Equal("log-target", resumed.Fields["Poller"]);
            });
    }

    private sealed class CapturingProvider : ILoggerProvider {
        internal List<(EventId Id, LogLevel Level, string Message, Dictionary<string, object?> Fields)> Events { get; } = [];
        public ILogger CreateLogger(string categoryName) => new CapturingLogger(this);
        public void Dispose() { }

        private sealed class CapturingLogger(CapturingProvider owner) : ILogger {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;
            public void Log<TState>(LogLevel level, EventId id, TState state, Exception? exception,
                Func<TState, Exception?, string> formatter) {
                if(id.Id is 1000 or 1001)
                    owner.Events.Add((id, level, formatter(state, exception),
                        ((IEnumerable<KeyValuePair<string, object?>>)state!).ToDictionary(pair => pair.Key, pair => pair.Value)));
            }
        }
    }
}
