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

`testing/Framing` mirrors the arguments of the production frame handlers (`DefaultServer.java:94`, `:179`; `DefaultConnect.java:207`, `:493`) because the pipelines are built inside private initialisers. `DefaultConnectAckTest` runs the real client pipeline, so a client-side drift also fails there. The server-side pipeline (`DefaultServer`) is not exercised.

Round trips alone cannot catch a symmetric defect (one that breaks encoding and decoding the same way). `CODEC-006` therefore checks Hessian 1 and Hessian 2 requests against golden bytes assembled from the envelope order in `HessianSerial` and the Hessian grammars, in both directions. Jackson has no golden check, because its JSON field order is not fixed by contract.

The ACK suite gives `DefaultConnect` a two-thread worker pool: the establish loop holds one thread, the other dispatches responses in arrival order. Async futures are awaited with the no-argument `get()`; see [Known gaps](#known-gaps).

## Acceptance criteria (P3, codec and ACK path)

| Criterion | Observable result |
|---|---|
| P3-C1 | Requests and responses cross the frame boundary intact for Hessian 1, Hessian 2 and Jackson; failure responses for both Hessian serialisations; Hessian bytes match golden bytes derived from the envelope order and the Hessian grammars. Generic (10) and Jackson failure responses are excluded: see [Known gaps](#known-gaps). |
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
| `CODEC-003` | A failure response keeps its exception type and message (Hessian 1 and Hessian 2) | `FrameCodecTest#failureResponseRoundTrip` | P3-C1 | Active |
| `CODEC-004` | A frame delivered one byte per read is emitted once, only after its last byte | `FrameCodecTest#fragmentedFrame` | P3-C2 | Active |
| `CODEC-005` | Frames coalesced into one read are split back into separate messages, in order | `FrameCodecTest#coalescedFrames` | P3-C2 | Active |
| `CODEC-006` | Hessian 1 and Hessian 2 requests match golden bytes derived from the envelope and grammar, and a golden frame decodes | `FrameCodecTest#hessianWireLayout` | P3-C1 | Active |
| `ACK-001` | A synchronous call returns the response sent for its ACK | `DefaultConnectAckTest#synchronousCall` | P3-C3 | Active |
| `ACK-002` | Responses in reverse order complete the futures that own their ACKs | `DefaultConnectAckTest#outOfOrderResponses` | P3-C3 | Active |
| `ACK-003` | No response: `KeplerTimeoutException` after the deadline, reported to `AckTimeOut` once | `DefaultConnectAckTest#timeout` | P3-C4 | Active |
| `ACK-004` | A response arriving after its call timed out is not delivered to a later call (asserted before the later call's own reply is sent) | `DefaultConnectAckTest#lateResponseIsDropped` | P3-C4 | Active |
| `ACK-005` | A failure response surfaces as `KeplerRemoteException` carrying the remote exception | `DefaultConnectAckTest#remoteFailure` | P3-C5 | Active |
| `ACK-006` | A cancelled asynchronous call stays cancelled when its response arrives later | `DefaultConnectAckTest#cancelledCall` | P3-C5 | Active |

## Known gaps

- **Jackson failure and null responses (defect):** `JacksonResponse.inner()` (`JacksonResponse.java:40`) has no null guard. Decoding any Jackson failure response throws `KeplerSerialException` (the JSON creator at `:34-35` passes the null result to it), so the caller never sees the remote exception. By the same path, encoding a successful `null` result also fails (`:26-27`). Found by extending `CODEC-003` to Jackson; not fixed here.
- **Generic serialisation, ID 10 (defect, opt-in):** with `com.kepler.generic.reflect.impl.defaultservice.generic_serial=true`, `DefaultService.java:68` frames requests with ID 10. No request factory is registered for 10, so the Hessian 1 factory is used, and `GenericSerial` writes the request as `{"serial":10}`, which the receiver cannot decode ("Can not construct instance of com.kepler.protocol.Request"). Reproduced at the codec level only; not covered by tests.
- **`AckFuture.get(long, TimeUnit)` ignores its unit (defect):** `AckFuture.java:339` passes `timeout` to `waiting()` as milliseconds whatever the unit, so `get(5, SECONDS)` waits 5 ms.
- **`AckFuture` can overwrite a completed status (defect):** `waiting()` calls `timeout()` after every wake-up (`AckFuture.java:405-411`), and `timeout()` (`:395-399`) sets `TIMEOUT` whenever the elapsed time exceeds the wait, even if the status is already `DONE`. A response arriving at the deadline can be reported as a timeout. Combined with the previous defect, any short `get(...)` on an async future is affected. Separately, `response()` (`AckFuture.java:278`) stores every response it receives, whatever the status, so a duplicate or misrouted response replaces one not yet read.
- **Server pipeline:** `DefaultServer` (request decoding, token validation, reply on failure) has no tests. Audit issues 1 and 5 live there.
- **ACK table race:** `DefaultConnect.AcksImpl` is a plain `HashMap` written on the event loop and read from the worker pool (audit issue 4). These tests run the real code path but cannot detect the race reliably.
- **Unbounded frames:** the maximum frame length defaults to `Integer.MAX_VALUE` (audit issue 3). No test asserts a limit, because none exists.
- **JDK 16+ runtime:** outside tests, a node on JDK 16+ with Jackson on the classpath fails to create `kepler.serial.generic` (`JacksonSerial.java:71`) unless the JVM is started with `--add-opens java.base/java.lang=ALL-UNNAMED`. The test profile works around this; it does not fix it.
- **ZooKeeper registry:** the in-process ZooKeeper part of P3 is not started.
