---
title: "0003: Run on JDK 16+ without --add-opens"
type: adr
status: Accepted
date: 2026-12-23
accepted: 2026-12-23
rules: []
supersedes: null
tags: [adr, jdk, serialisation]
---

# 0003: Run on JDK 16+ without --add-opens

> **Amended 2026-12-23, after acceptance.** Testing and review found defects in the accepted form. Decision 2 now replaces the property in place, where it first dropped it, and applies only to Jackson older than 2.9. Decision 4 is new. Decisions 1 and 3 are unchanged.

## Context

JDK 16+ denies `setAccessible` on JDK internals by default (JEP 396). Three independent accesses stopped a node, each hiding the next:

| Order | Access | Trigger |
|---|---|---|
| 1 | `StackTraceElement()`, a private constructor added in JDK 9 | Hessian fork: `StackTraceElementDeserializer`, in the static initialiser of `ContextSerializerFactory`. Exceptions had the same problem in `ThrowableSerializer` |
| 2 | `Throwable.setCause`, package-private | Jackson up to at least 2.7.9 (2.8.11 works; versions between were not tested), building the reader for `JacksonResponse` |
| 3 | `ClassLoader.defineClass`, protected | Spring's CGLIB up to at least 5.1.0 (5.1.20 works; versions between were not tested), building a client proxy in `ImportedServiceFactory` |

Two of these accesses had no purpose:

- Hessian's `UnsafeSerializer` and `UnsafeDeserializer` read and write by memory offset. They called `setAccessible` and never used the result.
- Jackson opens `setCause`, then replaces the `cause` property with one that calls the public `initCause` (`BeanDeserializerFactory.buildThrowableDeserializer`).

## Decision

1. Hessian handles exceptions and stack frames through its `Unsafe` path, as it already does for ordinary beans, and that path does not call `setAccessible`. `com.caucho.hessian.unsafe=false` still selects the reflective path.
2. With Jackson older than 2.9, `JacksonSerial.prepare` registers `ThrowableSetters`, which replaces the `setCause` property with `initCause` before Jackson opens it. It does so in place, as those versions do, and only for a property named `cause`, the only one that they replace. Later versions work without help and are not modified.
3. The client proxy stays on Spring's CGLIB. On JDK 16+ the application supplies Spring 5.1.20 or later, or keeps the flag.
4. The client proxy of an interface answers `equals`, `hashCode` and `toString` itself, with the results `Object` gives. Through `invokeSuper`, CGLIB would define a helper class in `java.lang`, which JDK 16+ refuses (seen with Spring 5.1.20 and 5.3.39).

## Alternatives considered

| Option | Why not chosen |
|---|---|
| Upgrade Jackson | Jackson is `provided`, so the version in `pom.xml` does not reach a deployed node. Every consumer would have to upgrade. Applications can still use a newer version |
| Custom JSON (de)serialiser for `Throwable` | It would have to reproduce Jackson's format for every exception subclass |
| `@JsonIgnore` or visibility mix-in on `Throwable` | `@JsonIgnore` removes the whole `cause` property, which changes the JSON. A subclass with its own `@JsonAutoDetect` overrides a visibility mix-in |
| Bind `setCause` to `initCause` under any property name | Tried. `initCause` throws if the constructor has already set a cause, and annotations on a renamed getter are lost, so exceptions that decode today would change |
| Drop the `setCause` property | Tried. Jackson then adds `cause` as the last property, so an exception written as a JSON array (`@JsonFormat(shape = ARRAY)`) no longer decodes |
| Modify every Jackson version | Tried. 2.13.5 and later add `cause` last instead of in place, so an exception written as a JSON array that accepts a cause but does not write one decoded with its values shifted |
| Require `--add-opens` | Leaves the defect in place and gives every node an extra deployment step |
| Replace CGLIB with `java.lang.reflect.Proxy` | It wraps undeclared checked exceptions in `UndeclaredThrowableException`, which callers would notice, and it cannot proxy classes. It remains the option if Spring 4 must run on JDK 16+ without a flag |

## Consequences

- Positive: nodes run on JDK 17 and 21 without flags on Spring 5.1.20 or later. `BigInteger` and `SQLException` now cross Hessian on those JDKs.
- Compatibility: the wire format is unchanged. On JDK 8, 45 Hessian and Jackson payloads were byte-identical before and after. On 17 and 21, only payloads that previously failed to encode differ. Old and new nodes on JDK 8 and 21 call each other in both directions.
- Limit: a few unusual exception classes still need a flag, `List.of(…)` still fails over Hessian, and importing `kepler-trace-delegate.xml` or `kepler-transaction-delegate.xml` needs the flag if an aspect of the application matches an imported interface. See [build-and-run.md](../build-and-run.md#runtime-flags).
- Cost: more of the Hessian fork depends on `sun.misc.Unsafe`, whose memory access is deprecated for removal (JEP 471). Ordinary beans already depended on it. A JDK that removes it needs a new approach for the whole fork.
- Compatibility with stock Jackson: 222 decoding cases (22 exception classes) gave the same result with and without this change wherever stock Jackson decodes, on JDK 21 with 13 versions from 2.4.2 to 2.18.2, with and without the flag. On JDK 8 `Throwable` has no `setCause`, so the class does nothing there.
- Verification: `mvn -B verify` on JDK 17 or later, with no `argLine`. `CODEC-009` and `CODEC-011` pin the failure format; `CODEC-008`, `CODEC-010`, `CODEC-012` and `CODEC-013` pin causes and stack traces. To check another Jackson version, add `-Dmaven.project.jackson.version=<version>`. With 2.13.5 and 2.18.2 `CODEC-012` fails, because those versions ignore a renamed cause themselves, and `CODEC-013` is skipped. `CODEC-014` pins which versions are modified. To check the Spring minimum, add `-Dmaven.project.spring.version=<version>`: `PROXY-001` and `PROXY-002` fail if a version that should work does not.
