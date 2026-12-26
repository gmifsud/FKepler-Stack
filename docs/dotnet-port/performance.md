---
title: Performance
type: baseline
status: .NET passes (M1), also with telemetry (S7)
date: 2026-12-23
tags: [kepler, dotnet-port, performance]
---

# Performance

Goal [G6](spec.md#goals-and-success-criteria): the .NET stack is not slower than Java's. The workload, the tolerance and the Java numbers were fixed here before any .NET number existed.

## Workload

`order(Order, List<String>)` of the [oracle](../../dotnet/oracle/src/oracle/OracleService.java), which returns its first argument with its list replaced by the second. The bean has a long, a `BigDecimal`, an enum, a date, a list and a map. Hessian 1 (Java's default serial) over loopback. The client, the provider and ZooKeeper are separate processes on one machine.

| Step | Value |
|---|---|
| Load | Closed loop: each caller sends its next call when the previous one returns |
| Callers | 32, then 1 |
| Each run | A new client process, 10 s warm-up, then 10 s measured |
| Runs | 3. The median counts |

Run it on an idle machine. It takes about three minutes for each stack.

```bash
dotnet/oracle/oracle.sh build
```

```bash
cd dotnet && dotnet build -c Release bench/Kepler.Bench
```

```bash
dotnet/oracle/baseline.sh
```

## Java to Java

Medians of three runs. 4 cores (Xeon, 2.1 GHz), 15 GB, Linux, default JVM settings.

| JDK (collector) | Callers | Calls per second | p50 | p99 |
|---|---|---|---|---|
| **8** (Parallel) | 32 | 39,198 | 733 µs | 2,183 µs |
| | 1 | 4,297 | 189 µs | 726 µs |
| 21 (G1) | 32 | 32,216 | 840 µs | 3,756 µs |
| | 1 | 3,765 | 215 µs | 770 µs |

**JDK 8 is the reference,** because it is faster in every row. On JDK 8, single runs differed from the median by up to 10% in throughput and 11% in p99. On JDK 21 it was up to 20% and 27%.

## Tolerance

.NET to .NET passes if, for both numbers of callers:

- throughput is at least **90%** of Java's, and
- p99 is at most **125%** of Java's.

Both limits are wider than the spread of single runs on JDK 8, apart from throughput, where they are about equal. A result close to a limit needs more runs.

**Compare ratios, not these numbers.** Measure Java again in the same session and on the same machine, because absolute numbers do not carry over. The .NET client must use the same loop and the same order of runs.

## .NET to .NET

**Passes.** Measured at M1, straight after Java on JDK 8 on the same machine. Medians of three runs. .NET 10.0.16 with its default settings (workstation garbage collector).

| Callers | | Java | .NET | .NET / Java | Limit |
|---|---|---|---|---|---|
| 32 | Calls per second | 36,706 | 59,665 | **163%** | ≥ 90% |
| | p50 | 788 µs | 500 µs | 63% | |
| | p99 | 2,225 µs | 1,386 µs | **62%** | ≤ 125% |
| 1 | Calls per second | 2,777 | 6,006 | **216%** | ≥ 90% |
| | p50 | 308 µs | 143 µs | 46% | |
| | p99 | 908 µs | 577 µs | **64%** | ≤ 125% |

The slowest .NET run was faster than the fastest Java run in every cell. Java was slower than in the first measurement above, by 6% with 32 callers and by 35% with one. Even against those older numbers, .NET would pass.

The loop differs in one way: a Java caller is a thread that blocks, and a .NET caller is a task, because that is how each library is used.

## With telemetry

**Passes** (S7-6). The same workload, with OpenTelemetry recording every span and measurement on both sides, and an exporter that drops them. Java, .NET and .NET with telemetry ran one after the other, on JDK 8. Medians of three runs.

| Callers | | Java | .NET | .NET, observed | Observed / Java | Limit |
|---|---|---|---|---|---|---|
| 32 | Calls per second | 38,586 | 63,427 | 59,089 | **153%** | ≥ 90% |
| | p50 | 740 µs | 470 µs | 510 µs | 69% | |
| | p99 | 2,331 µs | 1,292 µs | 1,378 µs | **59%** | ≤ 125% |
| 1 | Calls per second | 3,741 | 9,208 | 7,528 | **201%** | ≥ 90% |
| | p50 | 213 µs | 104 µs | 121 µs | 57% | |
| | p99 | 805 µs | 254 µs | 408 µs | **51%** | ≤ 125% |

Recording everything costs 7% of the throughput with 32 callers and 18% with one, and about 1.5 KB of memory for each call in the client process. A real exporter also needs time to send, and a sampler saves some of it.

```bash
dotnet/oracle/baseline.sh java net observed
```

## With protection

**Passes** (S5c-4). The same workload after S5, with its default settings: time budgets and the share per caller are on, breakers and queues are off. Java and .NET ran one after the other, on JDK 8. Medians of three runs.

| Callers | | Java | .NET | .NET / Java | Limit |
|---|---|---|---|---|---|
| 32 | Calls per second | 36,327 | 59,944 | **165%** | ≥ 90% |
| | p50 | 779 µs | 497 µs | 64% | |
| | p99 | 2,531 µs | 1,418 µs | **56%** | ≤ 125% |
| 1 | Calls per second | 2,914 | 7,221 | **248%** | ≥ 90% |
| | p50 | 279 µs | 124 µs | 44% | |
| | p99 | 936 µs | 508 µs | **54%** | ≤ 125% |

What S5 costs compared with S7 is in its [plan](plan-s7-s5.md#s5c-protecting-the-provider).

## With settings that can change

Since S6b, every call reads the current settings once, instead of what was fixed at the start. Measured with `Kepler.Bench` between `630586c` and S6b, in turns, one caller, 5 s warm-up and 5 s measured, on the machine above. Each value is the mean of three runs.

| | Before | After |
|---|---|---|
| Bytes per call | 11,107 | 11,105 |
| Calls per second | 10,965 | 10,926 |
| p50 | 88 µs | 88 µs |
| p99 | 164 µs | 170 µs |

The runs differ from each other by up to 5%, so only the bytes say something. They are for calls to another node. Calls within the node were not measured.

## What this does not show

- **Latency at a fixed arrival rate.** In a closed loop, a pause delays calls that are then never counted (coordinated omission). The p99 is the service time at a fixed number of callers.
- **A cold provider.** The single-caller runs use a provider that the 32-caller runs have warmed up.
- **The network, or a provider with its own machine.** All processes share four cores.
- **Hessian 2.**
