# Wiaoj.Webhooks

[![.NET 11](https://img.shields.io/badge/.NET-11-512BD4?style=flat&logo=dotnet)](https://dotnet.microsoft.com/)
[![License](https://img.shields.io/badge/License-MIT-blue.svg)](../../../LICENSE)

The core execution engine, extensible outbound delivery pipeline, cryptographic signers, resilience policies, SSRF hardening, and observability instruments for **Wiaoj.Webhooks**.

---

## 📑 Table of Contents

- [Architectural Overview](#-architectural-overview)
- [Key Features & Modules](#-key-features--modules)
- [Installation & Registration](#-installation--registration)
- [Core Modules Breakdown](#-core-modules-breakdown)
  - [1. Partitioned Concurrency & FIFO Ordering](#1-partitioned-concurrency--fifo-ordering)
  - [2. Cryptographic Signing & Secret Rotation](#2-cryptographic-signing--secret-rotation)
  - [3. Outbound SSRF Hardening & Egress Proxy](#3-outbound-ssrf-hardening--egress-proxy)
  - [4. Standard RFC Metadata & Content Digest](#4-standard-rfc-metadata--content-digest)
  - [5. Resilient Retries & HTTP Status Classifier](#5-resilient-retries--http-status-classifier)
  - [6. Stale In-Flight Job Recovery](#6-stale-in-flight-job-recovery)
  - [7. Outbound Idempotency](#7-outbound-idempotency)
  - [8. Loop Detection](#8-loop-detection)
- [OpenTelemetry Tracing & Metrics](#-opentelemetry-tracing--metrics)
- [Ecosystem Packages](#-ecosystem-packages)

---

## 🏛 Architectural Overview

```mermaid
flowchart TD
    A[Application Dispatch] -->|dispatcher.DispatchAsync| B[IWebhookDispatcher]
    B -->|Save State| S[(IWebhookStore - State at Rest)]
    B -->|Push Job| T[(IWebhookTransport - Data in Motion)]
    T -->|Dequeue Job| H[WebhookJobHandler]
    H --> P[WebhookPipelineRunner]

    subgraph OutboundPipeline["Extensible Outbound Middleware Pipeline"]
        P --> M1[PartitionedDeliveryMiddleware<br/><i>Mailbox / Striped Lock</i>]
        M1 --> M2[IdempotencyMiddleware<br/><i>24h Sliding Window</i>]
        M2 --> M3[StandardHeadersMiddleware<br/><i>Webhook-Id, Webhook-Event, Attempt</i>]
        M3 --> M4[ContentDigestMiddleware<br/><i>RFC 9530 Content-Digest</i>]
        M4 --> M5[SigningMiddleware<br/><i>HMAC-SHA256 / SHA512</i>]
        M5 --> M6[HttpWebhookDeliverer<br/><i>SSRF-Protected Sockets POST</i>]
        M6 --> M7[RetryMiddleware<br/><i>Exponential Backoff + Jitter</i>]
    end

    M6 -->|HTTP POST| Target[Destination Webhook URL]
    M7 -.->|On Transient Failure 5xx / 429| T
```

---

## ⚡ Key Features & Modules

- **Extensible Middleware Pipeline:** ASP.NET Core-like outbound pipeline (`IWebhookMiddleware`) allowing custom cross-cutting steps (PII masking, audit logging, custom authentication).
- **Partitioned Concurrency (Strict FIFO):** Dynamic reference-counted mailbox locks (`EndpointMailboxDeliveryLock`) and power-of-two striped locks (`StripedWebhookDeliveryLock`) guarantee serialized delivery per partition key without cross-blocking other tenants.
- **Enterprise SSRF Protection:** Defends against Server-Side Request Forgery with `Wiaoj.Net`'s `OutboundNetworkPolicy`, inspecting resolved IP addresses at the TCP socket layer (blocking RFC 1918 private ranges, loopback, cloud metadata `169.254.169.254`, and encapsulated 6to4, NAT64, and Teredo tunneling attacks). An internal network can be allowed as an exception with `UseNetworkPolicy(OutboundNetworkPolicy.PublicOnly with { AllowedNetworks = [...] })`, and `WebhookEndpointBuilder.TryBuildAsync` reports a refused target URL as a result instead of an exception.
- **Cryptographic Security:** Constant-time `HmacSha256WebhookSigner` and `HmacSha512WebhookSigner` supporting multi-signature header verification, replay attack prevention, and at-rest encryption via `Wiaoj.Security`.
- **RFC 9530 & CNCF Metadata:** Computes SIMD-accelerated payload digests (`Content-Digest: xxh128=...`, `sha-256=:...:`) and standard diagnostic headers (`Webhook-Id`, `Webhook-Event`, `Webhook-Attempt`, `User-Agent`).
- **Resilient Retry Policies:** Exponential, linear, and fixed backoff policies with full jitter desynchronization and transport-level delayed re-queuing.
- **Self-Healing Stale Job Recovery:** Background worker (`StaleJobRecoveryService`) sweeping and re-enqueuing abandoned in-flight deliveries caused by node crashes or OOM kills using distributed lease locking.
- **Stored Delivery Snapshot:** With a store that tracks the job, dispatch serializes the event to JSON and stores that text as the source of the HTTP body. Initial delivery, retry, and replay use that snapshot rather than re-serializing the transport event. Digest, signature, and HTTP send share its UTF-8 bytes within each attempt; time-dependent headers are computed again. Untracked jobs use the worker serializer.
- **Manual Replay:** `dispatcher.ReplayAsync(jobId)` uses the event registry and configured serializer to restore the typed event for the transport and middleware. The outbound body still comes from the original stored JSON.

---

## 🚀 Installation & Registration

```csharp
using Microsoft.Extensions.DependencyInjection;
using Wiaoj.Webhooks;
using Wiaoj.Webhooks.Retries;

var builder = WebApplication.CreateBuilder(args);

// Register Core Webhooks Engine
builder.Services.AddWiaojWebhooks(webhooks =>
{
    webhooks.UseInMemoryStore()
            .UsePartitionedDelivery()
            .UseStandardHeaders()
            .UseContentDigest(ContentDigestAlgorithm.XxHash128)
            .UseIdempotency(TimeSpan.FromHours(24))
            .UseHmacSha256Signing()
            .UseExponentialBackoffRetry(new ExponentialBackoffOptions
            {
                MaxAttempts = 5,
                InitialDelay = TimeSpan.FromSeconds(2),
                Multiplier = 2.0,
                Jitter = Wiaoj.Extensions.Jitter.Medium
            })
            .UseStaleJobRecovery(options =>
            {
                options.PollingInterval = TimeSpan.FromSeconds(30);
                options.RecoveryLeaseDuration = TimeSpan.FromMinutes(2);
            });
});
```

---

## ⚙️ Core Modules Breakdown

### 1. Partitioned Concurrency & FIFO Ordering
Guarantees that deliveries for the same endpoint (or custom domain partition key such as `OrderId`) execute strictly in FIFO sequence:

```csharp
// 1. Dynamic Zero-Collision Mailbox Lock (Default - Recommended)
webhooks.UsePartitionedDelivery();

// 2. Custom Domain Partition Key Selector (e.g., Order-level FIFO)
webhooks.UsePartitionedDelivery(options =>
{
    options.PartitionKeySelector = ctx => ctx.PartitionKey.Value;
});

// 3. High-Performance Fixed Power-of-Two Striped Lock
webhooks.UseStripedPartitionedDelivery(stripeCount: 4096);
```

### 2. Cryptographic Signing & Secret Rotation
Computes canonical `t={timestamp},v1={hash}` signature headers with unmanaged memory keys (`Secret<byte>`) or at-rest encrypted secrets:

```csharp
// Sender Pipeline:
webhooks.UseHmacSha256Signing(); // or .UseHmacSha512Signing()

// Receiver Verification:
bool isValid = signer.Verify(
    payloadBytes: rawPayload,
    signatureHeader: headers["Webhook-Signature"],
    secretKey: unmanagedSecret,
    tolerance: TimeSpan.FromMinutes(5),
    currentTimestamp: UnixTimestamp.Now);
```

#### Rotating a secret without downtime

Replacing an endpoint's secret in one step breaks every delivery until the receiver has adopted the new one. Give the endpoint a **second secret** instead: each delivery is then signed with both under one timestamp, and the receiver accepts whichever it already holds.

```csharp
WebhookEndpoint endpoint = await new WebhookEndpointBuilder()
    .WithId("ep_acme")
    .WithTargetUrl("https://acme.example/hooks")
    .WithSecret(currentSecret, secretProtector)
    .WithSecondarySecret(newSecret, secretProtector)   // rotation window
    .BuildAsync(ct);
```

```http
Webhook-Signature: t=1724190000,v1=<signed with current>,v1=<signed with new>
```

The rotation is three steps:

1. **Open the window:** set the new secret as `SecondarySecret` and hand it to the receiver.
2. **Wait:** until the receiver verifies with the new secret. Both are accepted meanwhile.
3. **Close the window:** promote the new secret to `Secret` and clear `SecondarySecret`.

- **Verification:** this library's own verification already checks every signature in the header, so a receiver built on it needs no change.
- **Cost:** with no second secret, nothing changes — one unprotect, one signature, the same header as before.

#### Standard Webhooks

`UseStandardWebhooksSigning()` signs as the [Standard Webhooks](https://www.standardwebhooks.com/) specification does, so
a receiver can verify with any of its libraries. `webhook-id` is the job's id (the same on every attempt), `webhook-timestamp`
the Unix seconds it was signed at, and `webhook-signature` is `v1,{base64}`: HMAC-SHA256 over `{id}.{timestamp}.{body}`.
The key is the secret after `whsec_`, base64-decoded. `StandardWebhooksSignature.FormatSecret(key)` writes one to show the
receiver once. While a secret is rotated, the header carries one signature per secret, space separated.

```csharp
webhooks.UseStandardWebhooksSigning();   // instead of UseHmacSha256Signing()

bool valid = StandardWebhooksSignature.Verify(id, timestamp, body, signatureHeader,
    StandardWebhooksSignature.KeyOf(secretBytes), TimeSpan.FromMinutes(5), DateTimeOffset.UtcNow);
```

#### One attempt, without the engine's queue

A host that already has a queue and a retry of its own (an outbox, a broker's scheduled redelivery) resolves
`IWebhookDeliveryPipeline` and runs one attempt per message: the middleware and the deliverer, with no store, lease,
transport or retry around it. It builds the `WebhookDeliveryContext` itself and decides what a transient failure means.
`AddWiaojWebhooks()` starts no background service until a transport, recovery or retention is chosen.

### 3. Outbound SSRF Hardening & Egress Proxy
Protects internal infrastructure from malicious webhook destinations:

```csharp
webhooks.ConfigureSecurity(options =>
{
    options.AllowPrivateNetworks = false;            // Strict SSRF defense (Default)
    options.NetworkPolicy = OutboundNetworkPolicy.PublicOnly with {
        AllowedNetworks = [IPNetwork.Parse("10.20.0.0/16")]   // Optional: an internal network deliveries may reach
    };
    options.ConnectTimeout = TimeSpan.FromSeconds(5);
    options.RequestTimeout = TimeSpan.FromSeconds(15);
    options.MaxResponseBodyBytes = 8 * 1024;        // 8 KB body audit limit
});

// Proactively validate endpoints at construction time. TryBuildAsync returns a refused or unresolvable URL
// as a result, for reporting a user-supplied URL as a validation error; BuildAsync throws instead.
WebhookEndpointBuildResult result = await new WebhookEndpointBuilder()
    .WithId("ep_customer_1")
    .WithTargetUrl("https://api.customer.com/webhooks")
    .WithSecret("whsec_secure_key_12345", secretProtector)
    .WithSsrfValidation(validate: true)
    .TryBuildAsync();
```

#### Behind an egress proxy
Through a proxy, the connection goes to the proxy, and the proxy resolves and reaches the destination. This client never sees the destination's address, so it can't enforce the policy where the socket is opened. **The egress proxy is the real SSRF control.** Configure it to refuse private, loopback and cloud-metadata destinations, for example with Smokescreen or Squid ACLs.

With SSRF protection on, a proxy must therefore be acknowledged. Otherwise the application fails at startup, instead of silently losing the protection:

```csharp
webhooks.UseProxy("http://egress-proxy:8080")
        .ConfigureSecurity(options => options.ProxyEnforcesEgressPolicy = true);
```

The destination is still checked before it is sent to the proxy:
- **IP literal** (`http://169.254.169.254/…`): refused exactly.
- **Host name:** resolved and refused when it resolves only to refused addresses. This is best effort, because the proxy resolves the name again. A name that does not resolve locally is left to the proxy.

A refused destination is a permanent `InvalidDestination` failure and is never retried.

### 4. Standard RFC Metadata & Content Digest
Injects RFC 9530 integrity hashes and standard metadata:

```csharp
webhooks.UseStandardHeaders(options =>
{
    options.CustomUserAgent = "Acme-Webhooks/1.0";
    options.IncludeWebhookAttempt = true;
});

webhooks.UseContentDigest(ContentDigestAlgorithm.XxHash128); // "Content-Digest: xxh128=..."
```

### 5. Resilient Retries & HTTP Status Classifier
Classifies responses into transient (`5xx`, `429`, `408`, socket drops) vs permanent (`400`, `401`, `403`, `404`) failures:

```csharp
webhooks.UseExponentialBackoffRetry(new ExponentialBackoffOptions
{
    MaxAttempts = 5,
    InitialDelay = TimeSpan.FromSeconds(2),
    Multiplier = 2.0,
    MaxDelay = TimeSpan.FromMinutes(10)
});
```

### 6. Stale In-Flight Job Recovery
Recovers jobs abandoned by worker crashes or OOM kills using distributed lease locking:

```csharp
webhooks.UseStaleJobRecovery(options =>
{
    options.PollingInterval = TimeSpan.FromSeconds(30);
    options.BatchSize = 100;
    options.RecoveryLeaseDuration = TimeSpan.FromMinutes(2);
});
```

**What is recovered:**
- `InFlight` jobs whose lease has expired.
- `Queued` jobs older than `QueuedJobStaleThreshold`.
- `Retrying` jobs whose `NextAttemptAt` (plus `RetryingJobGracePeriod`) has passed. On an instance that crashed, the in-memory delayed retry is gone.

A job can therefore reach workers more than once, for example as a delayed retry and as a copy re-enqueued by recovery. Only one copy delivers it:

- **Lease:** a worker claims a lease (`RecoveryLeaseDuration`) on the job before delivering it, so recovery and other instances leave it alone while it runs.
- **Same instance:** copies take turns.
- **Finished jobs:** a copy that arrives after the job is `Delivered` or `DeadLettered` can't claim a lease, so the job is not delivered again.

Keep `RecoveryLeaseDuration` longer than a delivery can take. If the lease expires mid-delivery, recovery treats the job as abandoned.

### 7. Outbound Idempotency
Prevents duplicate event transmissions within a sliding window:

```csharp
webhooks.UseIdempotency(TimeSpan.FromHours(24));
```

### 8. Loop Detection
Two services whose handlers react to each other's webhooks (A → B → A → …) can loop forever. Loop detection is **on by default** and stops them.

- **Outbound:** every delivery carries `Webhook-Hop-Count` and `Webhook-Causal-Chain` (the service names it passed through). A delivery is dropped as `LoopDetected` when its hop count has reached `MaxHops` (default 5) or this service is already in its chain.
- **Inbound** (`Wiaoj.Webhooks.AspNetCore`): the receiver rejects a request whose hop count exceeds the policy's `MaxHops` with 422, and runs the handler inside a `WebhookCausalityScope` holding the request's hop count and chain. Webhooks the handler dispatches inherit them; the job stores them (`WebhookJobRecord.HopCount` / `CausalChain`), so they survive the queue, retries, replay and recovery.
- **Service name:** the chain holds a *service* name, the same on every pod, so a webhook that leaves pod 1 and returns to pod 2 is still recognised. It defaults to `OTEL_SERVICE_NAME`, then the entry assembly name.

```csharp
webhooks.UseLoopDetection(options => {
    options.ServiceName = "billing";
    options.MaxHops = 8;
});

webhooks.DisableLoopDetection();             // opt out (outbound)
policy.WithoutLoopDetection();               // opt out (inbound receiver policy)
```

Code that handles a webhook's effects outside the receiver, such as a message consumer, can carry the causality on with `using var scope = WebhookCausalityScope.Begin(new WebhookCausality(hops, chain));`.

---

## 📊 OpenTelemetry Tracing & Metrics

The core engine emits comprehensive telemetry:

- **ActivitySource:** `Wiaoj.Webhooks`
  - Spans: `webhook.dispatch`, `webhook.deliver`, `webhook.http.post`
  - Tags: `webhook.endpoint_id`, `webhook.partition_key`, `webhook.status_code`, `webhook.success`
- **Meter Instruments:** `Wiaoj.Webhooks`
  - `wiaoj.webhooks.dispatch.count` (Counter)
  - `wiaoj.webhooks.delivery.attempt.count` (Counter)
  - `wiaoj.webhooks.delivery.success.count` (Counter)
  - `wiaoj.webhooks.delivery.failure.count` (Counter)
  - `wiaoj.webhooks.delivery.duration` (Histogram in ms)
  - `wiaoj.webhooks.retry.count` (Counter)
  - `wiaoj.webhooks.dead_letter.count` (Counter)
  - `wiaoj.webhooks.ssrf.blocked.count` (Counter): deliveries refused by the outbound network policy, tagged with `webhook.endpoint_id`

**SSRF refusals at two levels.** Subscribe to the `Wiaoj.Net` meter as well to see refusals as `wiaoj.net.outbound.refused`, tagged with a `stage`, a `reason` and an address `scope`. The two counters show the same event at different levels, so don't add them up:

| Situation | `wiaoj.webhooks.ssrf.blocked.count` | `wiaoj.net.outbound.refused` |
| --- | --- | --- |
| Delivery refused, no proxy | +1 (the delivery) | +1, `stage=connect` |
| Delivery refused through a proxy (checked before the request is sent) | +1 | +1, `stage=request` |
| Another `HttpClient` in the application with a policy refuses a destination | nothing | +1 |

---

## 📦 Ecosystem Packages

| Package | Description | Reference Link |
|---|---|---|
| **`Wiaoj.Webhooks.Abstractions`** | Core contracts, value objects (`WebhookPartitionKey`, `WebhookEndpointId`, `IdempotencyKey`), and contexts. | [README](../Wiaoj.Webhooks.Abstractions/README.md) |
| **`Wiaoj.Webhooks.AspNetCore`** | Inbound webhook receiver engine, DoS stream protection, policy routing, and Minimal API integration. | [README](../Wiaoj.Webhooks.AspNetCore/README.md) |
| **`Wiaoj.Webhooks.Transports.InMemory`** | In-memory channel transport and `ShardedWebhookTransport` partition router. | [README](../Wiaoj.Webhooks.Transports.InMemory/README.md) |
| **`Wiaoj.Webhooks.BloomFilter`** | O(1) duplicate webhook suppression plugin backed by `Wiaoj.BloomFilter`. | [README](../Wiaoj.Webhooks.BloomFilter/README.md) |
| **`Wiaoj.Webhooks.DistributedCounter`** | Distributed rate limiting middleware plugin backed by `Wiaoj.DistributedCounter`. | [README](../../DistributedCounter/README.md) |

---

## 📄 License

This package is part of the **Wiaoj.Webhooks** ecosystem and is licensed under the [MIT License](../../../LICENSE).
The outbound HTTP delivery adapter uses `Wiaoj.Http` to interpret
`Retry-After`. On a retryable response, a usable hint (including an explicit
zero) replaces the calculated delay once the webhook policy allows a retry.
An absent, malformed or elapsed hint falls back to the existing retry policy.
The webhook transport still owns durable scheduling.
