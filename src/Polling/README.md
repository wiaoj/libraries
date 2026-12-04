# Wiaoj Polling

Adaptive background polling for .NET hosts. Polling decides **when** to run;
the application owns **what** to run, durable claim/retry, and idempotency.

| Package | Responsibility |
| --- | --- |
| [Wiaoj.Polling.Abstractions](Wiaoj.Polling.Abstractions/README.md) | Poller, leader lease and wake contracts; options and status types. |
| [Wiaoj.Polling](Wiaoj.Polling/README.md) | Hosted scheduling, backoff, per-tick scopes, bounded item prefetch, health and metrics. |
| [Wiaoj.Polling.Tyto.Locking](Wiaoj.Polling.Tyto.Locking/README.md) | Optional distributed leader election through the application's Tyto lock manager. |

The default elector coordinates within one host only. The Tyto adapter is not a
storage provider or an exactly-once delivery mechanism. Use an atomic,
ownership-checked application claim before effects, and retain a durable way to
recover incomplete work. These projects are not yet in the publish solution.

Run the targeted tests from the repository root:

```sh
dotnet test --project tests/Polling/Wiaoj.Polling.Tests.Unit -c Release
```
