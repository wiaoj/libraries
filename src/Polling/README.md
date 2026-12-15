# Wiaoj Polling

Adaptive background polling for .NET hosts. Polling decides **when** to run;
the application owns **what** to run, durable claim/retry, and idempotency.

| Package | Responsibility |
| --- | --- |
| [Wiaoj.Polling.Abstractions](Wiaoj.Polling.Abstractions/README.md) | Poller, leader lease and wake contracts; options and status types. |
| [Wiaoj.Polling](Wiaoj.Polling/README.md) | Hosted scheduling, backoff, per-tick scopes, bounded item prefetch, health and metrics. |
| [Wiaoj.Polling.Postgres](Wiaoj.Polling.Postgres/README.md) | Optional dedicated LISTEN/NOTIFY source with reconnect catch-up. |
| [Wiaoj.Polling.Tyto.Locking](Wiaoj.Polling.Tyto.Locking/README.md) | Optional distributed leader election through the application's Tyto lock manager. |

The default elector coordinates within one host only. The Tyto adapter is not a
storage provider or an exactly-once delivery mechanism. Use an atomic,
ownership-checked application claim before effects, and retain a durable way to
recover incomplete work. The next release train includes Abstractions, Polling and
Postgres at the same version. Tyto.Locking remains source-only.

## Package contracts

Use Wiaoj.Polling for hosting; reference only Wiaoj.Polling.Abstractions for
implementations of IPoller or IWakeSource. IPoller.PollAsync receives the tick
service provider and cancellation token. Return PollResult.Busy for immediate
follow-up, Active for the active interval, Idle for adaptive backoff, or
NextAt(at) for a due-time hint bounded by MaxSleep.

IWakeSource.RunAsync follows the host lifetime. IPollingControl.Wake(name)
requests an immediate check; WakeAt(name, at) moves the deadline earlier.
Hints may coalesce and do not claim rows. PostgreSQL notifications only use
Wake; the poller owns future deadlines. Installing Wiaoj.Polling.Postgres is
optional; neither other package requires Npgsql.

Run the targeted tests from the repository root:

```sh
dotnet test --project tests/Polling/Wiaoj.Polling.Tests.Unit -c Release
```
