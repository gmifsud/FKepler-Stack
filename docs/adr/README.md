---
title: Architecture decision records
type: adr-index
status: accepted
accepted: 2026-12-20
tags: [adr, decisions, kepler]
---

# Architecture decision records

Record a significant decision that later work must not silently undo: a security model, a wire-protocol change, a dependency strategy, or an exception to a rule in [standards.md](../standards.md). Routine choices don't need an ADR.

## Convention

- **File name:** `NNNN-kebab-title.md`, numbered from `0001`. Never renumber or reuse a number.
- **Starting point:** copy [template.md](template.md).
- **Status:** one of `Proposed`, `Accepted`, `Superseded by NNNN`, `Deprecated`. To supersede a decision, add a new ADR and update the old one's status. Don't rewrite the old ADR's decision.
- **Content:** record only real decisions, made when they are made. Don't reconstruct past decisions after the fact.
- **Index:** add a row below whenever you add an ADR.

## Index

| ADR | Title | Status | Date |
|---|---|---|---|
| [0001](0001-restore-kepler-annotation-sources.md) | Restore the kepler-annotation sources into this module | Accepted | 2026-12-21 |
| [0002](0002-dotnet-port-architecture.md) | Port Kepler to .NET as a hexagonal, wire-compatible library | Accepted | 2026-12-23 |
| [0003](0003-jdk16-without-add-opens.md) | Run on JDK 16+ without `--add-opens` | Accepted | 2026-12-23 |
| [0004](0004-expected-failures-at-debug-level.md) | The .NET port logs expected failures at debug level | Accepted | 2026-12-23 |
| [0005](0005-callers-get-codes-not-exceptions.md) | Java callers get a declared exception or a stable code, nothing else | Accepted | 2026-12-30 |

The next expected ADRs are the deserialisation allow-list model (SEC-001) and the ZooKeeper ACL model (SEC-003) for the Java stack, written when that work is scoped. ADR 0002 covers both for the .NET port. Both trade off wire compatibility and operational cost.
