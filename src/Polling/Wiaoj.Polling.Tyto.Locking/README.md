# Wiaoj.Polling.Tyto.Locking

Distributed leader election adapter for [`Wiaoj.Polling`](../Wiaoj.Polling/README.md) backed by `Tyto.Locking`.

The adapter asks Tyto to auto-extend the lease and forwards
`IAsyncLockHandle.LockLostToken` to cancel local work without waiting for
the next polling interval. The protected resource is still responsible
for durable ownership and idempotency. A cancelling token is not a fencing
guarantee and cannot terminate an uncooperative handler.

This opt-in adapter is validated against `Tyto.Locking.Abstractions`
`0.1.0-alpha.16`. Configure a compatible Tyto lock manager and provider in
the host. The in-memory polling elector is not distributed. This pilot
package is not in the repository publishing solution.

## Usage

Register `Tyto.Locking` (`IDistributedLockManager`) and enable the elector inside `AddWiaojPolling`:

```csharp
services.AddWiaojPolling(p => {
    p.UseTytoLeaderElector();

    p.AddPoller<OutboxPoller>("outbox", o => {
        o.Leader("poller:outbox", ttl: TimeSpan.FromSeconds(15));
    });
});
```