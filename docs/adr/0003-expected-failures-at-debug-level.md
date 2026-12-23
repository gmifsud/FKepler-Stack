---
title: "0003: The .NET port logs expected failures at debug level"
type: adr
status: Accepted
date: 2026-12-23
accepted: 2026-12-23
rules: [ERR-001]
supersedes: null
tags: [adr, dotnet-port]
---

# 0003: The .NET port logs expected failures at debug level

## Context

ERR-001 wants every caught exception that is not rethrown in the log at `warn` or higher. Java lets a service mark exceptions that are ordinary outcomes (`@QuietThrowable`, `@QuietMethod`), and does not log those (`service/impl/QuietExceptions.java:103-116`). Parity row KP-RES-14 keeps that. At `warn`, an ordinary outcome of a busy service would bury the real failures.

The owner accepted the debug level with [slice S7](../dotnet-port/plan-s7-s5.md#s7-observability). This record names the rule that it departs from.

## Decision

**A service failure that `[KeplerExpected]` covers, and that the operation does not declare, is logged at debug level with its cause.** Every other one stays at error level. A declared failure (`[KeplerFault]`) is not logged at all, because its caller gets it as it is.

The exception holds only for `ServerLog.OperationFailed` in the .NET port. ERR-001 applies unchanged everywhere else, the Java stack included.

## Alternatives considered

| Option | Why not chosen |
|---|---|
| Log at `warn` | Meets ERR-001, but the marker would then only change metrics. The log is what Java's marker is for |
| Do not log at all, as in Java | The caller learns only that the service failed. Without a log line, nobody could find out why |

## Consequences

- **Positive:** alerts on the log see real failures only.
- **Cost:** with the usual log level, a wrongly marked exception leaves no line. It stays visible in the metrics: `rpc.server.call.duration` (`rpc.client.call.duration` for a call within the node) counts it under its type, in `kepler.expected_failure`.
- **Verification:** `TelemetryTests.An_expected_failure_is_logged_for_debugging_only`.
