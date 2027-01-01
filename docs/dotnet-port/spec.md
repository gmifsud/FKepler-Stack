---
title: "PRD: Kepler for .NET"
type: prd
status: accepted (S0 to S9, S8 without JSON)
accepted: 2026-12-23
date: 2026-12-23
baseline: ddec6bf
decision: adr/0002
tags: [kepler, dotnet-port, prd, spec]
---

# PRD: Kepler for .NET

**Status:** signed off for slices S0 to S4, and for [S7 and S5](plan-s7-s5.md), on 2026-12-23. [S8](plan-s8.md) followed on 2026-12-24, without JSON. [S6](plan-s6.md) followed on 2026-12-25. [S9](plan-s9.md) followed on the same day. See [Sign-off](#sign-off).

| Read | For |
|---|---|
| [Context briefing](context-briefing.md) | What the Java stack is |
| [Parity matrix](parity-matrix.md) | All 88 capabilities and what happens to each |
| [Wire and registry contract](wire-contract.md) | What Java peers send and accept |
| [Golden vectors](golden-vectors.txt) | 24 payloads captured from live Java nodes |
| [Build and run](../build-and-run.md) | The compiled Java baseline |

## Problem

Kepler's Java stack compiles and runs, but only comfortably on JDK 8. Its transport, registry client and serialiser are unmaintained versions, it deserialises any class a peer names, and several advertised features do nothing. .NET services cannot take part at all.

**Objective:** a .NET library with at least the working and intended capabilities of the Java stack, which can join an existing Kepler estate without changes to the Java nodes.

**Why interoperability is required** (decision D2). Without it this would be a new RPC framework, and gRPC would be the better answer. With it, services can move to .NET one at a time. It is feasible: throwaway .NET 10 probes have already called a live Java provider and served an unmodified Java consumer, both discovered through ZooKeeper.

## Goals and success criteria

| # | Goal | Measured by |
|---|---|---|
| G1 | Interoperate with unmodified Java nodes | All four client and server pairings match the oracle's table of expected results, on Hessian 1 and 2. The table is case × pairing, and it lists the cases Java itself fails, such as `char`. Generic calls **to** a .NET server join the table in S8 |
| G2 | Parity | Every Keep, Fix and Enhance row in the matrix has a passing test that names its ID. **Reached on 2026-12-26,** after S9, when JSON (WIRE-04) and the Kepler-Admin feeds (OBS-04) were dropped |
| G3 | No silent failures | A property test finds no request with a readable ACK that gets zero or two replies |
| G4 | Safe by default | Every rule in [standards.md](../standards.md) that applies to the slices delivered has a passing test |
| G5 | Replaceable edges | An architecture test proves the core references only the .NET base library |
| G6 | No performance regression | On the same machine, throughput and p99 latency are no worse than Java's, within a stated tolerance. [performance.md](performance.md) fixes the workload, the tolerance and the Java baseline |

### Not in scope

- Kepler-Admin, its dashboards and its database. They are external.
- Porting the vendored Hessian and Commons sources. The codec is written from the grammar and the captured bytes.
- Spring XML compatibility.
- TLS, native AOT, source-generated proxies, other registries and other transports. The ports leave room for them, and **nothing is built for them now**.

## Constraints

- **.NET 10**, the current long-term support release. SDK 10.0.116 is already verified in this environment.
- The wire and registry contracts are fixed by the Java nodes.
- Where Java compatibility and a security rule conflict, the secure behaviour is the default. The Java-compatible one is opt-in and logged at start-up. The only departures from this are the ones listed in [ADR 0002](../adr/0002-dotnet-port-architecture.md#exceptions-to-standards), where the secure default would break live Java nodes.
- Runtime dependencies: `Medallion.ZooKeeperNetEx` and `Microsoft.Extensions.*`. Everything else comes from the base library.

## Architecture

### Tourist map

```text
       DRIVING ADAPTERS                    CORE                       DRIVEN ADAPTERS
                                 (base library only)
  typed proxy ──────────┐   ┌──────────────────────────────┐   ┌── ZooKeeper registry
  generic client ───────┼─▶ │ ICallInvoker                 │ ─▶├── socket transport
                        │   │   routing · deadline · retry │   ├── Hessian 1/2 codec
  socket server ────────┼─▶ │ IRequestDispatcher           │   ├── JSON codec
                        │   │   auth · limits · dispatch   │   ├── telemetry
  .NET generic host ────┘   │ service catalogue            │   ├── configuration push
                            └──────────────────────────────┘   └── compensation store
```

**Dependency rule:** Adapter → Port → Domain. The core never names a socket, ZooKeeper, Hessian or a DI container. There is one permitted reference between adapters: `Kepler.ZooKeeper` uses `Kepler.Hessian` as a value-codec library, because registry nodes are bare Hessian 1 objects. The architecture test encodes exactly this.

### Domain

| Type | Responsibility |
|---|---|
| `ServiceKey` | Name, version, catalog. Exact equality |
| `Instance` | Identity (`sid`, host, port), tags, weight, location |
| `Invocation`, `Outcome` | One call, and its value or `Failure` |
| `CallContext` | Immutable headers, deadline, tag, pinned instance |
| `ServiceCatalogue` | Registered contracts: operations, parameter types, Java names. **It is also the allow-list for SEC-001** |
| `InstanceTable` | Per-instance state: waiting, active, suspended |
| `PendingCalls` | Correlation of ACK to waiting call, per channel |
| `Router`, `Breaker`, `Limiter`, `RetryPolicy` | Pure policies. They take the clock and the random source as arguments |

### Ports

Names are in domain vocabulary, and no adapter type appears in a signature.

| Port | Side | Purpose | First adapter |
|---|---|---|---|
| `ICallInvoker` | Driving | Invoke an operation | Proxy, generic client |
| `IServiceRegistry` | Driven | Publish, withdraw, observe instances | ZooKeeper |
| `IChannelFactory`, `IChannel` | Driven | Connect; send a frame; receive frames; report closure | Sockets with `System.IO.Pipelines` |
| `IChannelListenerFactory`, `IChannelListener` | Driven | Take an address; accept channels | Sockets |
| `IPayloadCodec` | Driven | Scan an envelope, materialise arguments, write a message. Chosen by serial ID | Hessian |
| `IConnectionObserver`, `IServerObserver` | Driven | Told about connections to providers, and about what goes wrong while serving | Log |
| `IContractObserver` | Driven | Told where a result does not fit its contract | Log and metrics |
| `INodeBoard` | Driven | Show what this node is and how it is configured, and take changes | ZooKeeper |
| `IRequestValidator` | Driven | Say which rules the arguments of a call break | DataAnnotations |
| `ICompensationStore` (S9) | Driven | Durable compensation records | File |

`TimeProvider` is the clock port. It is in the base library and has a test double.

**A port is added in the slice that needs it, not before.** Dispatching a request, the life cycle of a node and credentials turned out to need none: each has one implementation, in the core or in the hosting project. Telemetry needs none either: `ActivitySource` and `Meter` in the base library already are one ([D7](plan-s7-s5.md#decisions)). The Java stack has 17 extension interfaces, and most have one implementation.

### Projects

```text
dotnet/
  src/Kepler.Core                  domain and ports
  src/Kepler.Hessian               codec adapter
  src/Kepler.Sockets               transport adapter
  src/Kepler.ZooKeeper             registry and configuration adapter
  src/Kepler.Hosting               attributes scan, DI, options, telemetry
  test/Kepler.Core.Tests           unit tests with fakes, architecture test
  test/Kepler.Contract.Tests       one suite per port, run against the fake and the real adapter
  test/Kepler.Interop.Tests        .NET against live Java nodes
  bench/Kepler.Bench               the workload of performance.md for .NET
  oracle/                          the Java side of the interop tests
```

JSON, DataAnnotations and the compensation store become projects only if they bring a dependency.

### How a call flows

1. The proxy builds an `Invocation` and an immutable `CallContext`. The deadline is fixed here, once.
2. Interceptors run in a fixed order: telemetry, forced fallback, limiter, retry, breaker, routing.
3. The router picks an active instance. The channel registers the call in `PendingCalls`, then writes.
4. The reply, the deadline, cancellation or channel closure completes the call. The first one wins.

### How a request is served

1. **On connect:** address rules and the connection limit. An oversized frame closes the connection and is logged and counted. **It cannot be answered,** because the ACK is the last field of a request.
2. **Scan** the envelope without creating service objects: headers, service, method, type names, ACK. See the [two-pass design](wire-contract.md#2-hessian-envelope-serials-0-and-1).
3. From here on, the server always replies. If the node already works on as many requests as it may, it replies `RESOURCE_EXHAUSTED`. S5 adds limits per service.
4. Check service-level reject rules, credentials and deadline, then find the operation.
5. **Materialise** the arguments into the operation's own parameter types. Validate, invoke and reply.

### Failure model

One closed set of codes, carried in the `code` field that Java peers ignore.

| Code | Raised when | Safe to retry |
|---|---|---|
| `UNAVAILABLE` | No instance, or draining | Yes |
| `RESOURCE_EXHAUSTED` | Limiter or full queue. A request over the frame limit, checked by the client before it is sent | Yes, after a delay, unless the request is too large |
| `DEADLINE_EXCEEDED` | Deadline passed on either side | Only if idempotent |
| `CANCELLED` | Caller cancelled | No |
| `UNAUTHENTICATED` | Missing or wrong credential | No |
| `PERMISSION_DENIED` | Refused by a reject rule | No |
| `NOT_FOUND` | Unknown service or operation | No |
| `INVALID_ARGUMENT` | Undecodable or invalid arguments | No |
| `CONNECTION_LOST` | Channel closed after the write | Only if idempotent |
| `INTERNAL` | Undeclared exception in the service, or a result that cannot be encoded or exceeds the frame limit | No |

"Yes" means the code proves the operation did not run, so a retry is safe even though the request was sent. Java servers send no code, so an error reply from one is never retried.

Declared exceptions are not codes. They travel as themselves, under their registered Java name.

### Formal skeleton

These structures drive the tests. They are not decoration.

- **`PendingCalls` is a partial function** `AckId ⇀ Waiter`. Each waiter is a flat partial order: `Pending` below four unordered terminal states, `Replied`, `Expired`, `Cancelled` and `Lost`. A single compare-and-swap moves it up, and terminal states absorb. Java lacked this property, which is how a late timeout could overwrite a reply (since fixed in `ddec6bf`). The timeout that fires late is a separate fault, a strict `>` on elapsed time, and one absolute deadline fixes it.
- **Interceptors form a monoid** under composition. A handler is `Invocation → Task<Outcome>`, an interceptor is an endomorphism `Handler → Handler`, and the identity is pass-through. Composition is associative but not commutative, so the order is part of the contract. For example, the limiter sits outside retry, so one logical call holds one permit.
- **Reconciliation is a keyed set difference:** add `S′∖S`, remove `S∖S′`, update where the content differs. It must be idempotent. Decoding each node is an applicative traversal that collects errors. Java's version is monadic: the first error aborts everything (KP-REG-03).
- **The codec is a retraction:** `decode ∘ encode = id` on the representable values. Dates carry milliseconds, so finer ticks are outside that set, and Hessian 2 turns `-0.0` into `0.0` as Java does. Property tests draw from this set. `encode ∘ decode = id` holds only for canonical bytes, so tests compare values except for vectors known to be canonical.
- **Round-robin starvation is an image argument.** Java's cursor is `n & 127`, so any host whose weight interval starts at 128 or later is unreachable. With weight 5, that is host 27 onwards.
- **Pool starvation is a cycle in the wait-for graph.** Java handlers and reply decoding share one pool, so a nested call can wait for a thread that only its own reply would free. The port completes replies on the receive loop and never blocks a thread.

## Configuration

The port honours Java's key names (KP-CFG-01), so both stacks can read the same `kepler.conf`. Idiomatic options map onto the same settings.

```csharp
[KeplerService("oracle.EchoService", Version = "1.2.3", Catalog = "cat")]
public interface IEchoService
{
    Task<string> EchoAsync(string value, CancellationToken cancellationToken = default);
}

builder.Services.AddKepler(kepler => kepler
    .UseZooKeeper("zk1:2181")
    .Serve<IEchoService, EchoService>()
    .AddClient<IInventoryService>());
```

By default `EchoAsync` maps to the Java method `echo`. An attribute overrides the name.

## Enhancements over Java

Ranked by value against cost. Each is a row in the matrix.

1. **Every request whose ACK can be read gets a reply, and failures carry a stable code** (KP-SRV-01, KP-SRV-02).
2. **Typed, allow-listed decoding after authentication** (KP-WIRE-12, KP-SEC-01).
3. **Finite limits and real back-pressure** on frames, connections, queues and buffered bytes (KP-WIRE-13, KP-SRV-03, KP-SRV-05).
4. **`Task`, cancellation and one absolute deadline** throughout (KP-INV-03, KP-RES-07, KP-RES-08).
5. **Graceful drain** in every host (KP-SRV-08).
6. **OpenTelemetry-compatible traces and metrics** (KP-OBS-01 to 03).
7. **Backoff with jitter, and a breaker that recovers through half-open** (KP-RES-09, KP-RES-11).

## Build plan

Data layer first, as you prefer. **Sign-off covers S0 to S9, apart from S8c.** **M1 is interoperability, not parity.** Parity needs S5 to S9 as well, and dropping any row from them is your decision.

| Slice | Delivers | Exit test |
|---|---|---|
| **S0** Oracle. **Done** | Solution skeleton. The Java oracle, in `dotnet/oracle`. Workload and Java performance baseline. `.conf` reader with profiles | Java to Java matches the expected-result table from one command. The architecture test fails on a planted violation |
| **S1** Codec. **Done** | Hessian 1 and 2, two-pass envelope, service catalogue, limits | All Hessian vectors decode, except the registry node (S2) and the arguments of generic calls (S8), which are only scanned. Random representable values survive Java round trips, except those the contract lists as Java faults, such as `LocalDateTime` fractions. Unregistered types are refused. The scanner survives fuzzing, and never allocates from a length the peer declared |
| **S2** Registry. **Done** | Publish, observe, reconcile, recover | A real Java reader decodes our nodes. A garbage node affects only itself. Session expiry recovers |
| **S3** Client. **Done** | Framing, channels, pending calls, routing with tags, proxy, generic client | The .NET client matches the table against a Java provider. An untagged call never reaches a tagged provider. Killing the provider fails its calls at once |
| **S4** Server. **Done** | Dispatch, auth, limits, failure mapping, drain | An unmodified Java client matches the table against .NET. A rolling stop under load causes no failed Java call |
| **M1** | **Four-way interop. First usable release, and the re-planning point** | G1, G3, G4, G5 and G6 |
| **S5a** Routing and deadlines. **Done** | [Plan](plan-s7-s5.md#s5a-routing-and-deadlines) | An operation two hops away is cancelled when the budget ends |
| **S5b** Protecting the caller. **Done** | [Plan](plan-s7-s5.md#s5b-protecting-the-caller) | A hung provider stops getting calls, and recovers |
| **S5c** Protecting the provider. **Done** | [Plan](plan-s7-s5.md#s5c-protecting-the-provider) | A saturated service and a greedy caller cost nobody else a call |
| **S6a** Status and configuration nodes. **Done** | [Plan](plan-s6.md#s6a-status-and-configuration-nodes) | A Java reader decodes both, and neither has a secret |
| **S6b** Push. **Done** | [Plan](plan-s6.md#s6b-push) | A bad push changes nothing |
| **S6c** Sender. **Done** | [Plan](plan-s6.md#s6c-sender-if-you-have-none) | It says whether a push was applied or refused |
| **S7** Observability. **Done** | [Plan](plan-s7-s5.md#s7-observability). Came before S5 | One trace spans Java, .NET and Java |
| **S8a** Generic server. **Done** | [Plan](plan-s8.md#s8a-generic-server) | The generic rows of the table pass for all pairings |
| **S8b** Validation. **Done** | [Plan](plan-s8.md#s8b-validation) | Invalid arguments never leave a validating caller, and never reach a validating service |
| S8c JSON. **Dropped** | [Plan](plan-s8.md#s8c-json-only-if-needed), kept in case a node turns out to use it | — |
| **S9a** Fork/join and broadcast. **Done** | [Plan](plan-s9.md#s9a-all-of-them) | A missing tag or instance is a failure, never a result with a gap |
| **S9b** Compensation. **Done** | [Plan](plan-s9.md#s9b-compensation) | After `kill -9` at any point: a call whose success the application has seen is never undone, and any whose success is not on the disk is undone at least once |
| **S9c** Compete. **Done** | [Plan](plan-s9.md#s9c-the-fastest) | One slow instance does not slow down the call |

Each slice is test-first, reviewed independently and pushed separately.

### Test strategy

| Level | Runs against | Proves |
|---|---|---|
| Unit | Domain with fakes and a fake clock | Policies and state machines. No I/O, no sleeping |
| Contract | The same suite on each fake and its real adapter | The fakes tell the truth |
| Interop | Live Java nodes on JDK 8, then 17 | The wire contract |
| Property | Random values and interleavings | Codec retraction, exactly one reply |

## Risks

| Risk | Likelihood | Impact | Response |
|---|---|---|---|
| Deployed Java nodes differ from this revision | Medium | High | Compare class names with a live registry before the first shared deployment |
| A bad .NET node stops discovery in Java consumers | Low | **High** | A Java reader decodes every payload in S2. Trial on a separate root path first |
| `Medallion.ZooKeeperNetEx` may not be maintained: its author keeps it only for `DistributedLock.ZooKeeper`, and is [not in a position to maintain a ZooKeeper client](https://github.com/madelson/DistributedLock/issues/156#issuecomment-1987296491) | High | Medium | Version 1.0.0, of 2026-12-21, is its first stable release. It is the last source of `ZooKeeperNetEx`, from February 2020, with one fault corrected. That source has a few small changes since 3.4.12.4, the last release, such as stricter checks of paths. None of them is known to affect Kepler. It works on .NET 10 against ZooKeeper 3.4.6. **On Linux, the original drops a healthy connection,** above all when two messages arrive at once: `SocketContext.GetResult` takes a completed receive without data for a reset, but .NET on Linux also completes a receive of zero bytes when the data has already been read. `ZooKeeperClientTests` guards against its return. A connection that really breaks takes 1 to 2 s to come back if there is one ZooKeeper address, and up to 1 s if there are several (measured on 2026-12-30). The registry's own retry after 0.1 s waits for that. The licence is Apache 2.0, so we can fork the package. It also sits behind `IServiceRegistry`, so it can be replaced alone |
| No maintained .NET Hessian library was found | Certain | Medium | Purpose-built codec, tested against Java in both directions |
| Licence is unclear: this repository has no `LICENSE` file | Certain | High if published | Fine for internal work. Settle it before publishing packages ([D5](#decisions-needed)) |
| Users rely on a Java defect | Low | Medium | Every deviation is a **Fix** row, and the [M1 notes](m1.md) list the ones that matter |
| Scope: 88 rows | Medium | Medium | M1 is usable alone. Re-plan S5 to S9 there, with any dropped row put to you |
| Java payloads over the 16 MiB frame limit stop working against .NET | Low | High for those services | The limit is configurable. Measure real payload sizes before moving a service |
| Java still creates world-writable nodes, so a hostile peer on the ZooKeeper network can forge or delete registrations | Medium | High | Cannot be fixed from .NET alone. Restrict network access until the Java nodes are gone and the parent ACLs have been restricted, including on parents that already exist ([D6](#decisions-needed)) |

## Decisions needed

D1 to D4 were accepted on 2026-12-23. D6 was built as recommended. D5 is open. D7 to D9 are in the [plan for S7 and S5](plan-s7-s5.md#decisions). D10 to D13 were accepted on 2026-12-24. They are in the [plan for S8](plan-s8.md#decisions). D14 to D17 were accepted on 2026-12-25. They are in the [plan for S6](plan-s6.md#decisions). D18 to D21 were accepted on the same day. They are in the [plan for S9](plan-s9.md#decisions).

| # | Question | Recommendation | Alternative |
|---|---|---|---|
| **D1** | Does parity mean Java's *intended* or *actual* behaviour? `@Broadcast`, `@Async`, `@Compete` and `@Queue` do nothing today | **Intended**, off by default. Anyone who used the annotation wanted the feature, and off-by-default matches Java's own switches | Actual: leave them out. Less work in S5 and S9, but the port ships dead features or silently drops them |
| **D2** | Must .NET nodes interoperate with live Java nodes? | **Yes.** It is the main reason to port rather than adopt gRPC | No: drop Hessian and the Java registry format. S1 and S2 shrink sharply, but then compare with gRPC first |
| **D3** | Where does the code live? | **`dotnet/` in this repository.** It shares the vectors, the oracle and the standards | A new repository: cleaner history, but the contract is then split in two |
| **D4** | Is Kepler-Admin still in use? | **No feeds** ([accepted](plan-s7-s5.md#decisions), row dropped on 2026-12-26) | If it is, I need its source or a running instance |
| **D5** | Will packages be published outside your organisation? | Assume not until the licence is settled | — |
| **D6** | Which ZooKeeper credential do .NET nodes use, and what happens without one? | **A digest credential** through Java's existing `zkfactory.auth` key. Without one, a node refuses to publish unless open ACLs are switched on explicitly. Shared parent nodes are open by default, with a setting to restrict them once no Java provider is left. For the status and configuration parents, that means no Java node of any kind | Open ACLs by default, as Java does. Simpler, but breaks SEC-003 |

D5 can wait.

## Sign-off

The sign-off accepts [ADR 0002](../adr/0002-dotnet-port-architecture.md), decisions D1 to D3 as recommended, and slices S0 to S4.

| Item | State |
|---|---|
| PRD, S0 to S4 | Signed off by the user, 2026-12-23 |
| ADR 0002 | Accepted, 2026-12-23 |
| [S7, then S5](plan-s7-s5.md) | Signed off by the user, 2026-12-23 |
| [S8](plan-s8.md) | S8a and S8b signed off by the user, 2026-12-24. S8c dropped by the user, 2026-12-26 |
| [S6](plan-s6.md) | Signed off by the user, 2026-12-25 |
| [S9](plan-s9.md) | Signed off by the user, 2026-12-25 |
| [Pilot](plan-pilot.md) | P1 to P3 signed off by the user, 2026-12-26, and built |
| WIRE-04 and OBS-04 | Dropped from the [matrix](parity-matrix.md) by the user, 2026-12-26 |
