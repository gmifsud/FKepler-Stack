---
title: "Design: the Kepler shop, a live demo"
type: design
status: accepted
date: 2026-12-31
accepted: 2027-01-01
baseline: 70956c9
prd: dotnet-port/spec
slices: [L0, L1, L2]
tags: [kepler, dotnet-port, design, demo]
---

# Design: the Kepler shop, a live demo

**Status:** approved on 2027-01-01. The [plan](plan-demo.md) has the progress.

**In short:** one command starts a small shop on your own machine, made of Java and .NET processes that talk through Kepler. A web page shows each call as it happens, and has buttons to break things.

## Why

There are no real Kepler services yet, so the [pilot](plan-pilot.md) has nothing to move. A demo shows people what Kepler does, before anyone has to build on it.

**Audience (assumed):** technical people who do not know Kepler. Somebody shows it to them, or they try it alone, for about five minutes.

| | |
|---|---|
| **Goals** | See each of five behaviours happen, for real, within a minute each. Try things out of order without breaking the demo. Start with one command |
| **Non-goals** | A template for production. Load tests. Every feature of Kepler. Hosting it for others. The Java consumer and the shadow stage of the pilot |
| **Anti-goals** | Anything on the page that is staged. If a call is drawn, it took place, and every number is counted. A demo that quietly rots, because no test plays it |

## What people see

![Mock-up of the page: five scenes on the left, calls flowing to six instances in the middle, counters and a log on the right](../images/demo-mockup.png)

The figures in the picture are invented. The button "No couriers" in it became scene 4. The page is in English, has a light and a dark theme, and never relies on colour alone.

**Traffic.** Five customers a second look at an article. That is one call for the stock and one for the price. "Place an order" adds a payment and a delivery.

| Service | Instances | Notes |
|---|---|---|
| Stock | `stock-java`, `stock-net` | Reading, so a call can be repeated |
| Prices | `prices-java`, `prices-net` | Has two operations with the same answer: one asks one instance, the other asks two and takes the first answer |
| Payments | `payments-java` | Keeps what it has taken in memory, so there is only one |
| Delivery | `delivery-net` | Can run out of couriers |

With the shop itself and ZooKeeper, that makes eight processes. Scene 5 adds a ninth.

### The five scenes

Each has one button that starts it, and one that puts things back. The text of a scene is made from what was measured, so it can also say that something did not work.

| # | Scene | What the button does | What the viewer sees |
|---|---|---|---|
| 1 | Two languages, one service | Stops one of the two languages for stock and prices, on request | Before: calls go to both. After: everything goes on with the other one |
| 2 | Kill an instance | Slows `stock-java` down, waits until a call is on its way to it, and kills the process | That call is repeated at `stock-net`. No customer sees an error. Started again, it gets calls again |
| 3 | One slow supplier | Makes `prices-java` take 800 ms. A second button makes the shop ask two at once | About half the prices take 800 ms. Then none does |
| 4 | Undo a payment | Takes the couriers away, and places an order | The payment is taken, the delivery is refused, and the payment is given back about a second later |
| 5 | Contracts drift apart | Starts `stock-java-next`, whose stock level has one more field | Its answers are used, and the shop warns that it does not know the field |

**Limits that the page must state,** because they are how Kepler works:

- **Scene 4:** Kepler undoes a *step* that did not succeed. It does not look back at steps that did. So payment and delivery are one step here, and undoing it returns the payment.
- **Scene 3:** asking two doubles the load on the suppliers.
- **Scene 5:** a difference is reported once for as long as the shop runs. Played again, the scene says that it was reported before, and when.

**Free play.** Each stock and price instance has buttons to kill, start and slow it down. "Reset" returns everything to the beginning.

**In any order.** A scene that starts first puts back what an earlier one or free play has changed, and says so. Otherwise scene 2 could kill the last stock instance, and its promise would be false. Only one scene runs at a time. While one starts or things are put back, all other buttons are off. After that, free play is allowed at any time, and the scene reports what really happened. If nothing has to be started again, putting back takes no noticeable time. Otherwise the viewer waits for that process.

## Approaches

| | Trade-off | |
|---|---|---|
| **A. Live web page** | The most convincing, and people can try things. The most work | **Chosen on 2026-12-31** |
| B. Terminal tour | Quickest. Reads like a log | |
| C. Standard monitoring tools | Shows that Kepler fits into normal operations. Needs containers, and shows graphs instead of Kepler | |

## How it works

```text
 browser ◀─ events ─ shop (.NET) ── Kepler ──▶ stock, prices, payments, delivery
         ── clicks ▶   │ starts, watches and kills ▲
                       └───────────────────────────┴── ZooKeeper
```

| Part | Decision | Why |
|---|---|---|
| Place | `dotnet/sample/Shop`, in `Kepler.slnx`. It refers to the projects of the port and not to packages | Packages are not published anywhere. Built with everything else, it cannot rot unnoticed |
| Command | `dotnet run --project sample/Shop`, from `dotnet/`. It builds the Java part itself if that is missing or out of date, and then prints the address of the page | One command. It needs the .NET SDK, Maven and `JAVA_HOME`, a JDK from 8 to 21 |
| Processes | The shop is parent of all others. Each has its standard input tied to the shop, and ends when that closes | Nothing is left behind, also if the shop is killed |
| Who answered | From the traces that Kepler already writes: each call names its instance when it has ended, and each repeat the one that failed. So a dot is drawn once the answer is there | **No change to the library.** The page shows what any application can see |
| Drift | Through an `IContractObserver` of the shop. It replaces the one of the library, so it also writes the log and calls `NodeTelemetry.Mismatched` for the count. It learns the class and the field, but not which instance sent them, and the page claims no more | The public way |
| Slowing down | A small service that every instance has, called with `CallContext.Instance`. It also tells when a call has arrived, which scene 2 waits for, because a trace shows a call only at its end | No second channel. It shows how to reach one instance |
| Couriers | An operation of the delivery service | There is only one delivery instance |
| Page | One HTML file with plain JavaScript, no library and nothing from the internet. Events arrive as server-sent events | Nothing to build, and it works offline |
| Java part | Own sources next to the shop, not those of the test oracle | A demo must not change with the tests |

**Only this machine.** Kepler decodes whatever it is sent, and the page kills processes. So the page, ZooKeeper and all instances listen on loopback only. The page also refuses requests with a foreign `Host` or `Origin`, or else any web site that you visit could press its buttons.

**If the library needs a change** to make a scene work, that is a finding. It is reported, and not slipped in with the demo.

## Done when

| ID | Criterion | Check |
|---|---|---|
| L-01 | After the one command, all eight processes run, and both languages answer stock and price calls | Test |
| L-02 | Scenes 1 to 5 end as in the table: in this order, again in the reverse order without a reset, and scene 2 after `stock-net` was killed by hand | Test, through the same HTTP requests as the page |
| L-03 | In scene 2, at least one call is repeated, and none fails for a customer | Test |
| L-04 | In scene 4, the amount taken is the same as before the order, and the customer was told that it failed | Test |
| L-05 | When the shop stops or is killed, no process is left after 10 s | Test |
| L-06 | A request with a foreign `Host` or `Origin` changes nothing | Test |
| L-07 | The page shows each scene without errors in the console, in both themes, and can be used by keyboard | By hand in Chromium, with screenshots |
| L-08 | Someone who has only the README gets it to run | By hand, from a fresh clone |

The tests are a project of their own and run in CI with the interoperability tests, on JDK 8, 17 and 21.

## Slices

| Slice | Contents |
|---|---|
| **L0** | Merge `master`, with the ZooKeeper fix `054b0ab`. One conflict, in [spec.md](spec.md). All suites pass |
| **L1** | The shop without a page: processes, traffic, scenes, their HTTP interface and tests (L-01 to L-06) |
| **L2** | The page, the README and the checks by hand (L-07, L-08) |

## Risks

| Risk | Answer |
|---|---|
| Five JVMs on a small laptop | Each gets a small heap. The README states the measured memory |
| The first start downloads from Maven Central | The console says so. Later starts need no network |
| Windows without WSL | The shop starts processes itself, without shell scripts, so it should work. **It is not tested there,** and the README says so |
| JDK 25 | Kepler does not compile with it ([build and run](../build-and-run.md)). The shop says so at once |

## Left to the builder

Names and layout of classes, wording of the page, how a scene waits for its result, ports, heap sizes, and how the page draws a call.
