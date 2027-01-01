---
title: Parity matrix
type: parity-matrix
status: accepted
date: 2026-12-23
revision: ddec6bf
tags: [kepler, dotnet-port, parity]
---

# Parity matrix

Every capability of the Java stack, and what the .NET port does with it. The [spec](spec.md) defines the slices (S0–S9) and the decisions. Java paths are relative to `src/main/java/com/kepler/`.

**IDs are stable.** Never renumber or reuse one. A row is done when a passing .NET test names its ID.

| Disposition | Meaning |
|---|---|
| **Keep** | Same observable behaviour |
| **Fix** | Java's behaviour is a defect or contradicts its own documentation. The port does what was intended |
| **Enhance** | Keep the behaviour and add something |
| **Drop** | Not ported, with a reason |
| **External** | Lives outside this repository |
| **Later candidate** | Not in Java and not planned yet |

**On** is Java's default. *M* marks behaviour I measured on live nodes. Everything else comes from reading the code.

## Contract and invocation

| ID | Capability | Java today | On | Port | Slice |
|---|---|---|---|---|---|
| KP-INV-01 | Typed client proxy | CGLIB proxy per interface (`service/imported/ImportedServiceFactory.java:124-155`) | Yes | **Keep**, with `DispatchProxy` | S3 |
| KP-INV-02 | Service identity | Exact match on name, version, catalog (`service/Service.java:43-79`) | Yes | **Keep** | S1 |
| KP-INV-03 | Synchronous call | Caller blocks (`connection/impl/DefaultConnect.java:443`) | Yes | **Enhance:** `Task`-based. No blocking API | S3 |
| KP-INV-04 | Asynchronous call | `Future` return types work. `AsyncContext` needs a switch. `@Async` is inert (`invoker/async/AsyncInvoker.java:37`, `:84`) | Part | **Fix:** every call is a `Task` with a `CancellationToken`. A `[KeplerOneWay]` operation returns once the frame is handed to the connection | S3 |
| KP-INV-05 | In-process short-circuit | Skips the network when the service is local, but only after routing found a remote host (`invoker/impl/ActualInvoker.java:119-127`) | Yes | **Fix:** no remote host needed. Same deadline, context and failures as for remote calls. As in Java, nothing is copied, and credentials and reject rules do not apply. A call that wants a tag which the node lacks goes to the network | S4 |
| KP-INV-06 | Fork/join | One request per tag, results merged. The branch counter is racy, so it can hang (`invoker/forkjoin/impl/ForkJoinInvoker.java:273-313`) | No | **Fix:** structured `Task.WhenAll` with one overall deadline | S9 |
| KP-INV-07 | `@Broadcast` | Inert: calls one host *M*. The lookup compares `Method` with `MethodInfo` (`invoker/impl/BroadcastInvoker.java:80`, `:106`) | No | **Fix:** calls every matching host ([decision D1](spec.md#decisions-needed)) | S9 |
| KP-INV-08 | `@Compete` | Inert (`invoker/impl/CompeteInvoker.java:86`, `:112`) | No | **Fix:** first success wins and the rest are cancelled. Idempotent operations only | S9 |
| KP-INV-09 | Generic calls, client | Calls without DTO classes (`generic/reflect/impl/DefaultService.java:66-84`) | Yes | **Keep** | S3 |
| KP-INV-10 | Generic calls, server | `@Generic` methods accept them, with 18 convertors (`generic/reflect/analyse/impl/DefaultAnalyser.java:159-177`) | Yes | **Keep** the opt-in. Convert to declared parameter types, with no "first element of a list" coercion | S8 |
| KP-INV-11 | Result cache | Count-based, zero-argument methods only. Its documented key is never read (`cache/impl/DefaultContext.java:57`) | No | **Drop:** use `HybridCache` in the application | — |
| KP-INV-12 | Mock fallback | Answers routing failures from a mocker (`invoker/impl/ActualInvoker.java:129-132`) | No | **Keep** as a local implementation of the contract, for calls that nobody can have run | S5 |
| KP-INV-13 | Forced degradation | Always answers from the mocker (`invoker/impl/DemoteInvoker.java:49-61`) | No | **Keep**, same implementation as KP-INV-12. Without one, the call fails | S5 |
| KP-INV-14 | Method overloads | Resolved from argument types (`method/impl/ActualMethods.java:52-58`) | Yes | **Keep.** Ambiguous overloads fail at start-up | S4 |
| KP-INV-15 | Client-side validation | `RequestValidation` beans, JSR-303 optional (`protocol/validation/ChainedValidation.java:48-55`) | No | **Keep** as a validator port with a DataAnnotations adapter | S8 |

## Wire format

| ID | Capability | Java today | On | Port | Slice |
|---|---|---|---|---|---|
| KP-WIRE-01 | Length-prefixed frames | 4 bytes by default (`connection/codec/CodecHeader.java:20`) | Yes | **Keep**, 4 bytes only | S3 |
| KP-WIRE-02 | Hessian 1 | Default serial (`serial/SerialID.java:13-20`, `serial/hessian/Hessian1Serial.java:29-35`) | Yes | **Keep** | S1 |
| KP-WIRE-03 | Hessian 2 | By name (`serial/hessian/Hessian2Serial.java:22-24`) | No | **Keep** | S1 |
| KP-WIRE-04 | JSON | List and set results fail in Java clients *M* (`protocol/impl/JacksonInner.java:71-75`) | No | **Drop:** no node is known to use it, and every Java node reads Hessian. A Java caller set to `jackson` gets no reply from a .NET provider, whose log says `There is no payload format 2`. The [design](plan-s8.md#s8c-json-only-if-needed) is kept | — |
| KP-WIRE-05 | Generic serial 10 | Broken | No | **Drop** | — |
| KP-WIRE-06 | `float` parameter | Times out *M* (`serial/hessian/HessianSerial.java:392-398`) | — | **Fix:** the client sends the type name `java.lang.Float`, which Java providers accept *M*. The server accepts both names (S4) | S1 |
| KP-WIRE-07 | `char` parameter | `NoSuchMethodException` *M* | — | **Fix** on the server (S4). Java providers still refuse it, with a clear error *M* | S1 |
| KP-WIRE-08 | Boxed `Byte`, `Short`, `Float` results on Hessian 1 | `ClassCastException` *M* | — | **Fix:** decode into the declared return type | S1 |
| KP-WIRE-09 | Null `Float` or `Byte` argument | `NullPointerException` *M* (`serial/hessian/HessianSerial.java:197-199`) | — | **Fix** | S1 |
| KP-WIRE-10 | `LocalDateTime` | Fixed +8 offset. Shrinks fractions a thousandfold *M* (`com/caucho/hessian/io/LocalDateTimeDeserializer.java:57-58`) | — | **Fix** the read. Keep +8 on the wire. Refuse to send Java a fraction with negative epoch milliseconds | S1 |
| KP-WIRE-11 | More than 15 arguments | Corrupts the request (`serial/hessian/HessianSerial.java:434-438`) | — | **Fix:** reject at registration | S1 |
| KP-WIRE-12 | Type resolution | Any class the peer names (`serial/hessian/HessianSerial.java:507-512`) | — | **Fix:** registered types only (SEC-001) | S1 |
| KP-WIRE-13 | Frame limit | 2 GB (`connection/impl/DefaultServer.java:80`) | — | **Fix:** 16 MiB default, configurable (NET-001). An oversized request closes the connection, because its ACK cannot be read | S3 |
| KP-WIRE-14 | Request IDs | Counter or 12-byte GUID (`id/impl/IncrGenerator.java:16-26`) | Yes | **Keep** the counter. **Drop** the GUID form, because IDs only need to be unique per connection | S3 |

## Registry and discovery

| ID | Capability | Java today | On | Port | Slice |
|---|---|---|---|---|---|
| KP-REG-01 | Publish instances | Ephemeral-sequential node (`zookeeper/ZkContext.java:331-344`) | Yes | **Keep** | S2 |
| KP-REG-02 | Subscribe | Watches plus a 10 s reconciliation (`zookeeper/ZkContext.java:1088-1143`) | Yes | **Keep** | S2 |
| KP-REG-03 | Undecodable node | Stops the refresh of every service (`zookeeper/ZkContext.java:1090-1107`) | — | **Fix:** skip that node, count it, keep going | S2 |
| KP-REG-04 | Session expiry | Sleeps 180 s before the first retry (`zookeeper/ZkFactory.java:34`, `:111-116`) | — | **Fix:** retry at once, then back off with jitter | S2 |
| KP-REG-05 | ZooKeeper down at start-up | Waits forever (`zookeeper/ZkFactory.java:165-178`) | — | **Fix:** configurable: fail after a timeout, or start and keep retrying | S2 |
| KP-REG-06 | ZooKeeper down at run time | Keeps the last known hosts (`zookeeper/ZkFactory.java:128-130`) | Yes | **Keep** | S2 |
| KP-REG-07 | Parent creation race | Fails start-up, or skips the status node with only a warning (`zookeeper/ZkContext.java:226-233`, `:401-403`) | — | **Fix:** "already exists" is success | S2 |
| KP-REG-08 | Advertised address | Falls back to `localhost` (`host/impl/ServerHost.java:105-114`) | — | **Fix:** refuse to publish loopback unless told to | S2 |
| KP-REG-09 | Host identity | host, pid and port. A restarted container can evict itself (`host/impl/DefaultHost.java:117-128`) | — | **Fix:** .NET compares `sid` too. It publishes a `pid` that is unique per process start, which protects Java clients | S2 |
| KP-REG-10 | ACLs | World-writable (`zookeeper/ZkContext.java:340`) | — | **Fix:** creator-write, world-read on the node's own data. Shared parents stay open while Java nodes use them ([ADR 0002](../adr/0002-dotnet-port-architecture.md#exceptions-to-standards), [D6](spec.md#decisions-needed)) | S2 |
| KP-REG-11 | Export and import switches | Per profile (`zookeeper/ZkContext.java:92-101`) | Yes | **Keep** | S2 |
| KP-REG-12 | Un-export at run time | Exists, has no callers, and returns after a reset (`zookeeper/ZkContext.java:326-329`) | No | **Fix:** `WithdrawAsync` | S2 |
| KP-REG-13 | Aliases and multi-version export | Alias plus two versions fails at start-up (`service/exported/ExportedDiscovery.java:90-109`) | Yes | **Fix** | S4 |
| KP-REG-14 | Host blocklist | IP list on the client (`service/blocker/HostBlocker.java:22-31`) | No | **Keep**, exact match, no regex | S5 |
| KP-REG-15 | Instance on the same machine | Connects to `localhost` instead of the published address (`connection/impl/DefaultConnect.java:101`, `:301`) | Yes | **Enhance:** the published address first, and `localhost` if nobody answers there. So a provider that listens on its published address only is found, too, and address rules see the same caller as before | S3 |

## Routing and resilience

| ID | Capability | Java today | On | Port | Slice |
|---|---|---|---|---|---|
| KP-RES-01 | Weighted random | Weight = host priority (`router/routing/LoadBalance.java:46-66`) | Yes | **Keep.** All weights zero: choose uniformly | S3 |
| KP-RES-02 | Weighted round robin | From the 27th default-weight host on, none gets traffic (`router/routing/RoundRobinLoadBalance.java:26-28`) | No | **Fix:** a 64-bit counter per service and tag, off by default as in Java | S5 |
| KP-RES-03 | Tag routing | Ordered preference, then untagged hosts (`host/impl/DefaultHosts.java:178-186`, `host/impl/DefaultHostContext.java:131-149`) | Yes | **Keep** the order: matching tag, else untagged, else fail. The setting `host.tag` counts without `headers.enabled`, which Java clients need. **Fix** hosts published with several tags | S3 |
| KP-RES-04 | Location weight | Adds a per-location weight (`router/routing/LoadBalance.java:46-50`) | No | **Keep** | S5 |
| KP-RES-05 | Pin a call to one instance | Thread-local. The next routed call consumes it, whichever service that is (`router/filter/sid/SIDSelector.java:27-43`) | No | **Fix:** an option on the call | S5 |
| KP-RES-06 | Routing retry | Every 500 ms for 3 s, only before anything was sent (`invoker/impl/ActualInvoker.java:117-154`) | Yes | **Keep.** After a write, retry only if the [failure model](spec.md#failure-model) marks the code safe, or the outcome is `DEADLINE_EXCEEDED` or `CONNECTION_LOST` and the operation is marked idempotent | S3 |
| KP-RES-07 | ACK timeout | 60 s. Fires at up to twice the time *M* (`ack/impl/AckFuture.java:397`) | Yes | **Fix:** one absolute deadline | S3 |
| KP-RES-08 | Deadline propagation | Absolute client clock. No reply when expired (`connection/impl/DefaultServer.java:309-312`) | No | **Enhance:** also send the remaining budget, take the minimum on nested calls, and reply. S4 already checks the incoming deadline and replies | S5 |
| KP-RES-09 | Circuit breaking | Never trips above a threshold of 1 unless admin reporting is on. No half-open state (`ack/impl/AckTimeOutImpl.java:49-87`) | No | **Fix:** own counters, closed, open and half-open | S5 |
| KP-RES-10 | Client throttle | Concurrency cap, off by one, ignores async (`invoker/impl/MainInvoker.java:94-106`) | No | **Fix:** the permit covers the whole call | S5 |
| KP-RES-11 | Reconnect | Fixed 5 s, one host at a time (`connection/impl/DefaultConnects.java:25`) | Yes | **Enhance:** exponential backoff with jitter, hosts in parallel | S3 |
| KP-RES-12 | Dead connections | No heartbeat. Pending calls wait for their timeout (`connection/impl/DefaultConnect.java:406-410`) | — | **Fix:** TCP keepalive, and pending calls fail when the channel closes (REL-001) | S3 |
| KP-RES-13 | Header isolation | Headers leak into later calls on the same thread (`service/imported/ImportedServiceFactory.java:151-155`) | — | **Fix:** an immutable context per call | S3 |
| KP-RES-14 | Quiet exceptions | Marked exceptions are not logged or counted as failures (`service/impl/QuietExceptions.java:103-116`) | Yes | **Keep** as an "expected failure" marker | S7 |

## Server

| ID | Capability | Java today | On | Port | Slice |
|---|---|---|---|---|---|
| KP-SRV-01 | Always reply | Decode, reject, token and deadline failures get no reply (`connection/impl/DefaultServer.java:344-354`) | — | **Fix:** one reply for every request whose ACK can be read (REL-001) | S4 |
| KP-SRV-02 | Failure mapping | Sends the root cause, so a declared exception with a cause is lost *M* (`service/exported/DefaultContext.java:185-208`) | Yes | **Fix:** send the declared exception, and codes for the rest (ERR-002) | S4 |
| KP-SRV-03 | Worker isolation | User code runs on the I/O thread when the pool is full (`thread/ThreadFactory.java:65`) | — | **Fix:** never on the I/O loop of a connection. A bounded number at once, else reply `RESOURCE_EXHAUSTED`. Services must be asynchronous, because they share the thread pool of the process | S4 |
| KP-SRV-04 | Per-service pools (`@Queue`) | Inert: the guard is inverted (`queue/impl/QueueExecutorImpl.java:76`, `:87`) | No | **Fix:** per-service concurrency and queue limits ([D1](spec.md#decisions-needed)) | S5 |
| KP-SRV-05 | Connection limit | Unlimited by default, and admits one fewer than configured (`connection/impl/ResourceHandler.java:25`, `:31`) | No | **Fix:** finite default, plus caps on the bytes that arrive, are worked on and wait to be sent, and on the time that a frame takes to arrive (NET-001) | S4 |
| KP-SRV-06 | Port scan | Tries 1,000 ports from 9876, with a check-then-bind race (`host/impl/ServerHost.java:124-134`) | Yes | **Fix:** bind, then publish the bound port | S4 |
| KP-SRV-07 | Start-up order | Bind, register, publish (`zookeeper/ZkContext.java:347-357`) | Yes | **Keep.** Publishes once the whole host has started | S4 |
| KP-SRV-08 | Shutdown | Weight to 0, wait 500 ms, interrupt running calls. Only under `Start` (`main/impl/Start.java:169-191`) | Part | **Enhance:** withdraw, keep accepting for a grace period while clients notice, then refuse, drain to a deadline and close. In every host | S4 |
| KP-SRV-09 | Start-up hook, PID file, plugin XML scan | `Prepare`, `StartPID`, `Start` (JDK 8 only *M*) | Yes | **Drop:** the .NET generic host and the process manager cover these | — |
| KP-SRV-10 | HTTP tag filter | Servlet filter (`connection/http/TagFilter.java:46-53`) | No | **Keep** as a small ASP.NET Core middleware sample, not a package | S5 |

## Access control

| ID | Capability | Java today | On | Port | Slice |
|---|---|---|---|---|---|
| KP-SEC-01 | Access token | Checked after decoding. If the check is on but no token is configured, a request without one passes (`token/impl/AccessTokenContext.java:51-65`) | No | **Fix:** checked before arguments are materialised, constant-time, a missing token is refused (SEC-002) | S4 |
| KP-SEC-02 | Connect token | Published in the registry, so it proves only registry access (`token/impl/ConnectTokenContext.java:29-41`) | No | **Keep** for calling Java providers. A .NET provider publishes one only if asked (SEC-004) | S4 |
| KP-SEC-03 | Reject rules | By service, by reverse-DNS name, or both (`connection/reject/AddressReject.java:35-41`) | No | **Fix:** node-wide IP or CIDR rules on connect, and per-service rules after the scan | S4 |
| KP-SEC-04 | Published configuration | Includes tokens, the ZooKeeper credential and every JVM property (`config/PropertiesUtils.java:104`, `:335-339`). The status node has the command line, with every secret in it (`admin/status/impl/StatusStartup.java:61`) | Yes | **Fix:** allow-listed keys only (SEC-004) | S6 |
| KP-SEC-05 | Transport encryption | None | — | **Later candidate:** see [spec § Not in scope](spec.md#not-in-scope) | — |

## Configuration

| ID | Capability | Java today | On | Port | Slice |
|---|---|---|---|---|---|
| KP-CFG-01 | Key names | 203 lower-cased Java names ([list](../configuration-keys.md)) | Yes | **Keep** the names of every key the port honours. Unknown Kepler keys log a warning | S0 |
| KP-CFG-02 | Layered sources | Seven levels | Yes | **Keep** through `IConfiguration`. Reads `.conf` files. **Stricter:** a missing file, unless it is optional, or a malformed `\u` escape stops the start. Java logs it and starts with what it has read | S0 |
| KP-CFG-03 | Profiles | `<profile>.<key>`, then `<key>` (`config/PropertiesUtils.java:257-259`) | No | **Keep**, case-insensitive | S0 |
| KP-CFG-04 | Runtime push | Per-node merge through ZooKeeper (`config/impl/DefaultConfig.java:127-135`) | Yes | **Enhance:** validate the whole push, then apply all of it or none | S6 |
| KP-CFG-05 | Push persistence | Off. Writes every JVM property to the file (`config/PropertiesUtils.java:208-229`) | No | **Drop:** configuration belongs to the deployment | — |
| KP-CFG-06 | Empty value | Counts as set, so an empty number throws (`config/PropertiesUtils.java:242-244`) | — | **Fix:** empty means unset for numbers and booleans. A boolean other than `true` or `false` is an error, where Java reads it as false | S0 |

## Observability and admin

| ID | Capability | Java today | On | Port | Slice |
|---|---|---|---|---|---|
| KP-OBS-01 | Trace propagation | Flat `trace` ID. No parent links. Removed by nodes with tracing off (`header/impl/TraceProcessor.java:45-67`) | No | **Enhance:** W3C `traceparent` with `ActivitySource`, plus the legacy headers. Never strip | S7 |
| KP-OBS-02 | Call metrics | Count, errors, timeouts, time per host pair. `max` holds the sum (`admin/transfer/impl/DefaultTransfer.java:138-145`) | No | **Fix**, as `Meter` instruments | S7 |
| KP-OBS-03 | Node metrics | GC, memory, threads, queue waits (`admin/status/impl/StatusGC.java:53-64`) | No | **Enhance:** the .NET runtime meters, plus Kepler's queue, pending and undecodable counts | S7 |
| KP-OBS-04 | Kepler-Admin feeds | Three feeder services at version `0.0.8` (`admin/status/Feeder.java:13-23`) | No | **Drop:** nobody is known to run Kepler-Admin, its receiving side is not here to test against, and KP-OBS-01 to 03 cover the content ([D4](plan-s7-s5.md#decisions)) | — |
| KP-OBS-05 | Status and configuration nodes | One per node (`zookeeper/ZkContext.java:221-255`) | Yes | **Keep**, with KP-SEC-04 applied | S6 |
| KP-OBS-06 | Rankings, trends, dashboards | Not in this repository (`README.md` diagrams) | — | **External:** any OpenTelemetry backend | — |

## Compensation

| ID | Capability | Java today | On | Port | Slice |
|---|---|---|---|---|---|
| KP-TXN-01 | `@Rollback` compensation | Persist, call, delete. On failure, run the compensating method until it succeeds (`transaction/impl/DefaultTransaction.java:116-138`, `:229-253`) | No | **Fix:** at-least-once with a bounded retry. Record the outcome, so a finished call is never compensated (REL-002) | S9 |
| KP-TXN-02 | File store | Default serial, no version, not atomic (`transaction/impl/FilePersistent.java:74-90`) | No | **Fix:** versioned, atomic. **Java's files are not readable:** drain them before migrating | S9 |

## Extension points

| ID | Capability | Java today | On | Port | Slice |
|---|---|---|---|---|---|
| KP-EXT-01 | Pluggable strategies | 18 registered extensions over 17 interfaces, installed by a Spring post-processor (`extension/impl/Extensions.java:33-44`) | Yes | **Keep** the capability through DI registration. Add a port when a slice needs it | S2 |

## Totals

Rows are counted by their first disposition.

| Keep | Fix | Enhance | Drop | External | Later candidate | Total |
|---|---|---|---|---|---|---|
| 30 | 42 | 8 | 6 | 1 | 1 | 88 |
