# Wiaoj.RateLimiting.Abstractions

Core contracts, interfaces, and value primitives for the `Wiaoj.RateLimiting` library.

This package defines the public API surface, decision primitives, and builder contracts required to consume, implement, or extend rate limiting components without referencing concrete algorithm implementations, distributed storage engines, or ASP.NET Core transport layers.

---

## Installation

```bash
dotnet add package Wiaoj.RateLimiting.Abstractions
```

---

## Core Types and Contracts

### 1. `RateLimitDecision`

Match the C# 15 union directly. A `RateLimitAdmission` carries an optional remaining balance.
A `RateLimitRejection` carries a reason, an optional retry estimate and an optional balance.
A missing delay conveys no cause. An unknown balance is distinct from zero.

```csharp
RateLimitDecision decision = new RateLimitRejection(
    RateLimitRejectionReason.CostExceedsCapacity, remaining: 2);

string message = decision switch {
    RateLimitAdmission => "Accepted",
    RateLimitRejection { Reason: RateLimitRejectionReason.CostExceedsCapacity } => "Reduce the cost",
    RateLimitRejection { RetryAfter: { } delay } => $"Retry after {delay}",
    _ => "No retry estimate"
};
```

`IsAllowed`, `Remaining`, `RetryAfter` and `RejectionReason` are read-only shortcuts.
A default decision safely rejects with `Unspecified`. Use typed patterns to avoid boxing the case through `Value`.

#### Migrating from the positional decision

This is a source and binary breaking change. Rebuild consumers and upgrade dependent packages together.

| Previous usage | Replacement |
| --- | --- |
| `new RateLimitDecision(true, null, 5)` | `RateLimitDecision.Allowed(5)` or assign `new RateLimitAdmission(5)` |
| `RateLimitDecision.Denied(delay)` | `RateLimitDecision.Denied(RateLimitRejectionReason.QuotaExceeded, delay, remaining: 0)` to retain a zero balance |
| `new RateLimitDecision(false, null, null)` | `RateLimitDecision.Denied(RateLimitRejectionReason.Unspecified)` |
| Positional deconstruction | Match the case or read the individual properties |
| Updating a decision with `with` | Construct a validated case with the desired values |

Use the actual reason when known. Omitting `remaining` now means unknown. An oversized cost cannot carry retry advice.
The System.Text.Json converter keeps the flat decision shape, honors naming and enum options and reads legacy three-field payloads. A legacy rejection maps to `Unspecified`.

---

### 2. `IRateLimitAlgorithm`

The fundamental contract implemented by all rate limiting algorithms and decorators:

```csharp
public interface IRateLimitAlgorithm {
    ValueTask<RateLimitDecision> TryAcquireAsync(
        string key, 
        int cost, 
        CancellationToken cancellationToken = default);
}
```

Convenience overloads (e.g. `TryAcquireAsync(key)` with default cost 1) are provided via `RateLimitingExtensions`.

---

### 3. `IRateLimiter`

The primary service contract used by applications, middleware, and services to evaluate rate limit rules against named or default policies:

```csharp
public interface IRateLimiter {
    ValueTask<RateLimitDecision> TryAcquireAsync(
        string policyName, 
        string key, 
        int cost, 
        CancellationToken cancellationToken = default);

    ValueTask<RateLimitDecision> TryAcquireAsync(
        string key, 
        int cost, 
        CancellationToken cancellationToken = default);

    IRateLimitAlgorithm GetPolicy(string policyName);
}
```

---

### 4. `IRateLimiter<TPolicy>`

A strongly-typed, marker-based wrapper for Dependency Injection:

```csharp
public interface IRateLimiter<TPolicy> where TPolicy : notnull {
    ValueTask<RateLimitDecision> TryAcquireAsync(
        string key, 
        int cost, 
        CancellationToken cancellationToken = default);
}
```

Calls are automatically routed to the policy matching `typeof(TPolicy).Name`.

---

### 5. `IRateLimitPolicyBuilder`

A minimal builder contract for configuring an individual rate limit policy within the dependency injection container:

```csharp
public interface IRateLimitPolicyBuilder {
    IServiceCollection Services { get; }
    string PolicyName { get; }
    IRateLimitPolicyBuilder UseAlgorithm(Func<IServiceProvider, IRateLimitAlgorithm> factory);
    IRateLimitPolicyBuilder AddDecorator(Func<IServiceProvider, IRateLimitAlgorithm, IRateLimitAlgorithm> decorator);
}
```

---

## Usage Examples

### Consuming `IRateLimiter` with a Named Policy

```csharp
using Wiaoj.RateLimiting;

public sealed class PaymentService(IRateLimiter rateLimiter) {

    public async Task<bool> ProcessPaymentAsync(string customerId, CancellationToken cancellationToken) {
        RateLimitDecision decision = await rateLimiter.TryAcquireAsync(
            "payments", 
            customerId, 
            cost: 1, 
            cancellationToken: cancellationToken);

        if (!decision.IsAllowed) {
            TimeSpan? waitDuration = decision.RetryAfter;
            return false;
        }

        return true;
    }
}
```

---

### Consuming `IRateLimiter<TPolicy>` with a Strongly-Typed Tag

```csharp
using Wiaoj.RateLimiting;

public sealed class LoginController(IRateLimiter<AuthRateLimitPolicy> rateLimiter) {

    public async Task<bool> AuthenticateAsync(string clientIp, CancellationToken cancellationToken) {
        RateLimitDecision decision = await rateLimiter.TryAcquireAsync(
            clientIp, 
            cost: 1, 
            cancellationToken: cancellationToken);

        return decision.IsAllowed;
    }
}

public sealed class AuthRateLimitPolicy;
```

---

## License

This project is licensed under the MIT License.