---
title: "0005: Java callers get a declared exception or a stable code, nothing else"
type: adr
status: Accepted
date: 2026-12-30
accepted: 2026-12-30
rules: [ERR-002, ERR-001]
supersedes: null
tags: [adr, errors, wire-format]
---

# 0005: Java callers get a declared exception or a stable code, nothing else

## Context

A Java provider sent failures to its callers with stack traces, causes, internal types and internal messages. That broke ERR-002 on every serialisation ([audit issue 9](../audits/2026-12-20-backend-audit.md#further-issues-ordered)). It also sent the *root cause* of a failure, so a declared exception that had a cause never arrived.

Six paths lead to a reply: a service method, a generic call, a mocked service, argument validation, an unknown service, and a result that cannot be encoded. Only the first passed through any filter.

The .NET port already follows ERR-002 ([ADR 0002](0002-dotnet-port-architecture.md)). Java callers of a .NET provider therefore already handle its replies.

## Decision

**A caller gets one of two things.** `failure/RemoteFailures` decides which.

1. **An exception that belongs to the service's contract travels as itself.** It keeps its type, message and own fields. It loses its stack trace, cause, suppressed exceptions and every field that leads to an exception or a stack frame, at any depth. It also loses a message that is the text of its cause, and the reference that an inner class has to its service. One of Kepler's own exceptions loses its code, which came from another node.
2. **Everything else becomes a Kepler exception with a safe message and a code** from the [failure model](../dotnet-port/spec.md#failure-model): `INTERNAL`, `NOT_FOUND` or `INVALID_ARGUMENT`. The code travels in the field `code` of the four types that carry one: `KeplerRemoteException`, `KeplerRoutingException`, `KeplerValidateException` and `KeplerGenericException`.

An exception belongs to the contract if the interface's method declares it or a superclass of it, or if it is marked with `@QuietMethod` or `@QuietThrowable`. Callers match quiet exceptions by type, so those types were always part of the contract.

**What the service itself throws decides.** Only the wrappers of reflection, `Future` and proxies are looked through (`InvocationTargetException`, `ExecutionException`, `CompletionException`, `UndeclaredThrowableException`). A service that wraps a declared exception in an undeclared one has thrown an undeclared one. So has one that returns a `ForkJoinPool` task: the JDK wraps its checked exceptions in a `RuntimeException`.

**`throws Exception` declares nothing.** The same holds for `Throwable`, `RuntimeException` and `Error`. One such clause would otherwise switch the rule off for its method.

**The boundary is the reply, not the service call.** `DefaultServer` passes every failure through `RemoteFailures.reply`, which lets through only what `RemoteFailures` made in this process and classifies everything else. An exception from another node proves nothing, whatever code it carries: `UNAVAILABLE` from there would tell our caller that a retry is safe. A new path is therefore safe until someone classifies it.

**Calls within a process get the same result,** so code that works with a local service also works with a remote one.

**What is withheld is logged** at `error`, with its cause and the trace ID of the call, if the caller sent one. Quiet exceptions are the exception: Kepler does not log them unless `com.kepler.service.impl.quietexceptions.warning` is on, and the caller no longer gets their stack trace either.

`com.kepler.failure.remotefailures.disclose=true` restores the old behaviour for a provider. It is an exception to ERR-002, is off by default, and is logged at start-up. It ends when the interfaces of that provider declare what their callers catch.

## Alternatives considered

| Option | Why not chosen |
|---|---|
| Filter in `DefaultContext` only | Four of the six paths do not pass it |
| Filter in each serialiser | Repeats the rule three times, and a serialiser does not know what a method declares |
| Let `throws Exception` declare everything | No break for callers, but the leak stays wherever an interface uses it |
| Keep disclosure as the default | Every provider would stay in breach until someone changed a setting |
| Put `code` in `KeplerException` | Hessian merges fields with the same name, so an application's own subclass with a field `code` would lose its value |
| Look through every cause for a declared exception | Sends what the service has chosen to wrap. `throws IOException` would expose the text of any nested one |
| Remove the stack trace from the exception itself | The service or an asynchronous logger may still hold it. A cause cannot be removed at all through a public API |

## Consequences

- **Positive:** two failures that differ only in what is withheld are the same bytes (`SRV-002`). Declared exceptions with a cause now arrive.
- **Breaks callers that catch an undeclared type.** They now get `KeplerRemoteException`. Declare the type on the interface, or mark it as quiet.
- **Breaks callers that catch `NoSuchMethodException`, `KeplerSerialException` or `KeplerErrorException`** for a failure of the provider. All three become `KeplerRemoteException`.
- **Breaks services that wrap a declared exception in an undeclared one** and relied on callers getting the root cause. They now have to throw the declared one.
- **Wire format:** the four types above have the new field `code` on Hessian. On Jackson it is present only if set. An application's own subclass of one of the four that has a field `code` too loses its value on Hessian. Unmodified Java readers ignore it on all three serialisations. Providers and consumers can be upgraded in any order.
- **Source compatibility:** the constructors of `DefaultServer`, `DefaultContext`, `DelegateMap` and `DelegateArray` take a `RemoteFailures`. This matters only to code that replaces Kepler's Spring files.
- **Custom `Trace` implementations** on the provider now see what the caller sees. The full exception is in the log.
- **Diagnosis moves to the provider's log.** Trace IDs link the two sides, but a caller sends them only if both `com.kepler.trace.trace.enabled` and `com.kepler.header.headers.enabled` are `true` there. Both are off by default.
- **A declared exception can miss a field that it needs.** A field is `null` if it leads to an exception, to more than 10,000 objects, or to something that cannot be read, such as a lambda of the JDK in a comparator on JDK 17+. If `getMessage` uses such a field, it can fail in the caller on Hessian, and the exception cannot be encoded on Jackson. Keep a declared exception's fields to plain values.
- **Remaining exposure:** the message and fields of a declared exception are the service's own choice. A method that declares `SQLException` still sends the database's text. The copy shares mutable values with the original, so what a service adds to them after it has thrown can still be sent.
- **Dependency on `sun.misc.Unsafe`** for the copy (`failure/ExposedCopy`), as in [ADR 0003](0003-jdk16-without-add-opens.md). If a copy fails, the caller gets `INTERNAL`.
- **Verification:** `SRV-001` to `SRV-022` ([testing.md](../testing.md#test-catalogue)), on the bytes that `DefaultServer` writes.
