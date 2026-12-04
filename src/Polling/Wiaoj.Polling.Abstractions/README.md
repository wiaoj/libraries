# Wiaoj.Polling.Abstractions

Contracts, options, control interfaces, and status models for [`Wiaoj.Polling`](../Wiaoj.Polling/README.md).

Reference this package in your Application or Domain layers to define pollers, leader electors, or wake sources without taking a dependency on `Microsoft.Extensions.Hosting` or runtime scheduling internals.

## Included Contracts

* **Poller Mode:** `IPoller`, `IPollerLifecycle`, `PollResult`, `PollKind`, `PollOptions`
* **Item Mode:** `IItemPoller<T>`, `IClaimsItems<T>`, `IReschedulesItems<T>`, `IHasNextDue`, `ItemPollOptions<T>`
* **Leadership:** `ILeaderElector`, `ILeaderLease`
* **Control & Status:** `IPollingControl`, `IItemPollingControl`, `IWakeSource`, `PollerStatus`, `PollerState`

## Guarantees

These models describe when a poller is eligible to do work. They do not
supply durable work ownership. A custom elector must allow release to race
a timed-out renewal without touching a new owner's lease. Fetch returns
at most the requested batch size; rescheduling hints must refer to durable
work that the backing store can find again.
