using Microsoft.Extensions.Logging;
using Wiaoj.Preconditions;

namespace Wiaoj.Polling.Internal;

internal sealed class PollingControl : IPollingControl, IItemPollingControl {
    private readonly Dictionary<string, PollRunner> _runners = [with(StringComparer.Ordinal)];

    public PollingControl(
        IServiceProvider services,
        IEnumerable<PollRegistration> registrations,
        ILeaderElector elector,
        TimeProvider clock,
        PollingMetrics metrics,
        ILoggerFactory loggerFactory) {
        PollingContext context = new(services, elector, clock, metrics, loggerFactory);

        foreach(PollRegistration r in registrations) {
            if(_runners.ContainsKey(r.Name))
                throw new InvalidOperationException($"Duplicate poller name: '{r.Name}'.");
            _runners[r.Name] = r.Create(context);
        }

        metrics.BindRunners(_runners.Values);
    }

    internal IReadOnlyCollection<PollRunner> Runners => _runners.Values;

    public void Wake(string name) {
        Get(name).Wake();
    }

    public void WakeAt(string name, DateTimeOffset at) {
        Get(name).WakeAt(at);
    }

    public void Pause(string name) {
        Get(name).Pause();
    }

    public void Resume(string name) {
        Get(name).Resume();
    }

    public PollerStatus GetStatus(string name) {
        return Get(name).GetStatus();
    }

    public IReadOnlyCollection<PollerStatus> GetStatuses() {
        List<PollerStatus> list = [with(_runners.Count)];
        foreach(PollRunner r in _runners.Values) list.Add(r.GetStatus());
        return list;
    }

    public void Invalidate(string name, object key, bool refresh = false) {
        Preca.ThrowIfNull(key);
        Get(name).Invalidate(key, refresh);
    }

    private PollRunner Get(string name) {
        Preca.ThrowIfNullOrWhiteSpace(name);
        return _runners.TryGetValue(name, out PollRunner? r)
            ? r
            : throw new ArgumentException($"No poller registered with name '{name}'.", nameof(name));
    }
}
