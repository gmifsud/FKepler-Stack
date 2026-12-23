---
title: "0002: Port Kepler to .NET as a hexagonal, wire-compatible library"
type: adr
status: Accepted
date: 2026-12-23
accepted: 2026-12-23
rules: [SEC-001, SEC-002, SEC-003, SEC-004, NET-001, REL-001, ERR-002]
supersedes: null
tags: [adr, dotnet-port]
---

# 0002: Port Kepler to .NET as a hexagonal, wire-compatible library

## Context

The [PRD](../dotnet-port/spec.md) asks for a .NET library with at least the Java stack's capabilities. Three facts shape it:

- Java nodes identify types by Java class name, on the wire and in ZooKeeper. They cannot be changed as part of this work.
- Java couples its logic to its technology. `zookeeper/ZkContext.java` holds the registry, reconciliation, configuration and status together, and the circuit breaker depends on the metrics collector (`ack/impl/AckFuture.java:382-386`). Neither can be tested alone.
- Java has known violations of all ten accepted [standards](../standards.md). A line-by-line port would copy them.

Throwaway probes showed that .NET 10 can interoperate in both directions.

## Decision

1. **Ports and adapters.** `Kepler.Core` holds the domain and the ports, and references only the .NET base library. An architecture test enforces this.
2. **The Java wire and registry formats are adapters.** Java names are mapping data in the service catalogue, never domain types.
3. **Two-pass decoding.** Scan the envelope without creating objects, authenticate, then materialise arguments into registered types only.
4. **Parity means intended behaviour.** Each deviation from actual Java behaviour is a *Fix* row in the [parity matrix](../dotnet-port/parity-matrix.md).
5. **New failures carry a stable code** in an extra `code` field on `com.kepler.KeplerRemoteException`.
6. **Target `net10.0`,** in `dotnet/` in this repository.

## Exceptions to standards

Each configurable exception is logged at start-up when active.

| Rule | Exception | Default | Why | Ends when |
|---|---|---|---|---|
| SEC-003 | Persistent parent nodes grant everyone create, read and delete. The node's own data nodes stay creator-write, world-read | **On.** A setting restricts them | Java nodes connect without a credential and must add and remove their children. ZooKeeper checks both rights on the parent | No Java provider is left on that root path. For the status and configuration parents: no Java node of any kind, because consumers write there too |
| SEC-003 | A node's own data uses an open ACL | Off | For an estate with no ZooKeeper credential yet | A credential is configured |
| SEC-004 | A provider may publish its connect token in the registry | Off | Java clients read the token from there | The service has no Java clients, or uses access tokens |
| SEC-002 | The envelope scan runs before authentication. It creates no service objects, and it is bounded in depth and size | Always | The format puts the service name after the arguments | The wire format changes |
| ERR-002 | A declared exception travels as itself, without a code. Its stack trace is empty | Always | It is part of the service contract, and Java clients catch it by type | — |

This ADR takes the place of the separate SEC-001 and SEC-003 decisions that the [index](README.md) expects, **for the .NET port only**. The Java stack still needs its own.

## Alternatives considered

| Option | Why not chosen |
|---|---|
| Line-by-line translation | Copies the races, the unrestricted deserialisation and the coupling. Also raises the licence question for the vendored forks |
| Run the Java library on .NET with IKVM | Keeps every defect, and gives .NET callers a Java API. Not tried |
| gRPC with a Java gateway | The better choice if interoperability is not needed (PRD decision D2). With it, every Java service needs a gateway |
| One project with folders for layers | Fewer projects, but nothing stops an inward dependency except review |
| A port for each of Java's 17 extension interfaces | Most have one implementation. Ports are added when a slice needs one |

## Consequences

- **Positive:** the domain is testable without sockets, ZooKeeper or sleeping. Each ageing dependency can be replaced alone. The standards hold from the first slice.
- **Cost:** mapping code between Java names and .NET types, and a purpose-built Hessian codec to maintain.
- **Wire compatibility:** unchanged for Java peers. Java decoders ignore the `code` field; I checked this on Hessian 1 and 2.
- **Operations:** .NET nodes need a ZooKeeper credential. A tool that edits their nodes, such as Kepler-Admin's configuration push, must authenticate with it.
- **Verification:** the architecture test, the contract suites and the four-way interop suite in the PRD.
