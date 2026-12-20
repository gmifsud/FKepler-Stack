---
title: Kepler architecture
type: architecture
status: descriptive (observed at revision 3633dde; not normative)
date: 2026-12-20
tags: [architecture, kepler, rpc]
---

# Kepler architecture

This document describes the architecture as it is implemented at revision `3633dde`. It records what the code does; it does not set requirements for how the code must change. Paths are relative to `src/main/java/com/kepler/` unless stated otherwise.

## Purpose

Kepler is a Java 8 distributed-service (RPC) framework. Services are exported and imported through Spring, and the framework keeps its code out of your services by proxying them transparently. It provides service registration and discovery through ZooKeeper, load balancing, fork/join and async invocation, mocking, per-service configuration profiles, and runtime status reporting to an external admin and monitoring service (Kepler-Admin; see [README.md](../README.md)).

## Stack

| Concern | Choice | Source |
|---|---|---|
| Language and build | Java 1.8, Maven, single module `com.kepler:kepler-all` | [pom.xml](../pom.xml) |
| Transport | Netty 4.0.x over TCP, length-prefixed frames | `connection/impl/DefaultServer.java`, `connection/impl/DefaultConnect.java` |
| Registry | ZooKeeper 3.4.x | `zookeeper/ZkContext.java` |
| Serialisation | Hessian 1 and 2 (vendored fork), Jackson (provided scope) | `serial/hessian/*`, `protocol/impl/Jackson*` |
| Wiring | Spring XML (`kepler-*.xml`), with an optional Spring Boot initialiser | [src/main/resources](../src/main/resources), `boot/KeplerBoot.java` |
| Vendored third-party forks | Hessian and Burlap (`com/caucho/**`), Commons Lang, IO and Collections (`org/apache/**`), roughly 237 files | Excluded from comment translation review and from this map |

## Module map

| Package | Responsibility | Representative paths | Extension points |
|---|---|---|---|
| `connection` | Netty server and client, frame codec, connection rejection | `connection/impl/DefaultServer.java`, `connection/impl/DefaultConnect.java`, `connection/codec/{Encoder,Decoder}.java` | `Reject` |
| `ack` | Request/response correlation, timeouts, circuit breaking | `ack/impl/AckFuture.java`, `ack/impl/AckTimeOutImpl.java` | `AckTimeOut` |
| `serial` | Serialisation strategy selection and the Hessian envelope | `serial/hessian/HessianSerial.java` | `SerialInput`, `SerialOutput` |
| `protocol` | Request and response models, one factory per serial, JSR-303 validation | `protocol/RequestFactory.java`, `protocol/impl/*` | `RequestFactory`, `RequestProcessor`, `RequestValidation` |
| `service.exported` / `service.imported` | Server-side service registry; client CGLIB proxies (`FactoryBean`) | `service/exported/DefaultContext.java`, `service/imported/ImportedServiceFactory.java` | `Exported`, `Imported`, `ImportedListener` |
| `invoker` | Client invocation chain: throttling, routing, retry, async, fork/join | `invoker/impl/{MainInvoker,ActualInvoker}.java`, `invoker/forkjoin/*` | `Invoker`, `InvokerProcessor`, `Forker`, `Joiner` |
| `router`, `host` | Host model and registry, load balancing, SID filtering | `host/impl/DefaultHostContext.java`, `router/routing/*` | `Routing`, `LoadBalance`, `HostFilter` |
| `zookeeper` | Export and import nodes, status and config nodes, refresh | `zookeeper/ZkContext.java` | none |
| `config` | Static and dynamic configuration, profiles | `config/PropertiesUtils.java`, `config/Profile.java`, `config/impl/DefaultConfig.java` | `ConfigParser`, `@Config` setters |
| `header`, `trace`, `token` | Per-call headers, trace and span propagation, connect and access tokens | `header/impl/*`, `trace/Trace.java`, `token/impl/*` | `HeadersProcessor`, `TokenContext` |
| `transaction` | Persist, invoke and roll back failed calls (file-backed) | `transaction/impl/{DefaultTransaction,FilePersistent}.java` | `Persistent` |
| `generic` | Untyped and reflective invocation, type conversion | `generic/reflect/convert/impl/*` | `Convertor` |
| `admin` | Status, transfer and trace collection for Kepler-Admin | `admin/status/*`, `admin/transfer/*` | `Status`, `Feeder` |
| `mock`, `cache`, `queue`, `quality`, `thread`, `id`, `method`, `extension` | Mocking and fallback, result cache, server-side queueing, in-flight counters, thread pools, request IDs, method metadata, extension installation | the package of the same name | the interfaces in each package |

**Recurring pattern:** each extension point is an interface. Implementations are combined by a `Chained*` composite (for example `ChainedTokenContext`, `ChainedProcessor`, `ChainedImported`) and wired in a dedicated `kepler-<area>.xml`.

## Boot sequence

1. **Optional:** the host application registers `boot/KeplerBoot.java`, which copies the Spring `Environment` into `PropertiesUtils`. It is not auto-registered: there is no `META-INF/spring.factories`.
2. `config/PropertiesUtils.java` loads `classpath:kepler.conf`, `kepler.version` and `kepler.dynamic`. Each path can be overridden with the `-Dconf`, `-Dversion` and `-Ddynamic` system properties. Keys are lowercased.
3. The Spring XML root is `src/main/resources/kepler-server.xml`, which imports `kepler-core.xml`. `kepler-core.xml` imports 31 area modules.
4. `DefaultServer.init` binds Netty on the server host port.
5. `DefaultConnect.init` starts the reconnect threads, and ZooKeeper connects.
6. Services are exported, then published to ZooKeeper after `ContextRefreshedEvent` (`ZkContext.java:347-357`).
7. Imported proxies subscribe through `ImportedServiceFactory`, and the PID file is written.

## Invocation path (client to server)

1. `ImportedServiceFactory` (CGLIB intercept) builds the `Request`: headers, serial ID and validation.
2. `MainInvoker` applies the throttling gate, then delegates to `ActualInvoker`.
3. `ActualInvoker` routes through `DefaultHostContext` → `Routings` → `LoadBalance`. The default load balancer is random.
4. Optionally the call short-circuits to an in-process exported service. Otherwise `ChannelContext` returns `DefaultConnect.InvokerHandler`.
5. `DefaultConnect.invoke` encodes the request, registers an `AckFuture` and writes it to the channel (`DefaultConnect.java:431-444`).
6. `DefaultServer.ExportedHandler` decodes the request, checks reject rules and tokens, queues it, then calls `ExportedContext.get(service).invoke` (`DefaultServer.java:305-363`).
7. The response is encoded. The client decodes it, looks up the ACK and wakes the waiting thread (`DefaultConnect.java:453-461`).

## Configuration model

- **Keys:** the fully qualified class name in lower case, then `.`, then the field name, for example `com.kepler.connection.impl.defaultconnect.timeout`.
- **Defaults:** set inline as `PropertiesUtils.get(key, default)` static fields in each class. The code is the authority for defaults.
- **Profiles:** when `com.kepler.config.profile.enabled=true`, `PropertiesUtils.profile` resolves `<profile>.<key>` first, then falls back to `<key>` (`config/Profile.java`).
- **Dynamic configuration:** values pushed through the ZooKeeper config node are applied and persisted at runtime (`ZkContext.java:856-906`, `DefaultConfig.java:127-134`).
- **[`kepler.readme`](../src/main/resources/kepler.readme):** a hand-written key catalogue. No code loads it.
  - **Reconciled on 2026-12-20 (P5):** `defaultconnect.timeout` (now `5000`), `actualinvoker.interval` (`500`), `actualinvoker.timeout` (`3000`), and the routing key (now `defaulthostcontext.routing=default`).
  - **Still drifted:** each key below was checked against the code on 2026-12-20. The code is the authority.

  | `kepler.readme` line | Problem | Actual key or default in code |
  |---|---|---|
  | 3 `ack.impl.acktimer.executor` | Class does not exist | Unknown; `AckTimeOutImpl` is the nearest class. Not traced. |
  | 7 `defaultconnect.max_frame_length` | Wrong field name | `com.kepler.connection.impl.defaultconnect.fragement` (sic), `Integer.MAX_VALUE` (`DefaultConnect.java:84`) |
  | 11 `defaultserver.max_frame_length` | Wrong field name | `com.kepler.connection.impl.defaultserver.fragment`, `Integer.MAX_VALUE` (`DefaultServer.java:80`) |
  | 16 `host.impl.segmentlocks.locks` | Class does not exist | Unknown. Not traced. |
  | 26 `serverhost.priority=1` | Wrong class and default | `com.kepler.host.host.priority`, default `5`, capped at `10` (`host/Host.java:14-19`) |
  | 43, 45 `invoker.impl.thresholdinvoker.*` | Class does not exist | Throttling now lives in `MainInvoker`. Keys not traced. |
  | 48 `main.impl.start.xml` | No matching key found in `Start.java` | Unknown |
  | 55 `serial.impl.hessianserialfactory.buffer` | Class does not exist | Unknown; Hessian buffers are configured per serial class. Not traced. |
  | 58, 59 `threadfactory.max=100`, `core=25` | Defaults differ | `core = max(cores × 2, 16)`, `max = core × 2` (`thread/ThreadFactory.java`) |
  | 61 `threadfactory.interval` | Key not found | `threadfactory.shutdown_interval`, `1000` (`thread/ThreadFactory.java:37`) |
  | 65-69 `service.zookeeper.*` | Package moved | Now `com.kepler.zookeeper.*`, for example `com.kepler.zookeeper.zkfactory.host` (`zookeeper/ZkFactory.java:22`). The `zkroadmapimpl` and `zkconnection` keys were not traced. |

  Correcting these entries is proposal P7, not yet accepted.

## Comments that contradict the code

The translators found these places where the original Chinese comment disagrees with the code. Each was translated faithfully, apart from the two exceptions noted. The code is the source of truth.

| Location | Comment says | Code does |
|---|---|---|
| `transaction/impl/FilePersistent.java:44` | "Default maximum timeout" | Declares the persistence directory (`DIR`) |
| `zookeeper/ZkFactoryConfig.java:40` | Skips the update if the requested version is lower | Resets only when the versions are equal |
| `trace/impl/DefaultCauses.java:26` | "at most 30" | `Math.max(..., 30)` makes 30 the minimum |
| `zookeeper/ZkContext.java:436`, `:445` | "whether exported" | Returns true when *not* yet exported. Reworded to neutral |
| `service/InstanceBlocker.java:14` | "false means do not connect" | Callers skip connecting when `blocked()` is **true** |
| `method/impl/ActualMethods.java:92` | "same parameter types" | Compares the parameter *count*. Comment corrected to match the code |
| `generic/reflect/analyse/impl/DefaultAnalyser.java:145` vs `:156` | Contradictory "post-proxy" / "pre-proxy" | Left as written. Unresolved |
| `config/PropertiesUtils.java:172` | "intersection or full merge" | `true` selects `merge2all`, the reverse of the wording |

## Known risks

See the [backend audit](audits/2026-12-20-backend-audit.md). It covers pre-authentication deserialisation, world-writable ZooKeeper ACLs, unbounded frames, the ACK-table race and silent request failures.
