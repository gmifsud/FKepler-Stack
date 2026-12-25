---
title: Kepler context briefing
type: context-briefing
status: descriptive
date: 2026-12-23
revision: ddec6bf
tags: [kepler, dotnet-port, baseline]
---

# Context briefing: Kepler Java stack

The baseline for the [.NET port](spec.md): what exists at revision `ddec6bf`. Java paths are relative to `src/main/java/com/kepler/`; other paths are relative to the repository root. Module detail is in [architecture.md](../architecture.md), and defects are in the [audit](../audits/2026-12-20-backend-audit.md) and the [parity matrix](parity-matrix.md).

## Tech Stack

- **Framework:** Kepler `0.0.16.4-SNAPSHOT`, an RPC framework wired with Spring 4.2.4 XML
- **Language:** Java 8 bytecode. See the [JDK matrix](../build-and-run.md#verdict)
- **Database:** none. State lives in ZooKeeper 3.4.6 (registry, status, pushed configuration) and in optional local compensation files
- **Auth:** optional connect and access tokens in request headers, both off by default. ZooKeeper digest auth is supported but unused by the ACLs
- **Hosting:** any JVM process. No container image, CI or deployment pipeline is in the repository
- **Key dependencies:** Netty 4.0.36, ZooKeeper client 3.4.6, Jackson 2.4.2 (provided), AspectJ 1.8.9 (provided), vendored forks of Hessian 4.0.51 and Apache Commons

## Directory Structure

```text
pom.xml                         single Maven module
src/main/java/com/kepler/
  connection/  ack/             Netty server and client, frame codec, request correlation
  serial/  protocol/  generic/  payload formats, request/response model, untyped calls
  service/  invoker/  method/   export, import, client call chain, method lookup
  host/  router/                host table, tags, load balancing
  zookeeper/  config/           registry, dynamic configuration
  header/  trace/  token/       call metadata, tracing, tokens
  transaction/                  file-backed compensation
  admin/  quality/              metrics feeders for Kepler-Admin
  mock/ cache/ queue/ thread/ id/ extension/ annotation/ ...   one concern each
  com/caucho/**  org/apache/**  vendored forks (237 files; not Kepler code)
src/main/resources/kepler-*.xml one Spring module per area, rooted at kepler-server.xml
src/test/java/                  codec and ACK-path suites (27 tests)
docs/                           architecture, standards, ADRs, audit, testing, this port
```

First-party code is 352 Java files, about 23,000 lines.

## Architectural Patterns

The skill's headings are for web apps. Here they mean:

- **Routing:** host selection per call. The host table is filtered by tag, then a weighted random or round-robin choice is made (`host/impl/DefaultHostContext.java:131-149`, `router/routing/LoadBalance.java:53-66`)
- **Data fetching:** ZooKeeper watches, plus a full reconciliation every 10 s (`zookeeper/ZkContext.java:1088-1143`)
- **State management:** in-memory maps shared between Netty event loops and one worker pool, mostly without synchronisation. This is the main source of race defects
- **Component pattern:** one interface per extension point, `Chained*` composites, Spring XML wiring. A post-processor installs any bean that implements an extension's interface (`extension/impl/Extensions.java:33-44`)

**Coupling the port must not copy.** `ZkContext` combines the registry, reconciliation, configuration sync and status publishing in one class. ZooKeeper has no interface in front of it. The circuit breaker gets its timeout count from the metrics collector (`ack/impl/AckFuture.java:382-386`), so it depends on admin reporting being on.

## Data Model

| Entity | Key fields | Relationships |
|---|---|---|
| `Service` | name, version, catalog | Exact-match identity. Has many instances |
| `ServiceInstance` (`ZkSerial`) | service, version, catalog, host | One per service per node. Ephemeral-sequential ZooKeeper node |
| `ServerHost` | sid | Wraps one `DefaultHost` |
| `DefaultHost` | host, pid, port, tag, priority, token, name, group, location | Equality uses host, pid and port only |
| `Request` | service, method, types, args, ack, headers, serial | One per call. Fork/join creates several |
| `Response` | ack, value or throwable | Exactly zero or one per request today |
| `AckFuture` | ack, status, deadline | One per request, held in a per-channel table |
| Status node | sid, startup facts | One per node: `/kepler_status/<sid>` |
| Configuration node | sid, string map | One per node: `/kepler_configs/<sid>`. Also the push channel |
| Compensation record | uuid, bean and method, args, headers | One file per transaction |

```text
Service 1───* ServiceInstance *───1 ServerHost 1───1 DefaultHost
   │                                   │ sid
   │ 1                                 ├── 1 Status node
   * Request 1───1 AckFuture           └── 1 Configuration node
        └──0..1 Response               Channel 1───* AckFuture
```

## Conventions

1. **Configuration keys are lower-cased class names.** `com.kepler.connection.impl.defaultconnect.timeout` belongs to `DefaultConnect`. All 203 are in [configuration-keys.md](../configuration-keys.md)
2. **Optional features have an `.actived` or `.enabled` switch that defaults to false.** For example `com.kepler.invoker.impl.broadcastinvoker.actived`. Most are read once at start-up; the *Dyn* column in [configuration-keys.md](../configuration-keys.md) shows which
3. **Composites are named `Chained*` and defaults `Default*`.** For example `ChainedTokenContext` and `DefaultContext`
4. **Strategies are chosen by name.** `Routing`, `IDGenerator`, `Reject`, `Forker` and `Joiner` each expose `name()`
5. **Failures extend `KeplerException`,** with a local and a remote branch. Stack traces are suppressed by default (`KeplerException.java:12`, `:24-27`)

## Infrastructure Constraints

- **ZooKeeper must be up at start-up.** If it is down, the node waits forever (`zookeeper/ZkFactory.java:165-178`)
- **The registry payload is Hessian 1 with Java class names.** Any peer that joins must write those names exactly
- **Nothing is negotiated.** Frame width must match on both ends, and the caller's serialiser must be installed on the server, which answers in kind. Headers are sent only if the sender enables them, and are always read
- **JDK 16+ needs `--add-opens` with Spring older than 5.1.20** ([details](../build-and-run.md#runtime-flags))
- **There is no `LICENSE` file** in this repository. The Hessian fork carries its own Apache 1.1-style notice

## Integration Points

| Service | Purpose | Auth method |
|---|---|---|
| ZooKeeper | Discovery, status, configuration push | Optional digest. Every node is created with an open ACL (`zookeeper/ZkContext.java:225`, `:245`, `:340`) |
| Kepler peers | RPC over raw TCP | Optional tokens in headers. No TLS |
| Kepler-Admin (external) | Receives status, transfer and trace feeds at version `0.0.8`; pushes configuration | None beyond the two rows above |
| Host application | Spring XML or `boot/KeplerBoot.java`; servlet filter for HTTP tags | Not applicable |

## Warnings / Tech Debt

- **The peer chooses the class to instantiate.** Requests, responses, registry nodes and compensation files all deserialise unrestricted types (SEC-001)
- **One undecodable registry node stops the refresh of every service** in Java consumers (`zookeeper/ZkContext.java:1090-1107`). A faulty .NET payload would affect live Java nodes
- **`@Broadcast`, `@Async`, `@Compete` and `@Queue` do nothing** even when switched on. "Parity" needs a definition: see [the spec](spec.md#decisions-needed)
- **ACK timeouts often fire at twice the configured time** ([measured](../build-and-run.md#measured-behaviour-worth-knowing))
- **Server and registry code has no tests.** For those areas, the evidence is the code plus the live captures in this folder
- **Most first-party state is shared without synchronisation.** Copy the intent, not the structures
