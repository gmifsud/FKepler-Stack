---
title: "Plan: S7 observability, then S5 resilience"
type: plan
status: accepted
accepted: 2026-12-23
date: 2026-12-23
baseline: 8fc3abc
prd: dotnet-port/spec
slices: [S7, S5a, S5b, S5c]
tags: [kepler, dotnet-port, plan]
---

# Plan: S7 observability, then S5 resilience

**Status:** signed off by the user on 2026-12-23, with the [decisions](#decisions) as recommended. All of it is built. What differs from the plan is noted there.

This refines two outline slices of the [PRD](spec.md#build-plan) after [M1](m1.md). It covers 16 rows of the [parity matrix](parity-matrix.md), 15 of them for delivery. S6, S8 and S9 stay as they are.

**Why S7 first:** the thresholds in S5 are guesses until calls are measured, and S5's exit tests can use the same counters as evidence.

## Slices

| Slice | Delivers | Rows | Exit test |
|---|---|---|---|
| **S7** Observability | Traces, call metrics, node metrics, expected failures | OBS-01, 02, 03, RES-14 | One trace covers Java → .NET → Java, and .NET → Java → .NET |
| **S5a** Routing and deadlines | Time budget across hops, round robin, location weight, pinned instance, blocklist | RES-02, 04, 05, 08, REG-14 | When a caller's budget ends, the operation two hops away is cancelled |
| **S5b** Protecting the caller | Breaker, client limit, fallback | RES-09, 10, INV-12, 13 | A hung provider stops getting calls, and gets them again when it recovers |
| **S5c** Protecting the provider | Limits per service and per caller | SRV-04, 10 | A saturated service and a greedy caller cost nobody else a call |

S5 is split because its parts have different risks and can be reviewed alone. Each slice is test-first, reviewed independently and pushed separately, as before. RES-14 moves from S5 to S7, because the metrics need to know what counts as a failure.

## S7: Observability

### Design

**`ActivitySource` and `Meter` are the port.** They belong to the .NET base library, know no vendor, and do nothing without a listener. The PRD planned an `ICallObserver` port, which would only wrap them once more, so I propose to drop it (D7). `IServerObserver` stays: it carries exceptions to the log.

**Traces.** Two ID formats must meet:

| Header | Format | Java nodes |
|---|---|---|
| `traceparent`, `tracestate` | W3C: 32 and 16 hex digits | Pass it on unread, if `com.kepler.header.headers.enabled=true` |
| `trace` | Any text: 24 hex digits, or a UUID | Create it if absent, and delete it if `com.kepler.trace.trace.enabled` is off |
| `span`, `start_time` | 24 hex digits, epoch ms | Replace them for each call |

1. On receipt, a valid `traceparent` is the parent. Otherwise the parent comes from `trace` and `span`.
2. A `trace` of up to 32 hex digits, hyphens removed, is padded with zeros on the left. Any other text is hashed. The original goes into the tag `kepler.trace`.
3. When sending, the current activity writes `traceparent`. An existing `trace` is never changed or removed. With `com.kepler.trace.trace.enabled=true`, .NET adds a missing `trace` and a new `span` and `start_time`, as Java does.
4. A call has one client span. A retry is an event on it, not a span of its own.

**Metrics.** Names follow the OpenTelemetry RPC conventions, which are now marked stable.

| Instrument | Kind | Tags |
|---|---|---|
| `rpc.client.call.duration`, `rpc.server.call.duration` | Histogram, seconds | `rpc.system.name=kepler`, `rpc.method`, `error.type`, `rpc.status_code`. On the client also `server.address`, `server.port` |
| `kepler.client.retries` | Counter | `rpc.method`, failure code |
| `kepler.client.instances` | Observable | service, state |
| `kepler.client.pending_calls` | Observable | — |
| `kepler.server.requests`, `.connections`, `.request_bytes`, `.reply_bytes` | Observable | — |
| `kepler.server.lost`, `.abandoned` | Counter | — |

- **No tag comes from a peer.** An unknown operation counts as `_OTHER`. Otherwise a caller could create any number of time series.
- **GC, memory and threads** come from the `System.Runtime` meter that .NET already has.
- **One `Meter` per node,** created through `IMeterFactory`, so that two nodes in a process do not mix.
- **No exporter ships.** The application adds OpenTelemetry and names the source and the meter `Kepler`.

**Expected failures (RES-14).** `[KeplerExpected]` on an exception type, or on an operation for given types, matches `@QuietThrowable` and `@QuietMethod`. The caller sees no difference. The log writes at debug level, and metrics tag the call as expected.

### Acceptance

| # | Criterion | Checked by |
|---|---|---|
| S7-1 | In both three-node chains, every .NET span has the same trace ID, and every Java node sees the same `trace` | Interop, JDK 8 and 17 |
| S7-2 | `emit` then `derive` gives the original trace ID, and equal legacy IDs always give equal trace IDs | Property |
| S7-3 | For any mix of outcomes, the histogram counts add up to the number of calls. No call is counted twice or missed, including cancelled and one-way calls | Property |
| S7-4 | Peers cannot create tag values | Unit, with random names |
| S7-5 | Without a listener, a call allocates no more than at M1 | Allocation test |
| S7-6 | With metrics and sampled traces on, G6 still holds | `Kepler.Bench` |

**What differs from the plan**

- **No `kepler.server.refused`.** `rpc.server.call.duration` already counts refused requests by code, so it would be the same number twice.
- **`kepler.client.pending_calls` has no service.** Calls wait on a connection, and the services of a node share it.
- **S7-5 is missed by about 40 bytes.** After S7, a remote call allocated 10,976 bytes on both sides together, and 10,936 at M1 (0.4%). The asynchronous methods hold one more reference each. Telemetry itself allocates nothing without a listener, which a test checks. A call within the node allocates 3,031 bytes, and 2,968 at M1.
- **Expected failures at debug level** depart from ERR-001. [ADR 0004](../adr/0004-expected-failures-at-debug-level.md) records it.
- **The oracle has a chain of nodes** (`Hop.java`) in place of a `relay` operation.

## S5a: Routing and deadlines

**Time budget (RES-08).** The client sends the *remaining* milliseconds, so clocks need not agree. The provider cancels the operation when they are used up and replies `DEADLINE_EXCEEDED`. A nested call gets the smaller of its own timeout and what is left.

- **The budget names the instance it is meant for** (`<ms>;<sid>`), and others ignore it. Java forwards unknown headers, so a stale budget could otherwise cut short a later call that Java makes on its own account.
- **Java's absolute header** is sent only with `timeout_propagate=true`, as in Java. Its clock problem is real, and a Java provider does not reply when it thinks the time is up.
- One-way calls carry no budget, because nobody waits for them.

**Routing.**

| Row | Design |
|---|---|
| RES-02 round robin | With `n` a 64-bit counter per service and `W` the total weight, slot `(n · s) mod W` with `gcd(s, W) = 1` |
| RES-04 location | Java's keys. The location's weight is added to the instance's, and a negative sum counts as zero |
| RES-05 pinned instance | `CallContext.Instance`. If it is gone, the call fails with `UNAVAILABLE` and goes nowhere else |
| REG-14 blocklist | Java's key and `[ip][ip]` format, exact match. A blocked instance is never connected |

| # | Criterion | Checked by |
|---|---|---|
| S5a-1 | Three hops deep, the operation is cancelled when the first caller's budget ends. A nested call never has more time than its parent | Unit with a manual clock; one interop case |
| S5a-2 | A budget forwarded by a Java node is ignored | Interop, with the chain of S7 |
| S5a-3 | In any `W` consecutive calls, each instance gets exactly its weight, with 1 to 200 instances | Property |
| S5a-4 | A pinned call reaches only its instance. A blocked instance gets no connection | Unit, contract |

**What differs from the plan**

- **Round robin counts for each tag.** With one count per service, calls that alternate between two tags would each meet only every second slot, so some instances would get nothing. The tags are those in the registry, so a caller cannot add any.
- **A second attempt takes a random slot.** Otherwise a provider that refuses everything could be the first choice every time.
- **The deadline belongs to the work, not to the context object.** A service that makes a new `CallContext` keeps it. For calls through a client, `CallContext.WithoutDeadline()` is the only way out, so that a service can clean up after its time is over.
- **Each client begins at a random slot.** Otherwise all that start together would call the same instance first.
- **Location weights are off entirely when they are off.** Java still adds the default number to every weight then (`router/routing/LoadBalance.java`, `priority`).
- **It costs about 550 bytes for each remote call,** in the client: the header and its text. In alternating runs with one caller, the median throughput was 3% lower than after S7, which is less than the runs differ among themselves.
- **A budget is rounded up,** so that the caller is the first to know. The provider can be up to 1 ms later, and the time on the network.

## S5b: Protecting the caller

**Breaker (RES-09).** One per service *and* instance. Java bans the instance for every service because one method was slow.

```text
closed ── N failures in a row ──▶ open ── pause ──▶ half-open ── success ──▶ closed
                                   ▲                    │
                                   └── failure, longer pause
```

- **It counts** timeouts and lost connections. `RESOURCE_EXHAUSTED` means "alive but busy", and `INTERNAL` can be the caller's own bad input, so neither counts. A timeout counts only if the call used its own configured time, not a short remainder that it inherited.
- **`N` is Java's key `acktimeoutimpl.demotion`,** off by default as in Java. **The meaning changes:** Java counts timeouts per method within a reporting period, and only while admin reporting is on. The port counts failures in a row.
- **An open breaker is a routing filter.** The router skips the instance. If none is left, the existing retry time applies.

**Client limit (RES-10).** Java's `maininvoker.threshold` keys. The permit is held until the call ends, and at the limit the call fails at once with `RESOURCE_EXHAUSTED`. It sits outside retry, so one call holds one permit.

**Fallback (INV-12, INV-13).** `AddClient<IInventory>().Fallback<LocalInventory>()`: an ordinary implementation from the container, so it is type-checked. It answers `UNAVAILABLE` calls when `mock` is on, and every call when `demote` is on. It never answers a call that may have run.

| # | Criterion | Checked by |
|---|---|---|
| S5b-1 | With three providers and one hung, it gets at most `N` calls plus those already on their way, then only probes. After recovery it gets its share again | Fault injection in memory; one interop case |
| S5b-2 | For any order of results, the breaker follows the state machine and sends one probe at a time | Property against a simple model |
| S5b-3 | Never more calls at once than the limit, and no permit is lost through cancellation, timeout or failure | Property |
| S5b-4 | The fallback answers when nothing ran, and never when something may have | Unit, each failure code |

**What differs from the plan**

- **`AddFallback<TService, TImplementation>()`** instead of `.AddClient<…>().Fallback<…>()`. Calls to the builder can then still follow each other in any order.
- **A trial that says nothing** (the caller gave up, or the instance was busy) leaves the breaker half open, and the next call is the trial. The plan did not say.
- **Results from before a change do not count.** Otherwise the last timeouts of a hung provider would open the breaker again just after it had closed.
- **A timeout counts if the instance had at least half of the configured timeout.** A call that waited for a trial, or was refused elsewhere first, may have only a moment left. Who set the deadline does not matter: in a chain where every hop has the same timeout, it is always the first caller's that ends the call. A much shorter one says nothing about an instance: whoever configured the service has allowed it more.
- **The fallback waits for the retries.** Java's answers at once, and only calls without one are retried. Here the call may still succeed, and the profile's retry time says how long that is worth waiting for.
- **A call that finds no instance fails with `UNAVAILABLE`,** also if its own timeout ends before the retry time. It was `DEADLINE_EXCEEDED`, which hid that nothing had run, and kept the fallback from answering.
- **A service that is switched off needs no `mock`.** In Java, its calls fail without that setting although there is a fallback.
- **The limit is exact.** Java allows one call less than the setting says.
- **A client limit covers local calls, too,** as in Java. A fallback does not count.
- **Cost with everything off:** interleaved with the S7 build, three runs each with 32 callers, the median fell from 68,900 to 63,500 calls per second. That includes S5a. Each call takes about 1.1 KB more, half of it from S5b. S5c has halved it.

## S5c: Protecting the provider

**Per service (SRV-04).** `[KeplerQueue(Max, Queue)]` and Java's `queueexecutorimpl` keys: at most `Max` calls run and `Queue` wait. Beyond that the service refuses with `RESOURCE_EXHAUSTED`. A waiting call whose budget ends leaves the queue without running.

- Java's `core` has no meaning for tasks and is ignored with a warning.
- Only the policy `ABORT` is kept. `DISCARD` and `DISCARDOLDEST` would drop calls without a reply (REL-001), and `CALLERRUNS` would run the service on the receive loop.

**Per caller (new, D8).** S4 shares the room for results by connection, one eighth each. That is too little for a healthy Java client and no obstacle for a peer with eight connections, as the [M1 notes](m1.md#known-limits-of-the-server) say. I would replace it with a **dynamic threshold**, for results and for requests:

> A caller, by IP address, may hold at most `α` times what is *free* right now.

With room `B` and `k` greedy callers, each settles at `αB / (1 + αk)`, and `B / (1 + αk)` always stays free. For `α = 4` and 256 MiB:

| Greedy callers | Each holds | Still free |
|---|---|---|
| 1 | 205 MiB (now: 32 MiB per connection) | 51 MiB |
| 2 | 114 MiB | 28 MiB |
| 8 | 31 MiB | 8 MiB |

Callers behind one NAT address share one allowance.

**HTTP tag filter (SRV-10)** becomes an example in the README, as the matrix says.

| # | Criterion | Checked by |
|---|---|---|
| S5c-1 | While one service is saturated, another on the same node refuses nothing | Fault injection |
| S5c-2 | Every request still gets exactly one reply, with queues, budgets and a stop at any moment | S4's property test, extended |
| S5c-3 | One caller with 100 connections that reads nothing costs another caller no 1 MiB result | Fault injection |
| S5c-4 | G6 still holds | `Kepler.Bench` |

**What differs from the plan**

- **A queue belongs to a name and version,** as in Java, and not to the class behind them.
- **Calls from the same node wait in it, too.** `Max` would not be the most calls that run otherwise. In Java, they pass it by.
- **`actived` means what it says.** In Java, it is inverted. An estate that has set it to `true` had no queues until now, and gets them with the port.
- **A single item may be larger than the share of its caller,** if that holds nothing else of the kind and there is room. A large result could otherwise never be sent.
- **A lone caller gets four fifths of the requests,** not all: 8,000 of 10,000.
- **A local call that finds the queue full** goes the way of a remote one: it is tried again later, or on another node.
- **The arguments of a call are not read before its turn,** so a waiting call holds them only as they were sent.
- **One caller can fill the queue of a service.** The share per caller applies to the node, not to each queue: a second share would need a number that nobody has measured yet.
- **The default of `max` does not follow `core`.** Java's is twice whatever `core` is set to.
- **The share is by the address as text.** An IPv6 host can have many addresses, and so many shares.
- **A call without a breaker costs less than in S5b:** 350 bytes, because it needs no trial, no closure and no second state machine. In alternating runs with 32 callers, the median is 6% below S7's, and 730 bytes for each call remain, mostly for budgets.

## Formal skeleton

- **Trace IDs.** `derive ∘ emit = id`: .NET emits 32 hex digits, which `derive` leaves alone. The other way round, `derive` is a function but not injective, because padding and hashing lose the original. That is why the tag keeps it.
- **Metrics are a monoid homomorphism** from call histories under concatenation to counts under addition. S7-3 tests exactly that.
- **Budgets form a meet-semilattice** under `min`. Down a call tree they can only fall.
- **Round robin is a bijection.** `n ↦ (n · s) mod W` permutes `ℤ_W` if and only if `gcd(s, W) = 1`, so every window of `W` calls is exactly fair. A step near `W / φ` also spreads the calls: neighbours in time go to different instances.
- **Failures in a row scale by themselves.** With failure rate `p`, the expected number of calls until `N` in a row is `(p⁻ᴺ − 1) / (1 − p)`. For `N = 5` that is 5 calls at 100%, 62 at 50%, and about 10 billion at 1%. A plain count per minute, as in Java, trips on any busy service instead.
- **Queue size is Little's law.** `Queue ≤ Max · budget / service time`. Anything longer only holds calls that will expire.

## Risks

| Assumption | Would be disproved by | Response |
|---|---|---|
| Java passes `traceparent` on (`service/imported/ImportedServiceFactory.java:151`, `connection/impl/DefaultServer.java:322`). **Confirmed** on JDK 8 and 17 by S7-1 | — | — |
| A legacy ID can be the parent of a .NET activity. **Probed on .NET 10** | **Confirmed** by S7-2 | — |
| Telemetry that nobody listens to is free. **Confirmed** for telemetry itself | S7-5 | — |
| Failures in a row work with many calls at once, where the order is that of completion | S5b-2 | A sliding window with a failure ratio. It needs two more settings |
| Provider budgets do not break callers that rely on work going on after their timeout | Users | A setting to turn budgets off |

A Java node with `headers.enabled=false` breaks a trace and drops budgets. .NET cannot repair that, and the README will say so.

## Out of scope

Exporters, dashboards and log formats. Adaptive or cluster-wide limits. Breakers based on latency. Hedged requests. OpenTelemetry baggage. Changes to the Java stack.

## Decisions

All accepted as recommended on 2026-12-23.

| # | Question | Recommendation | Alternative |
|---|---|---|---|
| **D4** | Kepler-Admin feeds (OBS-04): build now? | **No, leave the row open** (dropped by the user on 2026-12-26). This repository has only the client side, so nothing could prove that a feed is accepted, and S7's metrics cover the content | Build them against a fake Java receiver. Needs Java's admin classes mapped by hand. Worth it only if you run Kepler-Admin |
| **D7** | Telemetry through .NET's own types instead of an `ICallObserver` port? | **Yes.** Same decoupling, one layer less. Changes the PRD's port table | The port as planned, with one implementation |
| **D8** | Add the limit per caller, which Java does not have? | **Yes.** It removes two known limits of M1 | Raise the share per connection only. Several connections still defeat it |
| **D9** | Send time budgets by default? | **Yes,** with a setting to turn them off. Only .NET providers act on them, and the caller has given up by then | Off by default. Safest, but most nodes then never get it |

The breaker, the client limit, the queues and the fallback stay **off by default**, as D1 already decided.

## Housekeeping

- New README sections: observability, resilience settings, and what Java nodes must switch on.
- Reviews: the usual independent review for each slice, plus a security review for S5c.
