---
title: Kepler backend audit
type: audit
date: 2026-12-20
scope: transport, ACK, auth, serialisation, registry, transaction persistence
revision: 3633dde
verdict: Not production-ready
severity_counts: { critical: 2, high: 3, medium: 8, low: 4 }
tags: [audit, security, kepler, rpc]
---

# Audit: Kepler RPC framework (`kepler-all` 0.0.16.4-SNAPSHOT)

**Verdict: not production-ready.** An unauthenticated network peer can run code on any Kepler server, and anyone who can reach ZooKeeper can take over service routing and runtime configuration.

All `file:line` citations refer to revision `3633dde`. The comment translation kept every file's line count the same, so the citations are also valid on the translated tree. Paths are relative to `src/main/java/com/kepler/` unless they start with `pom.xml` or `src/`.

## Reading coverage

| Read in full (critical path) | Read in part | Not read |
|---|---|---|
| `connection/impl/DefaultServer.java`, `connection/impl/DefaultConnect.java`, `connection/codec/{Decoder,Encoder}.java`, `ack/impl/AckFuture.java`, `token/impl/*`, `connection/reject/AddressReject.java`, `serial/hessian/HessianSerial.java`, `transaction/impl/FilePersistent.java` | `zookeeper/ZkContext.java` (status, config, export, refresh and watcher paths), `transaction/impl/DefaultTransaction.java`, `config/impl/DefaultConfig.java`, `config/PropertiesUtils.java`, `host/impl/ServerHost.java` | `generic/*`, `invoker/*`, `router/*`, `admin/*`, `mock/*`, and the vendored forks under `com/caucho/**` and `org/apache/**` (237 of the 571 Java files) |

Claims below cover only what was read. Most findings in the second column cite the specific lines read.

## Classification

This is a library that embeds three component types in the host JVM:

- **Long-running daemon**: a Netty RPC server (`connection/impl/DefaultServer.java`).
- **Outbound integration**: a Netty RPC client with an ACK correlation table (`connection/impl/DefaultConnect.java`, `ack/impl/AckFuture.java`).
- **Registry consumer and publisher**: ZooKeeper (`zookeeper/ZkContext.java`).

The project has no database. "Data model" below means wire-protocol and registry invariants.

## Invariants and data model

- **Schema-enforced invariants:** none. The wire format is a custom Hessian envelope (`serial/hessian/HessianSerial.java:414-526`).
- **Application-enforced, unchecked:** **Gap.** One header word packs the header count into bits 4 and up and the argument count into bits 0-3 (`HessianSerial.java:436`, `:488-489`). A method with **16 or more parameters** overflows into the header field and silently corrupts the request. Nothing rejects such a method when it is exported.
- **Nullables used as "unfilled state":** `FilePersistent.DIR` is `null` by default and resolves to the working directory (`transaction/impl/FilePersistent.java:46`, `:68`, `:95`). `AccessTokenContext.TOKEN_PROFILE_DEF` is `null` by default (`token/impl/AccessTokenContext.java:26`); see Authorisation.

## Authorisation

- **Principal identified at entry:** **Gap.** No principal exists. The only credentials are a shared connect token (`host/Host.java:40`) and an optional per-service access token. Both are **disabled by default** (`token/impl/ConnectTokenContext.java:18`, `token/impl/AccessTokenContext.java:28`).
- **Scope checked:** **Gap.** If the access token is enabled without a configured value, `StringUtils.equals(null, null)` succeeds and every request passes (`AccessTokenContext.java:61`). The comparison is not constant-time.
- **Enforcement point:** **Risk.** Validation runs *after* full deserialisation of the untrusted payload (`DefaultServer.java:347`: `init().request().valid()`). This makes the deserialisation flaw below pre-authentication.
- **Connect token secrecy:** **Risk.** The token is published in every service-instance node, which is world-readable (`ServerHost.java:84`, `ZkContext.java:340`). Anyone who can read ZooKeeper has it.
- **Address reject:** **Gap.** It is a deny-list, not an allow-list. It performs a reverse-DNS lookup on every request, on the worker thread, and builds a regex from the unescaped host name (`connection/reject/AddressReject.java:38`).
- **Transport:** plaintext TCP, no TLS. The server binds `0.0.0.0` by default (`DefaultServer.java:85`).

## Error handling

- **Validation at the boundary:** **Gap.** Frame length is unbounded (see the top issues). The deadline header is parsed with `Long.valueOf` on untrusted input (`DefaultServer.java:310`), so a malformed value throws `NumberFormatException`.
- **Failures that produce no response:** **Risk.** Any exception in decode, reject, token or timeout handling is logged and **no response is written** (`DefaultServer.java:345-353`). The caller blocks until its ACK timeout, 60 s by default (`ack/impl/AckFuture.java:61`).
- **Broad `catch (Throwable)`:** 47 sites in non-vendored code. Seven of them log at `debug`, which hides failures in production:
  - `admin/Period.java:70`
  - `admin/transfer/impl/DefaultCollector.java:229`
  - `config/PropertiesUtils.java:197`, `:225`
  - `connection/impl/DefaultConnect.java:540` (reconnect loop)
  - `quality/impl/DefaultQuality.java:145`
  - `zookeeper/ZkContext.java:1070` (re-subscribe loop)
- **Caller vs system error split:** **Muddled.** The full server-side `Throwable` is serialised to the caller (`DefaultServer.java:328`, `HessianSerial.java:550`), which exposes internal class names, messages and stack traces to remote peers.
- **Lost causes:** every `KeplerSerialException` is created from `e.getMessage()` only, which drops the cause chain (`HessianSerial.java:64`, `:72`, `:80`, `:88`).
- **Stable error codes:** partial. `code/KeplerCode.java` exists, but it was not traced to wire responses.
  - *Corrected 2026-12-23:* **None.** `KeplerCode` has no implementation and no user, so no code reaches the wire.

## Idempotence and side effects

- **Transaction persistence:** **Risk.** The flow is persist, then invoke, then release (`transaction/impl/DefaultTransaction.java:121-125`).
  - The write is not atomic: there is no temp file and rename, and no fsync (`FilePersistent.java:76`).
  - `File.delete()`'s result is ignored (`FilePersistent.java:88`).
  - A crash, or a failed delete, after a successful invoke leaves the record on disk. The record is restored on restart and rolled back, which compensates a transaction that succeeded.
- **Retry bounds:** **Risk.** `delay_times` and `delay_max` both default to `Integer.MAX_VALUE` (`DefaultTransaction.java:44`, `:49`). A request that always fails is retried forever.
- **`DelayRollback.compareTo`:** never returns 0, which violates the `Comparable` contract (`DefaultTransaction.java:221`).
- **Outbox:** not applicable; there is no database.
- **Client retries:** the configuration reference documents retries on `KeplerRoutingException` (`src/main/resources/kepler.readme:39-41`). I did not verify whether a retry can fire after a request has been sent.
  - *Checked 2026-12-23:* it cannot over the network. The client raises `KeplerRoutingException` only before the write. A server can also send one back, but it arrives wrapped in `KeplerRemoteException` (`ack/impl/AckFuture.java:249`), which the retry does not catch (`invoker/impl/ActualInvoker.java:129`).

## Queries and data access

- **ZooKeeper refresh:** **Gap.** The code catches `NodeExistsException` where `NoNodeException` is meant (`ZkContext.java:1098`). If a node is deleted between `getChildren` and `getData`, the exception escapes to the outer catch. The whole refresh is then abandoned and the snapshot is not updated.
- **Unbounded reads:** restoring persisted transactions reads every file into memory; `max` defaults to `Integer.MAX_VALUE` (`FilePersistent.java:36`, `:116`).
- **N+1 / pagination / indexes:** not applicable.

## Concurrency (component-specific)

- **ACK table:** **Risk.** It is a plain `HashMap` (`DefaultConnect.java:610`).
  - `put` and `remove` run on the Netty event loop (`:437`, `:573`, `AckFuture.java:378`, `:437`).
  - `get` runs on the worker pool (`DefaultConnect.java:600-601` → `:454`) whenever `eventloop_decode=false`, which is the default (`:116`).
  - This is an unsynchronised cross-thread read and write: lookups can miss, causing spurious timeouts and lost responses.
- **Async futures leak:** **Risk.** An ACK entry is removed only from `get()` (`AckFuture.java:369`, `:378`). An `@Async` caller that never calls `get()` leaves its entry in the table permanently. Futures still pending when a channel closes are not failed; they wait for the full timeout.
- **Encoder estimates map:** **Gap.** It is a plain `HashMap` that is written without synchronisation during export (`connection/codec/Encoder.java:95`) and read on hot paths (`:133`). `uninstall` removes a `Service` key from a map keyed by `ServiceAndMethod` (`:103`), so it never removes anything.
- **Executor rejection:** **Gap.** If `threads.execute` throws `RejectedExecutionException` (`DefaultServer.java:238`, `DefaultConnect.java:471`), the inbound `ByteBuf` is never released and the channel is closed.
  - *Corrected 2026-12-23:* the default pool uses `CallerRunsPolicy` (`thread/ThreadFactory.java:65`), so it does not throw. A full pool runs the task, including user code, on the Netty event loop. After shutdown the task is dropped silently, and only then does the buffer leak.

## Observability

- **Structured logging:** **Gap.** Logging uses Commons Logging with string concatenation and ad-hoc `[k=v]` fragments. It is not machine-parseable.
- **Trace ID propagation:** **OK.** The `trace`, `p_span` and `c_span` headers are carried and recorded on the server (`trace/Trace.java:18-24`, `DefaultServer.java:337-339`).
  - *Corrected 2026-12-23:* **Partial.** Nothing writes `p_span` or `c_span`. Only the flat `trace` ID propagates, and only when headers and tracing are both switched on. Both are off by default.
- **Metrics:** partial. Queue wait and idle closes are recorded (`DefaultServer.java:244`, `:293`), and runtime status and transfer collectors report to Kepler-Admin. Missing: ACK-table size, in-flight requests per channel, decode failures, and requests that received no response.
- **Health check:** an ephemeral ZooKeeper status node (`ZkContext.java:221-235`). It shows the ZooKeeper session is alive, not that the server is serving requests.

## Boring-tech check

- **Vendored forks:** 237 files under `com/kepler/com/caucho/**` and `com/kepler/org/apache/**` are forks of Hessian, Burlap and Commons. They cannot receive security fixes through dependency upgrades. `pom.xml` also declares `com.caucho:hessian:4.0.51` at compile scope, but no non-vendored code imports it.
- **Outdated dependencies:** `netty-all` 4.0.36 (2016), `zookeeper` 3.4.6 (end of life), `jackson` 2.4.2 (provided).
- **Two serialisation stacks** (Hessian 1/2 and Jackson) plus a custom envelope. This multiplies the attack surface.

## Build and test determinism

- **Build:** **Risk.** It does not resolve: `com.kepler:kepler-annotation:0.0.14` is not on Maven Central (`pom.xml:19-23`), and no repository is declared.
  - *Resolved 2026-12-20 (P2):* the sources were restored from `173f741^` and the dependency was removed ([ADR 0001](../adr/0001-restore-kepler-annotation-sources.md)). `mvn -B -DskipTests verify` now succeeds with an empty local repository.
- **Tests:** **Gap.** There is no `src/test`. The critical paths have no tests: the frame codec, the ACK correlation and timeout logic in `ack/impl/AckFuture.java`, and the Hessian request envelope in `serial/hessian/HessianSerial.java`.
  - *Partly resolved 2026-12-21 (P3):* the frame codec (Hessian 1, Hessian 2 and Jackson) and the client ACK path now have real-boundary tests ([testing.md](../testing.md)). The server pipeline is still untested. Writing the tests uncovered pre-existing defects: a JDK 16+ startup failure (`JacksonSerial.java:71`), undecodable Jackson failure responses (`JacksonResponse.java:40`), undecodable generic-serial requests, and two `AckFuture` timeout defects ([testing.md § Known gaps](../testing.md#known-gaps)). The Jackson and `AckFuture` defects were fixed on 2026-12-21 ([testing.md § Fixed defects](../testing.md#fixed-defects)).

## Top 5 issues to fix first

1. **Critical: pre-auth unrestricted deserialisation (RCE).**
   - *Location:* `DefaultServer.java:347`, `HessianSerial.java:376`, `:507`, `:511-512`, vendored `com/caucho/hessian/io/SerializerFactory.java:677`.
   - *Issue:* `readObject()` instantiates any class on the classpath, and `Class.forName` resolves attacker-supplied type names. There is no allow-list, and token checks run after decoding. Spring is on the classpath, so published Hessian gadget chains apply.
   - *Same flaw on other inputs:* client responses (`HessianSerial.java:559`, `:562`), ZooKeeper node data (`ZkContext.java:873`, `:1096`) and persisted transactions (`FilePersistent.java:118`).
   - *Remediation:* a class allow-list in `Hessian2SerializerFactory` (`HessianSerial.java:570`), checked in `getClassLoader`/`loadSerializedClass` and before `Class.forName` at `:511`. Validate the connect token from a pre-decode header, or reorder so that cheap checks run first.
   - *Verification:* a test that sends a frame naming a non-allow-listed class asserts rejection before instantiation.
2. **Critical: world-writable registry and remote configuration.**
   - *Location:* `Ids.OPEN_ACL_UNSAFE` at `ZkContext.java:225`, `:245`, `:340`, `:402`. Watcher at `ZkContext.java:873` → `config/impl/DefaultConfig.java:127-134`.
   - *Issue:* anyone with ZooKeeper access can:
     - redirect clients to their own host;
     - push arbitrary configuration, which is applied and persisted;
     - read every loaded property, including tokens, because `PropertiesUtils.memory()` is published at `:245`.
   - *Partial mitigation already present:* `ZkFactory` can authenticate the session with digest auth (`zookeeper/ZkFactory.java:24-26`, `.auth` and `.scheme` keys). It has no effect on node access, because every node is still created with `OPEN_ACL_UNSAFE`.
   - *Remediation:* create nodes with `CREATOR_ALL_ACL` on the authenticated session (plus a read ACL for consumers), and publish a redacted configuration view.
3. **High: unbounded frame length (memory DoS).**
   - *Location:* `DefaultServer.java:80`, `:179`; `DefaultConnect.java:84`, `:493`.
   - *Issue:* `LengthFieldBasedFrameDecoder` defaults to a 2 GiB maximum. One peer sending one length prefix can force a huge allocation. The socket buffers also default to `Integer.MAX_VALUE` (`DefaultServer.java:56-58`).
   - *Remediation:* a finite default, such as 16 MiB.
4. **High: ACK table data race and async leak.**
   - *Location:* `DefaultConnect.java:610`, `:600`, `:454`; `AckFuture.java:369`, `:378`.
   - *Remediation:* a `ConcurrentHashMap`. Remove the entry on response arrival and on timeout as well as in `get()`. Fail pending futures in `channelInactive`.
5. **High: failed requests receive no response.**
   - *Location:* `DefaultServer.java:345-353`, `:310`, `:238`.
   - *Issue:* callers hang until the timeout, and executor rejection leaks buffers.
   - *Remediation:* write an error response whenever `request.ack()` is known. Validate the deadline header. On rejection, release the buffer and respond with a busy error.

## Further issues (ordered)

| # | Severity | Location | Issue |
|---|---|---|---|
| 6 | Medium | `DefaultTransaction.java:121-125`, `FilePersistent.java:76`, `:88` | A non-atomic persist and an ignored delete cause a spurious rollback of transactions that succeeded |
| 7 | Medium | `HessianSerial.java:436`, `:488` | 16 or more parameters corrupt the request silently |
| 8 | Medium | `ZkContext.java:1098` | Wrong exception type aborts the whole registry refresh |
| 9 | Medium | `DefaultServer.java:328` | Server exceptions, including stack traces, are leaked to callers |
| 10 | Medium | `AccessTokenContext.java:61` | Fails open when enabled but not configured; the comparison is not constant-time |
| 11 | Medium | `pom.xml:19-23` | Build cannot resolve; not reproducible |
| 12 | Medium | `DefaultTransaction.java:44`, `:49` | Unbounded rollback retries |
| 13 | Medium | `src/` | No tests for the codec, ACK or envelope paths |
| 14 | Low | `Encoder.java:95`, `:103`, `:133` | Unsynchronised map; `uninstall` never removes anything |
| 15 | Low | `AddressReject.java:38` | Reverse DNS on each request; unescaped regex; deny-list semantics |
| 16 | Low | `HessianSerial.java:64-88` | Exception cause chains dropped |
| 17 | Low | `DefaultTransaction.java:221` | `compareTo` contract violation |
