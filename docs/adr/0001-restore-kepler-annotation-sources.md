---
title: "0001: Restore the kepler-annotation sources into this module"
type: adr
status: Accepted
date: 2026-12-20
accepted: 2026-12-21
rules: []
supersedes: null
tags: [adr, build, dependencies]
---

# 0001: Restore the kepler-annotation sources into this module

## Context

- The build did not resolve. `pom.xml` depended on `com.kepler:kepler-annotation:0.0.14`. That artefact is not on Maven Central (`maven-metadata.xml` returns 404), and the POM declares no other repository. No goal past dependency resolution could run, so there was no executable verification ([audit § Build and test determinism](../audits/2026-12-20-backend-audit.md#build-and-test-determinism), proposal P2 in [agent-engineering.md](../agent-engineering.md)).
- Commit `173f741` (2018-11-05) caused this. It moved 18 sources out of this repository into the separate `Kepler-Framework/Kepler-Annotation` repository (tag `0.0.14`) and added the dependency. The 18 sources are the 17 types in `com.kepler.annotation` and the enum `com.kepler.queue.QueuePolicy`. The artefact is not on Maven Central, and the POM declares no repository that serves it.
- The sources at `173f741^` match upstream tag `0.0.14` member for member. The only difference is explicit `java.lang.annotation` imports versus wildcard imports, which does not affect bytecode. `QueuePolicy.java` is byte-identical.
- Java code imports 16 of the 17 annotation types. `Trace` is referenced only as the AOP pointcut in the shipped `kepler-trace-delegate.xml:10`; `Rollback` is also a pointcut, in `kepler-transaction-delegate.xml:10`. The code reaches `QueuePolicy` through `Queue.policy().handler()` (`QueueExecutorImpl.java:80`). Removing any of these types breaks consumers.

## Decision

The types in `com.kepler.annotation` and `com.kepler.queue.QueuePolicy` are compiled from `src/main/java` in this module. `pom.xml` declares no `kepler-annotation` dependency. A reviewer can check this rule: the build resolves from Maven Central alone, with no manual `install:install-file` and no extra repository.

## Alternatives considered

| Option | Why not chosen |
|---|---|
| Install the jar into a developer's `~/.m2` | Not reproducible; works only on machines prepared by hand |
| Declare a repository that serves it (JitPack, GitHub Packages) | Adds a third-party build-time trust dependency for 18 trivial files. JitPack is outside this environment's network allowlist. GitHub Packages needs credentials even for public reads. |
| Maven multi-module (`kepler-annotation` as a sibling module) | Keeps a separate artefact but needs a `pom`-packaged aggregator at the root, which means moving all of `src/` into a child module. That is a large restructure for no current consumer need. |
| Re-create the annotations from their usages | Risks member, default or retention mismatches that would break binary compatibility for consumer code |
| Vendor the upstream repository's copy | Same content, but this repository's own history is the authoritative provenance and needs no extra licence analysis |

## Consequences

- **Positive:** a clean checkout builds with stock Maven. FQCNs, members, defaults and `RUNTIME` retention are unchanged, so consumer code compiled against `kepler-annotation:0.0.14` stays binary-compatible. This restores the layout from before `173f741`.
- **Negative or cost:**
  - `kepler-all.jar` now contains `com.kepler.annotation.*` and `com.kepler.queue.QueuePolicy` itself. A consumer that also puts `kepler-annotation:0.0.14` on its classpath gets duplicate, identical classes; the first one on the classpath wins, which is harmless while they stay identical. Consumers that only need the annotations, the reason the split was made, must depend on the whole `kepler-all` artefact again.
  - Any later change to these types must be made here. The upstream repository is no longer the source.
- **Licensing:** neither this repository nor the upstream repository contains a licence file. The restored sources come from this repository's own history, so they carry whatever terms apply to the rest of the codebase.
- **Verification:**
  - `mvn -B -DskipTests verify` with an empty `-Dmaven.repo.local` compiles 589 sources and builds `kepler-all.jar`, which contains 17 `com/kepler/annotation/*.class` files and `com/kepler/queue/QueuePolicy.class`.
  - Negative control: the previous POM, run against the same repository, fails with `Could not find artifact com.kepler:kepler-annotation:jar:0.0.14`.
