---
title: Testing
type: reference
status: accepted
updated: 2026-12-21
tags: [testing, verification, kepler]
---

# Testing

## Running

```bash
mvn -B verify
```

- JUnit 5 (Jupiter) through surefire, both pinned in `pom.xml`. The tests need nothing beyond Maven Central and a loopback interface.
- `src/test/resources/kepler.conf` shadows `classpath:kepler.conf` for the test JVM only. It shortens the ACK deadline to 1500 ms and the reconnect poll interval to 200 ms, and fixes the `ServerHost` template port.
- On JDK 9+ the `test-jdk9-plus` profile adds `--add-opens java.base/java.lang=ALL-UNNAMED` to the test JVM. Jackson 2.4.2 opens `Throwable.setCause` reflectively when `JacksonSerial` builds its readers (`JacksonSerial.java:71`), which JDK 16+ denies. See [Known gaps](#known-gaps).

## Boundaries under test

| Suite | Real components | Boundary | Doubles |
|---|---|---|---|
| `connection/codec/FrameCodecTest` | `Encoder`, `Decoder`, `Serials`, `Protocols` and the request/response factories, wired by the production Spring XML (`kepler-test-codec.xml` imports the serial, protocol and codec modules and applies the production `Extensions` post-processor to them) | Netty `EmbeddedChannel` with the production frame handlers (`testing/Framing`) | None |
| `connection/impl/DefaultConnectAckTest` | `DefaultConnect` (its pipeline, `InvokerHandler`, ACK table and `AckFuture`), `DefaultConnects`, `DefaultChannelContext`, `Profile`, `ServerHost` (built with its `Builder`), the codec beans above | Loopback TCP socket to `testing/ScriptedPeer`, which speaks the production wire format with the production codec | `AckTimeOut` (recording); `Collector` (no-op; `peek` returns null, so a timeout is reported as the first); `TokenContext` (pass-through); `Quiet` (never quiet); `HostsContext`, `FieldsAnalyser` (unused on this path); `Pid` (fixed) |
| `ack/impl/AckFutureTest` | `AckFuture`, `DefaultRequest`, `DefaultResponse`, `Profile` | Direct calls from a caller thread and a responder thread, interleaved through the future's monitor | `AckTimeOut` (recording); `Acks` (recording); `ChannelInvoker` (fixed hosts); `Collector`, `Quiet`, `FieldsAnalyser` as above. Shared doubles live in `testing/Doubles` |

`testing/Framing` mirrors the arguments of the production frame handlers (`DefaultServer.java:94`, `:179`; `DefaultConnect.java:207`, `:493`) because the pipelines are built inside private initialisers. `DefaultConnectAckTest` runs the real client pipeline, so a client-side drift also fails there. The server-side pipeline (`DefaultServer`) is not exercised.

Round trips alone cannot catch a symmetric defect (one that breaks encoding and decoding the same way). `CODEC-006` therefore checks Hessian 1 and Hessian 2 requests against golden bytes assembled from the envelope order in `HessianSerial` and the Hessian grammars, in both directions. Jackson has no golden check, because its JSON field order is not fixed by contract.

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

## Known gaps

- **Generic serialisation, ID 10 (defect, opt-in):** with `com.kepler.generic.reflect.impl.defaultservice.generic_serial=true`, `DefaultService.java:68` frames requests with ID 10. No request factory is registered for 10, so the Hessian 1 factory is used, and `GenericSerial` writes the request as `{"serial":10}`, which the receiver cannot decode ("Can not construct instance of com.kepler.protocol.Request"). Reproduced at the codec level only; not covered by tests.
- **ACK round-trip time for timeouts (defect):** `AckFuture.elapse()` (`AckFuture.java:430-431`) returns `receive - start`, and `receive` stays 0 when no response arrives. `DefaultCollector.java:227` therefore adds a large negative value to the transfer statistics for every timed-out call. Not covered by tests.
- **Jackson responses across versions:** a writer built before the `throwable` fix sends a failure as `{"ack":…,"inner":null}`. A reader with the fix decodes that as a successful `null` result, so the caller gets a wrong answer instead of an error. Previously the decode failed and the call timed out. Readers without the fix still fail to decode failures and null results from any writer. Upgrade servers (providers) before clients (consumers) when the Jackson serialisation is in use. A format marker that would let readers tell old failures apart is not implemented.
- **Unserialisable exceptions (Jackson):** a failure response now carries the exception's class, message and stack trace. If Jackson cannot serialise the exception, `Encoder.stream` (`Encoder.java:149-160`) logs the error and re-encodes the response with the `KeplerSerialException` in its place (`DefaultResponse.resend`), so the caller gets that as a remote failure instead of the original exception. If the client cannot decode it (for example, no default or single-`String` constructor, or the class is missing on the client), `DefaultConnect` logs the error and drops the response, and the call times out, as every Jackson failure did before. This is the default; with `eventloop_decode=true` (`DefaultConnect.java:116`) the decode error closes the connection instead. On the standard service-invocation path, `DefaultContext.throwable()` (`DefaultContext.java:146`, `:185-197`) sends the root cause as it is when its class name starts with `java` or it is a declared type, and otherwise a `KeplerRemoteException` with its message. Routing, request-validation and generic-delegate failures are sent unfiltered. Reject, token and deadline failures get no response at all (`DefaultServer.java:347-352`, audit issue 5). Not covered by tests.
- **Server pipeline:** `DefaultServer` (request decoding, token validation, reply on failure) has no tests. Audit issues 1 and 5 live there.
- **ACK table race:** `DefaultConnect.AcksImpl` is a plain `HashMap` written on the event loop and read from the worker pool (audit issue 4). These tests run the real code path but cannot detect the race reliably.
- **Unbounded frames:** the maximum frame length defaults to `Integer.MAX_VALUE` (audit issue 3). No test asserts a limit, because none exists.
- **JDK 16+ runtime:** outside tests, no node starts on JDK 16+ unless the JVM has `--add-opens java.base/java.lang=ALL-UNNAMED`. The Hessian fork fails first (`StackTraceElementDeserializer.java:57`), with or without Jackson on the class path; `JacksonSerial.java:71` has the same need. Measured on JDK 17 and 21: see [build-and-run.md](build-and-run.md#runtime-flags). The test profile works around this; it does not fix it.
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
