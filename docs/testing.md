---
title: Testing
type: reference
status: accepted
updated: 2026-12-30
tags: [testing, verification, kepler]
---

# Testing

## Running

```bash
mvn -B verify
```

- JUnit 5 (Jupiter) through surefire, both pinned in `pom.xml`. The tests need nothing beyond Maven Central and a loopback interface.
- `src/test/resources/kepler.conf` shadows `classpath:kepler.conf` for the test JVM only. It shortens the ACK deadline to 1500 ms and the reconnect poll interval to 200 ms, and fixes the `ServerHost` template port.
- The test JVM gets no `--add-opens` flag on any JDK, so a new reflective access to JDK internals on the paths under test fails the build on JDK 16+.

## Boundaries under test

| Suite | Real components | Boundary | Doubles |
|---|---|---|---|
| `connection/codec/FrameCodecTest` | `Encoder`, `Decoder`, `Serials`, `Protocols` and the request/response factories, wired by the production Spring XML (`kepler-test-codec.xml` imports the serial, protocol and codec modules and applies the production `Extensions` post-processor to them) | Netty `EmbeddedChannel` with the production frame handlers (`testing/Framing`) | None |
| `connection/impl/DefaultConnectAckTest` | `DefaultConnect` (its pipeline, `InvokerHandler`, ACK table and `AckFuture`), `DefaultConnects`, `DefaultChannelContext`, `Profile`, `ServerHost` (built with its `Builder`), the codec beans above | Loopback TCP socket to `testing/ScriptedPeer`, which speaks the production wire format with the production codec | `AckTimeOut` (recording); `Collector` (no-op; `peek` returns null, so a timeout is reported as the first); `TokenContext` (pass-through); `Quiet` (never quiet); `HostsContext`, `FieldsAnalyser` (unused on this path); `Pid` (fixed) |
| `ack/impl/AckFutureTest` | `AckFuture`, `DefaultRequest`, `DefaultResponse`, `Profile` | Direct calls from a caller thread and a responder thread, interleaved through the future's monitor | `AckTimeOut` (recording); `Acks` (recording); `ChannelInvoker` (fixed hosts); `Collector`, `Quiet`, `FieldsAnalyser` as above. Shared doubles live in `testing/Doubles` |
| `failure/ServerFailureTest` | `DefaultServer` with its pipeline, `DefaultContext`, the generic delegates, `RemoteFailures`, `QuietExceptions`, `CachedMethods` and the codec beans, wired by `kepler-test-server.xml` | Loopback TCP socket. Assertions are on the bytes of the reply first, then on what the production `Decoder` makes of them | `RequestValidation` (refuses two marked arguments); `Trace`, `Reject`, `Quality`, `HeadersContext`, `QueueExecutor`, `RequestProcessor` (inert); `TokenContext` (pass-through); `Pid` (fixed) |
| `failure/ExposedCopyTest` | `ExposedCopy` | Direct calls | None |
| `service/imported/ImportedServiceFactoryTest` | `ImportedServiceFactory` (its CGLIB proxy), `Serials` and the request factories from the codec beans, `Profile` | Direct calls on the proxy, down to `Invoker` | `Invoker` (recording); `IDGenerators` (fixed ACK); `RequestValidation` (pass-through); `Imported` (no-op). Headers are off by default, so their collaborators are null |
| `serial/jackson/ThrowableSettersTest` | `ThrowableSetters.register` | Direct calls | `ObjectMapper` (real, reporting a chosen version) |

`testing/Framing` mirrors the arguments of the production frame handlers (`DefaultServer.java:94`, `:182`; `DefaultConnect.java:207`, `:493`) because the pipelines are built inside private initialisers. `DefaultConnectAckTest` runs the real client pipeline, so a client-side drift also fails there. `ServerFailureTest` runs the real server pipeline.

Round trips alone cannot catch a symmetric defect (one that breaks encoding and decoding the same way). `CODEC-006` therefore checks Hessian 1 and Hessian 2 requests against golden bytes assembled from the envelope order in `HessianSerial` and the Hessian grammars, in both directions. `CODEC-011` checks Hessian failure responses against bytes captured from an earlier build. `CODEC-009` checks a Jackson failure response against JSON captured from an earlier build, as a tree because the field order is not fixed by contract. Jackson requests have no golden check.

The ACK suite gives `DefaultConnect` a two-thread worker pool: the establish loop holds one thread, the other dispatches responses in arrival order. Async futures are awaited with the no-argument `get()`, except in `ACK-007`, which tests the timed `get`.

## Acceptance criteria (P3, codec and ACK path)

| Criterion | Observable result |
|---|---|
| P3-C1 | Requests and responses cross the frame boundary intact for Hessian 1, Hessian 2 and Jackson; failure responses and null results for all three; Hessian bytes match golden bytes derived from the envelope order and the Hessian grammars. Generic (10) is excluded: see [Known gaps](#known-gaps). |
| P3-C2 | Framing is independent of how TCP segments the stream: fragmented frames are emitted once, coalesced frames are split in order |
| P3-C3 | A response completes only the call that owns its ACK, whatever the arrival order |
| P3-C4 | A call without a response fails with `KeplerTimeoutException` after the ACK deadline, reports the timeout once, and its late response reaches no other call |
| P3-C5 | Remote failures and cancellation surface to the caller as the documented exceptions |

## Test catalogue

IDs are stable: never renumber or reuse one. To remove a test, set its row to `Retired` and keep the row. `testing/TestIdCatalogueTest` fails the build when the active IDs here and the IDs in test display names differ, or when an ID is duplicated, malformed or retired.

| ID | Behaviour | Test | Criteria | Status |
|---|---|---|---|---|
| `CODEC-001` | A request crosses the frame boundary intact for Hessian 1, Hessian 2 and Jackson; the length prefix is `CodecHeader.DEFAULT` (4) bytes and the payload starts with the serial ID | `FrameCodecTest#requestRoundTrip` | P3-C1 | Active |
| `CODEC-002` | A response crosses the frame boundary with its ACK and value for Hessian 1, Hessian 2 and Jackson | `FrameCodecTest#responseRoundTrip` | P3-C1 | Active |
| `CODEC-003` | A failure response keeps its exception type and message for Hessian 1, Hessian 2 and Jackson | `FrameCodecTest#failureResponseRoundTrip` | P3-C1 | Active |
| `CODEC-004` | A frame delivered one byte per read is emitted once, only after its last byte | `FrameCodecTest#fragmentedFrame` | P3-C2 | Active |
| `CODEC-005` | Frames coalesced into one read are split back into separate messages, in order | `FrameCodecTest#coalescedFrames` | P3-C2 | Active |
| `CODEC-006` | Hessian 1 and Hessian 2 requests match golden bytes derived from the envelope and grammar, and a golden frame decodes | `FrameCodecTest#hessianWireLayout` | P3-C1 | Active |
| `CODEC-007` | A successful null result crosses the frame boundary for Hessian 1, Hessian 2 and Jackson | `FrameCodecTest#nullResultRoundTrip` | P3-C1 | Active |
| `CODEC-008` | A failure response keeps its cause and both stack traces for Hessian 1, Hessian 2 and Jackson | `FrameCodecTest#failureCauseRoundTrip` | P3-C1 | Active |
| `CODEC-009` | A Jackson failure response matches the JSON of earlier builds, ignoring field order, and that JSON decodes | `FrameCodecTest#jacksonFailureWireFormat` | P3-C1 | Active |
| `CODEC-010` | A thrown exception whose stack trace nobody has read keeps its frames for Hessian 1, Hessian 2 and Jackson | `FrameCodecTest#unreadStackTraceRoundTrip` | P3-C1 | Active |
| `CODEC-011` | Hessian 1 and Hessian 2 failure responses match the bytes of earlier builds, and those bytes decode | `FrameCodecTest#hessianFailureWireFormat` | P3-C1 | Active |
| `CODEC-012` | An exception that renames its cause property keeps the cause over Jackson or fails to decode, but never loses it silently | `FrameCodecTest#jacksonRenamedCause` | P3-C1 | Active |
| `CODEC-013` | An exception written as a JSON array keeps its cause over Jackson. Skipped on Jackson 2.13 and later, which cannot decode this shape | `FrameCodecTest#jacksonArrayFailure` | P3-C1 | Active |
| `CODEC-014` | Only Jackson older than 2.9 is modified; later versions decode exceptions as stock Jackson does | `ThrowableSettersTest#onlyOldJacksonIsModified` | [ADR 0003](adr/0003-jdk16-without-add-opens.md) | Active |
| `ACK-001` | A synchronous call returns the response sent for its ACK | `DefaultConnectAckTest#synchronousCall` | P3-C3 | Active |
| `ACK-002` | Responses in reverse order complete the futures that own their ACKs | `DefaultConnectAckTest#outOfOrderResponses` | P3-C3 | Active |
| `ACK-003` | No response: `KeplerTimeoutException` after the deadline, reported to `AckTimeOut` once | `DefaultConnectAckTest#timeout` | P3-C4 | Active |
| `ACK-004` | A response arriving after its call timed out is not delivered to a later call (asserted before the later call's own reply is sent) | `DefaultConnectAckTest#lateResponseIsDropped` | P3-C4 | Active |
| `ACK-005` | A failure response surfaces as `KeplerRemoteException` carrying the remote exception | `DefaultConnectAckTest#remoteFailure` | P3-C5 | Active |
| `ACK-006` | A cancelled asynchronous call stays cancelled when its response arrives later | `DefaultConnectAckTest#cancelledCall` | P3-C5 | Active |
| `ACK-007` | `get(timeout, unit)` on an asynchronous call honours the unit and returns a response that arrives within it | `DefaultConnectAckTest#timedGetHonoursUnit` | P3-C4 | Active |
| `ACK-008` | A response delivered while the caller's timed wait expires is returned, not reported as a timeout | `AckFutureTest#responseAtDeadline` | P3-C4 | Active |
| `ACK-009` | A second response for the same ACK does not replace the one the caller has not read yet | `AckFutureTest#secondResponseDoesNotReplaceFirst` | P3-C3 | Active |
| `ACK-010` | `get` with a timeout shorter than one millisecond times out (reported once) instead of waiting without limit | `AckFutureTest#subMillisecondTimeout` | P3-C4 | Active |
| `SRV-001` | An undeclared exception (JDK, custom, `Error`, or one from a mocked service) reaches the caller as `KeplerRemoteException` with the code `INTERNAL`; nothing of the original is in the bytes | `ServerFailureTest#undeclaredIsWithheld` | [ADR 0005](adr/0005-callers-get-codes-not-exceptions.md) | Active |
| `SRV-002` | Failures that differ only in what is withheld are the same bytes | `ServerFailureTest#withheldPartsDoNotInterfere` | [ADR 0005](adr/0005-callers-get-codes-not-exceptions.md) | Active |
| `SRV-003` | A declared exception arrives as itself, with its message and fields, without the exceptions it holds; the object that the service threw is unchanged | `ServerFailureTest#declaredIsStripped` | [ADR 0005](adr/0005-callers-get-codes-not-exceptions.md) | Active |
| `SRV-004` | A declared exception loses a message that the JDK took from its cause | `ServerFailureTest#messageFromCauseIsWithheld` | [ADR 0005](adr/0005-callers-get-codes-not-exceptions.md) | Active |
| `SRV-005` | `throws Exception` declares nothing | `ServerFailureTest#broadClauseDeclaresNothing` | [ADR 0005](adr/0005-callers-get-codes-not-exceptions.md) | Active |
| `SRV-006` | A quiet exception keeps its type and message | `ServerFailureTest#quietKeepsType` | [ADR 0005](adr/0005-callers-get-codes-not-exceptions.md) | Active |
| `SRV-007` | An unknown service or method has the code `NOT_FOUND` and names only what the caller asked for | `ServerFailureTest#unknownTarget` | [ADR 0005](adr/0005-callers-get-codes-not-exceptions.md) | Active |
| `SRV-008` | Refused arguments have the code `INVALID_ARGUMENT` and the validator's text, unless that text comes from an exception | `ServerFailureTest#invalidArguments` | [ADR 0005](adr/0005-callers-get-codes-not-exceptions.md) | Active |
| `SRV-009` | A result that cannot be encoded is reported without the serialiser's message | `ServerFailureTest#unencodableResult` | [ADR 0005](adr/0005-callers-get-codes-not-exceptions.md) | Active |
| `SRV-010` | A generic call gets a `KeplerGenericException` that describes only declared exceptions (Hessian 1 and 2) | `ServerFailureTest#genericCall` | [ADR 0005](adr/0005-callers-get-codes-not-exceptions.md) | Active |
| `SRV-011` | Every withheld exception is logged once, at `error`, with its cause and the trace ID | `ServerFailureTest#withheldIsLoggedOnce` | [ADR 0005](adr/0005-callers-get-codes-not-exceptions.md) | Active |
| `SRV-012` | A call within the process fails as a remote call does | `ServerFailureTest#localCall` | [ADR 0005](adr/0005-callers-get-codes-not-exceptions.md) | Active |
| `SRV-013` | With `remotefailures.disclose=true`, failures arrive as they did before (in a JVM of its own, Hessian 2 only) | `ServerFailureTest#disclosed` | [ADR 0005](adr/0005-callers-get-codes-not-exceptions.md) | Active |
| `SRV-014` | A copied exception has every field of every type and class level, except those that lead to exceptions or stack frames | `ExposedCopyTest#copiesFields` | [ADR 0005](adr/0005-callers-get-codes-not-exceptions.md) | Active |
| `SRV-015` | A copied JDK exception keeps its details and loses the chain it holds | `ExposedCopyTest#copiesJdkException` | [ADR 0005](adr/0005-callers-get-codes-not-exceptions.md) | Active |
| `SRV-016` | A call within the process to a mocked service fails as a remote call does | `ServerFailureTest#localMock` | [ADR 0005](adr/0005-callers-get-codes-not-exceptions.md) | Active |
| `SRV-017` | A declared subclass of `KeplerException` keeps its own field with the name `code` (Hessian 1 and 2) | `ServerFailureTest#ownCode` | [ADR 0005](adr/0005-callers-get-codes-not-exceptions.md) | Active |
| `SRV-018` | An exception of an inner class does not bring the service along (Hessian 1 and 2) | `ServerFailureTest#innerClass` | [ADR 0005](adr/0005-callers-get-codes-not-exceptions.md) | Active |
| `SRV-019` | The search for exceptions in a field ends in a cycle, and gives up on a field that leads to more than 10,000 objects | `ExposedCopyTest#searchEnds` | [ADR 0005](adr/0005-callers-get-codes-not-exceptions.md) | Active |
| `SRV-020` | A declared exception that is one of Kepler's own does not pass on the code of another node | `ServerFailureTest#relayedCode` | [ADR 0005](adr/0005-callers-get-codes-not-exceptions.md) | Active |
| `SRV-021` | A declared exception arrives even if its type also serves as a wrapper, or a field cannot be read (Hessian 1 and 2) | `ServerFailureTest#declaredWrapper` | [ADR 0005](adr/0005-callers-get-codes-not-exceptions.md) | Active |
| `SRV-022` | The last step before a reply lets through only what was made for a caller in this process | `ServerFailureTest#boundary` | [ADR 0005](adr/0005-callers-get-codes-not-exceptions.md) | Active |
| `PROXY-001` | A call on an imported interface reaches the `Invoker` as a `Request` and returns its result; `Object` methods stay local | `ImportedServiceFactoryTest#callReachesInvoker` | [ADR 0003](adr/0003-jdk16-without-add-opens.md) | Active |
| `PROXY-002` | A checked exception that the interface does not declare reaches the caller unwrapped | `ImportedServiceFactoryTest#undeclaredExceptionIsNotWrapped` | [ADR 0003](adr/0003-jdk16-without-add-opens.md) | Active |

## Known gaps

- **Generic serialisation, ID 10 (defect, opt-in):** with `com.kepler.generic.reflect.impl.defaultservice.generic_serial=true`, `DefaultService.java:68` frames requests with ID 10. No request factory is registered for 10, so the Hessian 1 factory is used, and `GenericSerial` writes the request as `{"serial":10}`, which the receiver cannot decode ("Can not construct instance of com.kepler.protocol.Request"). Reproduced at the codec level only; not covered by tests.
- **ACK round-trip time for timeouts (defect):** `AckFuture.elapse()` (`AckFuture.java:430-431`) returns `receive - start`, and `receive` stays 0 when no response arrives. `DefaultCollector.java:227` therefore adds a large negative value to the transfer statistics for every timed-out call. Not covered by tests.
- **Jackson responses across versions:** a writer built before the `throwable` fix sends a failure as `{"ack":…,"inner":null}`. A reader with the fix decodes that as a successful `null` result, so the caller gets a wrong answer instead of an error. Previously the decode failed and the call timed out. Readers without the fix still fail to decode failures and null results from any writer. Upgrade servers (providers) before clients (consumers) when the Jackson serialisation is in use. A format marker that would let readers tell old failures apart is not implemented.
- **Undecodable exceptions (Jackson):** if the client cannot decode a declared exception (for example, no default or single-`String` constructor, or the class is missing on the client), `DefaultConnect` logs the error and drops the response, and the call times out, as every Jackson failure did before. This is the default; with `eventloop_decode=true` (`DefaultConnect.java:116`) the decode error closes the connection instead. Not covered by tests.
- **Failed generic calls (Jackson, defect):** Jackson cannot encode a `KeplerGenericException`: its `@JsonAutoDetect` includes the `cause` field, which refers to the exception itself. The caller gets `KeplerRemoteException: The result could not be encoded` and never learns the reason. Before [ADR 0005](adr/0005-callers-get-codes-not-exceptions.md) it got a `KeplerSerialException`. Not covered by tests.
- **Self-returning getters (Jackson):** a declared exception with a getter that returns the exception itself cannot be encoded. Without its cause, every subclass of Spring's `NestedRuntimeException` is one (`getMostSpecificCause`). The caller gets `KeplerRemoteException: The result could not be encoded`. Not covered by tests.
- **Errors while encoding (defect, since before ADR 0005):** `Encoder` and the serialisers catch only `Exception`. If a getter throws an `Error`, or a result is nested so deeply that the stack overflows, the caller gets no reply and the buffer is not released. Part of audit issue 5. Not covered by tests.
- **Null messages (Jackson 2.4):** an exception without a message decodes with the text `null`. `SRV-004` accepts it.
- **Server pipeline:** only the reply to a failed call is tested (`SRV`). Token and reject rules, deadlines and undecodable requests are not: they get no response at all (`DefaultServer.java:348-356`). Audit issues 1 and 5 live there.
- **ACK table race:** `DefaultConnect.AcksImpl` is a plain `HashMap` written on the event loop and read from the worker pool (audit issue 4). These tests run the real code path but cannot detect the race reliably.
- **Unbounded frames:** the maximum frame length defaults to `Integer.MAX_VALUE` (audit issue 3). No test asserts a limit, because none exists.
- **Spring minimum on JDK 16+:** applications must supply Spring 5.1.20 or later, or keep the flag ([ADR 0003](adr/0003-jdk16-without-add-opens.md)). The build declares 4.2.4, so on JDK 16+ a plain `mvn -B verify` reports `PROXY-001` and `PROXY-002` as skipped. To test the requirement, run it with `-Dmaven.project.spring.version=5.3.39` on JDK 17 or later.
- **Immutable JDK collections (Hessian, JDK 9+):** `List.of(…)` as an argument or result fails to encode on JDK 16+ (`JavaSerializer.java:130`), and does not decode even with `java.util` opened. Not covered by tests.
- **Aspects on client proxies (JDK 16+):** an aspect that matches an imported interface stops start-up without the flag if Spring proxies classes (`proxy-target-class="true"`), even with a supported Spring version: see [build-and-run.md](build-and-run.md#runtime-flags). No test covers it.
- **Unusual exception classes (JDK 16+):** an exception with `writeReplace()` over Hessian, or with `@JsonAutoDetect(fieldVisibility = ANY)` or a renamed `cause` property over Jackson, still needs the flag, and so do `AssertionError`, `ExecutionException` and some `java.nio.file` exceptions over Jackson: see [build-and-run.md](build-and-run.md#runtime-flags). Only the renamed property is covered by a test (`CODEC-012`).
- **ACK timeout fires late (defect):** `AckFuture.timeout()` marks a call as timed out only when the elapsed time is strictly greater than the timeout (`AckFuture.java:397`). When the wait ends on the exact millisecond, `waiting()` waits a second full period. In live runs on 2026-12-23, 12 of 21 timeouts took twice the configured time. Not covered by tests.
- **ZooKeeper registry:** the in-process ZooKeeper part of P3 is not started.

## Fixed defects

Each fix has a test that failed before it.

| Defect | Fix | Tests | Failure before the fix |
|---|---|---|---|
| Jackson failure and null responses | `JacksonResponse.inner()` returns null for a null value; `throwable()` is now a JSON property, matching the creator's existing `throwable` parameter. The JSON creator already accepted the property. Mixed versions are affected: see [Known gaps](#known-gaps) | `CODEC-003` (Jackson), `CODEC-007` (Jackson) | `KeplerSerialException` / `NullPointerException` on `inner(null)`; with only the null guard, a failure decoded as a valid null result |
| `AckFuture.get(long, TimeUnit)` ignored its unit | The timeout is converted with `unit.toMillis` before the deadline cap, and the wait is at least 1 ms, because `Object.wait(0)` waits without limit. This also ends the earlier unbounded wait for `get(0, …)` and the `IllegalArgumentException` for a negative timeout | `ACK-007`, `ACK-010` | `KeplerTimeoutException ... timeout after: 3` for `get(1, SECONDS)`; with only the conversion, `get(500, MICROSECONDS)` never returned |
| `AckFuture` timeout overwrote a completed status | `timeout()` marks only a `WAITING` future. It therefore no longer overwrites `CANCEL` either: a `cancel(false)` after the wait expired now surfaces as `KeplerLocalException` and is not reported to `AckTimeOut` (untested) | `ACK-008` | `KeplerTimeoutException` for a response stored as the wait expired |
| `AckFuture.response()` replaced an unread response | The response is stored only while `WAITING`; `receive` is still updated, as before | `ACK-009` | `expected: <first> but was: <second>` |
| No node started on JDK 16+ without `--add-opens` ([ADR 0003](adr/0003-jdk16-without-add-opens.md)) | Hessian serialises exceptions and stack frames through its existing `Unsafe` path, and that path no longer calls `setAccessible`. `ThrowableSetters` stops Jackson older than 2.9 from opening `Throwable.setCause`, which it goes on to replace with `initCause`. `equals`, `hashCode` and `toString` on a client proxy no longer go through CGLIB (`PROXY-001`). The wire format is unchanged | Every `CODEC` and `DefaultConnectAckTest` case on JDK 16+; `CODEC-008` to `CODEC-012` pin exception behaviour and pass before and after the fix | `InaccessibleObjectException` for `StackTraceElement()`; with only Hessian fixed, the same for `Throwable.setCause` |
| Provider exceptions reached callers with stack traces, causes, internal types and messages, on every serialisation and on six paths ([ADR 0005](adr/0005-callers-get-codes-not-exceptions.md)) | `RemoteFailures` decides what a caller learns. `DefaultServer` passes every failure through it, and `Encoder` the failures of encoding | `SRV-001` to `SRV-012`, `SRV-014` to `SRV-022`. `SRV-013` passes before and after the fix, because it pins the old behaviour behind the setting | `"db-internal:1521" is in the reply` |
