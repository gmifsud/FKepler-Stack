---
title: Engineering standards index
type: standards
status: accepted
accepted: 2026-12-20
source: docs/audits/2026-12-20-backend-audit.md
tags: [standards, security, kepler]
---

# Engineering standards index

These rules were accepted on 2026-12-20. Each comes from a finding in the [2026-12-20 backend audit](audits/2026-12-20-backend-audit.md).

- **New code must comply.** Existing code that breaks a rule is listed under *Known violations*. Fixing those is separately scoped work, not a reason to block unrelated changes.
- **Rule IDs are stable.** Never renumber or reuse an ID. Retire a rule by marking it *Retired*, with a reason.
- **Exceptions** need an ADR ([convention](adr/README.md)) that names the rule ID.

## When to read

| Changing | Read rules |
|---|---|
| `serial/**`, `protocol/**`, `connection/codec/**`, or anything that turns bytes into objects | SEC-001, SEC-002 |
| `connection/**` | SEC-002, NET-001, REL-001, CON-001, ERR-002 |
| `zookeeper/**`, `config/**` | SEC-001, SEC-003, SEC-004 |
| `ack/**`, or any state shared between Netty event loops and worker pools | CON-001, REL-001 |
| `transaction/**` | SEC-001, REL-002 |
| Any `catch` block, or wrapping an exception | ERR-001, ERR-002 |

## Rules

### SEC-001 — No unrestricted deserialisation of untrusted data

- **Rule:** Data from the network, ZooKeeper or disk may only become instances of types on an explicit allow-list. Do not use `Class.forName` or Hessian/Jackson polymorphic `readObject` on such data without that check.
- **Why:** gadget-chain remote code execution.
- **Known violations:** audit issue 1 (`HessianSerial.java:376`, `:507`, `:511-512`, `:559`, `:562`; `ZkContext.java:873`, `:1096`; `FilePersistent.java:118`).

### SEC-002 — Authenticate before decoding request bodies

- **Rule:** Reject checks (address, connect token, access token) run on data available *before* body deserialisation, such as a pre-decode header or connection state.
- **Why:** otherwise every decoder flaw is pre-authentication.
- **Known violations:** `DefaultServer.java:350`.

### SEC-003 — ZooKeeper nodes carry authenticated ACLs

- **Rule:** Do not use `Ids.OPEN_ACL_UNSAFE`. Nodes are created on an authenticated session with a creator-write ACL. Consumers get read-only access.
- **Known violations:** audit issue 2 (`ZkContext.java:225`, `:245`, `:340`, `:402`).

### SEC-004 — No secrets in published registry or configuration data

- **Rule:** Data written to ZooKeeper, or to any other shared store, excludes tokens, credentials and private keys. Publish a redacted view.
- **Known violations:** `ZkContext.java:245` (`PropertiesUtils.memory()`), and the connect token inside `ServiceInstance` (`ServerHost.java:84`, `ZkContext.java:340`).

### NET-001 — Finite network resource limits by default

- **Rule:** Frame length, socket buffers and queue sizes default to finite, documented values. `Integer.MAX_VALUE` is not a default.
- **Known violations:** audit issue 3 (`DefaultServer.java:56-58`, `:80`; `DefaultConnect.java:84`, `:89-91`).

### REL-001 — Every request with a known ACK gets exactly one response

- **Rule:** Once a request's ACK has been decoded, the server writes exactly one success or error response, whatever fails afterwards. On the client, pending futures fail promptly when their channel closes.
- **Known violations:** audit issue 5 (`DefaultServer.java:348-356`, `:241`), and pending ACKs not failed on `channelInactive` (`DefaultConnect.java:406-410`).

### REL-002 — Durable records are written atomically, and their removal is checked

- **Rule:** Write to a temporary file, fsync it, then rename. Check deletes and log failures at `error`. Replay must tolerate records of operations that already succeeded.
- **Known violations:** `FilePersistent.java:76`, `:88`; `DefaultTransaction.java:121-125`.

### CON-001 — State shared across threads is thread-safe or confined to one thread

- **Rule:** Mutable state touched by both Netty event loops and worker pools is either a concurrent structure or confined to one named thread, with that confinement stated in a comment.
- **Known violations:** audit issue 4 (`DefaultConnect.java:610`); `Encoder.java:62`, `:96`, `:134`.

### ERR-001 — Failures are visible and keep their cause

- **Rule:** A caught `Throwable` or `Exception` that is not rethrown is logged at `warn` or higher. Wrapping exceptions pass the cause along, not just `getMessage()`.
- **Known violations:**
  - `debug`-level swallowing: `admin/Period.java:70`, `DefaultCollector.java:229`, `PropertiesUtils.java:197`, `:225`, `DefaultConnect.java:540`, `DefaultQuality.java:145`, `ZkContext.java:1070`.
  - Lost cause: `HessianSerial.java:64`, `:72`, `:80`, `:88`.

### ERR-002 — Remote callers get stable errors, not internals

- **Rule:** Responses carry a stable error code and a safe message. Stack traces and internal exception types stay in server logs.
- **Decision:** [ADR 0005](adr/0005-callers-get-codes-not-exceptions.md) says which exceptions belong to the contract.
- **Exception:** `com.kepler.failure.remotefailures.disclose=true` sends exceptions as they are. Off by default.
- **Known violations:** none known.
