---
title: "Plan: the Kepler shop"
type: plan
status: accepted
date: 2027-01-01
accepted: 2027-01-01
baseline: f3a0ad6
prd: dotnet-port/demo-design
slices: [L0, L1, L2]
tags: [kepler, dotnet-port, plan, demo]
---

# Plan: the Kepler shop

**Goal:** one command starts a shop of Java and .NET processes on this machine, and a web page shows and breaks it.

**Architecture:** the shop is an ASP.NET Core application. It builds the Java part, starts every other process as its child, makes the traffic, and runs the scenes. What the page shows comes from the traces that Kepler writes, and from what the customers of the shop experience.

**Design:** [demo-design.md](demo-design.md), approved on 2027-01-01 together with this work. Each slice is test-first, reviewed independently, and committed and pushed on its own.

## Constraints

- No change in `dotnet/src` or `src/`. If a scene needs one, stop and report it.
- No new NuGet or Maven package, and nothing that the page loads from elsewhere.
- Everything listens on loopback. `Host` and `Origin` are checked.
- JDK 8 to 21. Java sources compile for Java 8.
- The build of the shop writes only to `dotnet/sample/Shop/target`. The oracle builds in the root `target`, and `dotnet test` runs both at once.

## Review focus

What the design does not say, and how it must end:

| # | Condition | Expected | Test |
|---|---|---|---|
| 1 | A button is pressed twice, or while a scene starts | The second press is refused with 409 and changes nothing | `A_command_during_another_is_refused` |
| 2 | Somebody kills every stock instance | Customers see failures, the page counts them, and a reset mends it | `Without_any_stock_customers_see_failures_until_a_reset` |
| 3 | `JAVA_HOME` is missing, or is JDK 25 | One sentence that says what to do, exit code 1, no stack trace | `JdkTests` |
| 4 | A process ends by itself | The page says so, and "Start" works | `An_instance_that_dies_by_itself_is_noticed` |
| 5 | A browser is too slow to take the events, or goes away | Traffic goes on, and memory does not grow | `JournalTests` |

## Files

All in `dotnet/sample/Shop` unless noted.

| File | Responsibility |
|---|---|
| `Shop.csproj`, `Program.cs` | Starts the shop, or with `stock`, `prices` or `delivery` as first argument, one .NET instance |
| `Contracts.cs` | The .NET contracts of `shop.Stock`, `.Prices`, `.Payments`, `.Delivery`, `.Stage` |
| `NetInstance.cs`, `Roles.cs` | The .NET services, and who is who |
| `java/shop/*.java`, `java/*.xml` | The Java services, and ZooKeeper |
| `java-next/shop/StockLevel.java` | The stock level with one more field, for scene 5 |
| `Estate/Jdk.cs`, `JavaBuild.cs` | Checks the JDK, and builds the Java part if its sources have changed |
| `Estate/ChildProcess.cs`, `Instances.cs`, `ZooKeeperProcess.cs` | Start, stop, kill and watch processes |
| `Estate/LoopbackChannels.cs` | Connects to 127.0.0.1, whatever an instance has published. On WSL2, the loopback interface has a second address. Gone since the library does it ([KP-REG-15](parity-matrix.md#registry-and-discovery)) |
| `Journal.cs` | Everything that the page shows: instances, counters, log. Hands it to listeners |
| `CallWatch.cs` | From traces to the journal. Hears of contract mismatches, too |
| `Traffic.cs` | Customers and orders, and the compensation |
| `Scenes.cs` | The five scenes, putting back, free play. One command at a time |
| `Web.cs`, `index.html` | The HTTP interface, its guard, and the page (L2) |
| `dotnet/test/Kepler.Shop.Tests` | Plays everything through HTTP, as the page does |

## HTTP interface

| Request | Answer |
|---|---|
| `GET /` | The page |
| `GET /api/state` | `{ calls, perSecond, failed, repeated, slowestMs, taken, busy, askTwo, zooKeeper: { pid }, instances: [{ name, service, language, state, pid, calls, lastMs, delayMs }], scenes: [{ number, title, about, step, next, text, isKept }], mismatches: [{ type, field, at }], log: [{ at, text }] }` |
| `GET /api/events` | Server-sent events: `state` as above twice a second, and `call` with `{ instance, service, ms, outcome }` for each call that has ended. `outcome` is `answered`, `failed`, `repeated` or `outrun` |
| `POST /api/scenes/{number}/{step}` | Runs that step, and answers with the scene when it has ended. 409 while another command runs or if it is not the step's turn. 500 if it failed. Step 0 always fits |
| `POST /api/instances/{name}/{kill, start, slow, normal}` | The same for one instance, with the state as the answer. 404 for payments and delivery, 409 if there is nothing to kill or start |
| `POST /api/orders` | `{ number, succeeded, taken, text }` |
| `POST /api/reset` | The state, after everything was put back |

## Tasks

### L0: merge `master`

- [x] Resolve the one conflict, in `spec.md`. The row from `master` describes the package in use.
- [x] All suites pass on JDK 8, 17 and 21. Commit and push.

### L1: the shop without its page

- [x] **Tests first,** in `Kepler.Shop.Tests`. `ShopTests` starts the shop as a process and speaks HTTP. Each test looks at the counters and processes, and never at the text of a scene:
  - `Every_process_runs_and_both_languages_answer` (L-01): eight live process ids, all six instances `up`, and `calls` above 0 for all four of stock and prices.
  - `Scenes_keep_their_promise_in_any_order` (L-02), with `"1 2 3 4 5"`, `"5 4 3 2 1"` and `"kill:stock-net 2"`. Scene 2 (L-03): `repeated` rises, `failed` does not, and the process is gone. Scene 4 (L-04): the order has failed, and `taken` is what it was before. Scene 5: `mismatches` has `shop.StockLevel` and `reserved`, and `stock-java-next` has answered.
  - `A_foreign_host_or_origin_changes_nothing` (L-06): 403, and the instance still has its process.
  - `No_process_outlives_the_shop` (L-05), for SIGTERM and for SIGKILL: every process id is gone within 10 s.
  - The five of the [review focus](#review-focus).
- [x] They fail, because there is no shop.
- [x] Implement in the order of the [files](#files). Then they pass, on JDK 8, 17 and 21.
- [x] CI: one more step in the job `interop`.
- [x] Plant defects, to see that the tests can fail. Independent review. Commit and push.

### L2: the page

- [x] `index.html`, as in the [mock-up](../images/demo-mockup.png).
- [x] L-07 in Chromium: each scene by mouse and one by keyboard, both themes, an empty console, screenshots looked at.
- [x] README: how to start it, what it needs, its measured memory. L-08 from a fresh clone.
- [x] Independent review. Commit and push.
