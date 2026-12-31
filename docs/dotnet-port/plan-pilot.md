---
title: "Plan: pilot, one Java consumer moved to .NET"
type: plan
status: accepted
date: 2026-12-26
accepted: 2026-12-26
baseline: 651a8f8
prd: dotnet-port/spec
slices: [P1, P2, P3]
stages: [R0, R1, R2, R3]
tags: [kepler, dotnet-port, plan, pilot]
---

# Plan: pilot, one Java consumer moved to .NET

**Status:** P1 to P3 [signed off](#sign-off) and built on 2026-12-26, with D23 to D25 as recommended. D22 is open, so the next step is [R0](#r0-choose-the-consumer). **On hold since 2026-12-31:** there are no live Kepler services yet. A [demo](demo-design.md) comes first.

**In short:** one service that only **reads** through Kepler moves to .NET. First it runs in the shadow of the Java one, then it takes over in steps. Java stays ready to take back all calls. The pilot needs three small additions to the port, and one answer that only you have: which service.

**Assumption:** you have a live Kepler estate, or access to one. If not, there is nothing to pilot, and [CI](#decisions) is the better next step: against the oracle, the port has already shown what it can.

## What the pilot has to find out

The tests prove the port against this revision of the Java code and against contracts written for the tests. They cannot answer these questions:

| # | Question | Answered in |
|---|---|---|
| Q1 | Do your deployed Java nodes speak the same wire format as this revision? | R1 |
| Q2 | Can your contracts be written in .NET without loss? | P1, R1 |
| Q3 | Are results the same with real data? | R2 |
| Q4 | Does it last: deployments, lost connections, days of running? | R2, R3 |

**Why a consumer:** no Java node depends on it. A bad provider can stop discovery in every consumer that imports its service ([wire contract, section 8](wire-contract.md#8-registry)). A consumer cannot, for the reason measured next.

## What I measured

On 2026-12-26 with a throwaway application, against a live Java provider on JDK 17. It used the port as NuGet packages from a local folder.

| Case | Result |
|---|---|
| **A .NET consumer without a ZooKeeper credential,** and without `open_acl` | **It writes nothing.** All paths below `/`, with their transaction IDs, are the same before, while it runs and afterwards. Also if the service has no provider |
| Servers 3.4.6, 3.5.10, 3.8.4 and 3.9.3 of ZooKeeper | All cases here gave the same result on each. Until now, only 3.4.6 had been tested |
| ZooKeeper restarts during calls | No call fails. A provider that registers afterwards is found |
| The only connected provider is killed, and another one is there | On each server version one call failed, `CONNECTION_LOST`, and the next one 0.1 s later succeeded. An operation marked `[KeplerIdempotent]` would have been repeated |
| **The contract lacks a field that Java sends** | **The value is lost. No error, no log entry** |
| **A field is misspelt in the contract** | **It is null. No error, no log entry** |
| The class name of a result is wrong | Read all the same, by the names of its fields. For the same reason, a subclass that is not registered is read as its base class, and what it adds is lost (from the code) |
| An enum lacks a member that Java sends | The call fails, and names the member |
| `dotnet pack` with `-p:IsPackable=true` | Works without a change to the code |

**Two consequences**

1. **A separate `zkcontext.root` does not help a consumer.** It would find no providers there. The [M1 notes](m1.md#before-the-first-shared-deployment) recommend it, and that is right for providers only. A consumer without a credential is already without effect on the registry.
2. **Silent loss of fields is the main risk.** Everything else in this table is loud or harmless. A pilot that only counts errors would call this a success.

The second one is not a defect. Ignoring unknown fields is what lets Java add a field without breaking its callers. In terms of types: a record with more fields is a subtype of one with fewer (width subtyping), so reading it is sound, and *what was dropped* is exactly the information that nobody gets. The port should keep the behaviour and report the loss.

I measured results only. For **arguments** the same follows from the code: the writer sends the fields that the contract has. Java leaves the others at their defaults, so a misspelt filter in a query object selects too much, and nobody is told.

## Additions to the port

| Slice | Delivers | Exit test | Needed for |
|---|---|---|---|
| **P1** Contract check | Compares a .NET contract with the Java classes, before any call | Each kind of planted difference is reported, and `OracleContracts.cs` has none but two known ones with `char` | R1 |
| **P2** Drift report | A running node says which fields it drops or never gets, and which classes it does not know | Each silent case above gives one warning and one count | R2 |
| **P3** Packaging | Versioned packages, and a short guide for consumers | An application outside the repository builds from the packages and calls the oracle | R1 |

### P1: contract check

- **A Java part** reads the consumer's own contract jar by reflection and prints the contract as text: service, version, catalogue, operations with their types and exceptions, fields of every class, members of every enum. It needs only the JDK and that jar, and does not initialise your classes.
- **A .NET part** compares this text with the registered contract. You commit the text, and a unit test in the consumer's repository fails if they differ. So the check also holds when somebody changes the contract later.
- **It finds** missing, misspelt and additional fields, different types, wrong class names, missing enum members, and operations or exceptions that do not match. A difference that you want, such as a field that the consumer does not use, goes on a list with a reason.
- **It stays out of the node:** a tool for tests, not a part of what runs in production.

**Learnt while building it:**

- A Java `@Service` without a version is `1.0.0`. `[KeplerService]` without one has an empty version, and finds no provider. The check reports it.
- A subclass of a declared exception does not arrive as its base class, but as a `KeplerException`. The check reports it for every operation that declares the base class.
- Java finds a method by the types that the caller names. So a parameter must fit more exactly than a field: `IEnumerable<T>` does not reach a method that takes a `List<T>`. No `char` reaches one at all, so the check of `OracleContracts.cs` accepts its two operations with a `char`, with this reason.
- A provider sends an exception as itself only if the operation declares it or a base class, or if it is one of Java's own.
- If Java has several operations with the same name, the check compares the one that Java would call, or reports that this is not certain.
- Where .NET has an `object`, a class that is not registered fails the call. The check reports each class that Java can send there.
- If a class has a field with the same name as one that it extends, Hessian sends both, and the last one wins. The check reports it.
- Java cannot say where a value is null, so the check does not either. A null that .NET has no room for fails the call. In an argument, Java can read one as 0.

**Why not generate the .NET contract instead?** It would save typing for many services. For one, it is more work than the contract itself. If the pilot leads to more, the text is the input that a generator needs.

### P2: drift report

- The first time that a payload has a field that the contract lacks, or lacks one that the contract has, there is a warning with the type and the field. The same for a class that is not registered and is read as another. The counter `kepler.contract.mismatches` counts each of them once.
- **Why both P1 and P2:** P1 compares with a jar, P2 with what is deployed. Different versions of a provider can run at once.
- **Limits:** names come from a peer, so their number and length are bounded, and control characters are removed. A call without a mismatch must not allocate more than today; the existing benchmark decides.
- It sees results and exceptions only. Java does not say what it ignored in arguments. That is what P1 is for.

**Learnt while building it:** if a class is not registered, the fields that it adds are not reported as well. They follow from it, and would hide the cause. A field that it lacks is reported, or a misspelt one would stay hidden. The fields that every Java exception has, such as `stackTrace`, are no difference either.

**Measured** on 2026-12-26 with [`Kepler.Bench`](../../dotnet/bench/Kepler.Bench/Program.cs), before and after, in turns: about 10,985 bytes for each call with 16 callers and 11,130 with one, the same on both sides. The decoder alone takes at most 0.1 µs longer, of about 120 µs for a call.

### P3: packaging

- `dotnet pack` with a version, `0.1.0-pilot.N`, to a feed of your choice ([D24](#decisions)). `IsPackable` stays `false` by default.
- A page, [Moving a Java consumer](moving-a-consumer.md): contract, settings, what differs for the caller, how to go back.
- The warning about [open parent nodes](../../dotnet/README.md#registry) only where a node creates any. Today a consumer logs it as well, although it does not concern it.

## Stages

Each stage has an exit that can be checked. **You run R0 to R3,** because I cannot reach your estate. I can help with contracts, settings and what the logs say.

### R0: choose the consumer

| Criterion | Why |
|---|---|
| **It only reads,** and repeating a call does no harm | The shadow in R2 sends each call twice |
| Its result can be compared, for example as a response or a report | Q3 needs something to compare |
| Few operations with simple classes. No `Object` fields, few subclasses | Less that can be lost, and you learn the same |
| Enough calls: some thousands a day | Or R2 takes weeks. See [how many comparisons](#how-many-comparisons) |
| No fork/join, compensation or generic calls | They work, but are not what the first pilot is about |
| Its Java version can keep running next to it | That is the way back |
| It can run on **Linux** | The tests have run on Linux only |

**What to look up.** In the configuration of the consumer and its providers, central settings included:

```bash
grep -rnE 'serialid\.serial|codecheader\.codec|zkcontext\.root|zkfactory\.(host|auth|scheme)|tokencontext|rejectcontext|resourcehandler\.resources|headers\.enabled|host\.host\.tag|alias_(version|catalog)' .
```

| Finding | Consequence |
|---|---|
| `serialid.serial=jackson` at the consumer | Leave it out in .NET. Every Java provider reads Hessian |
| `codecheader.codec` other than `FOUR` | **Stop.** The port supports only 4 bytes, and nothing negotiates it |
| `zkfactory.auth` at the consumer | **Leave it out in .NET.** With it, the node shows itself in ZooKeeper, and Java publishes that credential for everyone to read |
| ZooKeeper that requires TLS or SASL | **Stop.** The port's client offers neither |
| `tokencontext`, `rejectcontext` | Take over the token. Ask the provider's owner to admit the new address |
| `resourcehandler.resources` at a provider | The pilot needs connections of its own. Java admits one fewer than configured |
| Replies over 16 MiB | Raise `com.kepler.connection.codec.codecheader.max_frame` at the consumer |

**Exit:** one consumer has a name, an owner and a way to switch back, and no line above says stop.

### R1: test environment

1. Write the contract, and let P1 check it against the jar that is deployed.
2. Call every operation that the consumer uses, with every declared exception and with a null or empty value for every field that allows one.
3. Stop a provider during calls, then deploy one, then restart ZooKeeper.

**Exit:** P1 has no difference without a reason. P2 is silent. Each failure arrives with the code that the [failure model](spec.md#failure-model) names. **Q1 and Q2 are answered.**

### R2: shadow

The .NET consumer gets copies of real requests. Its results are compared with Java's and then thrown away. Nobody depends on it.

- **Compare what the consumer returns,** not what Kepler delivers. That is what its users see, and it needs no comparison across languages in the Kepler layer.
- **A difference counts only if it stays.** Data can change between the two calls. So if they differ, call both again, up to three times.
- **Start with 1% of the calls,** then raise the share. The providers get each of these calls twice, so tell their owners.

**Exit, all of them:**

- at least 3,000 comparisons for each operation, and no difference without an explanation
- five working days, with at least one deployment of the provider in them
- no more failures than Java, by `error.type` in `rpc.client.call.duration`
- p99 at most 125% of Java's in the same hours, the [tolerance of G6](performance.md#tolerance)
- `kepler.contract.mismatches` and `kepler.registry.invalid_nodes` at zero, or explained

#### How many comparisons

If *n* independent comparisons show no difference, the true rate is below about 3/*n* with 95% confidence: (1 − *p*)ⁿ = 0.05 gives *p* ≈ 3/*n* (the "rule of three"). So 3,000 show that fewer than one call in 1,000 differs. **Real calls are not independent:** the same customer asks the same thing again and again. Rare cases, such as an old record with an unusual field, need their own test in R1.

### R3: take over in steps

5%, 50%, then 100% of the calls, each for at least one full working day. The split is in front of the consumer, in the load balancer for example, not in Kepler. Java stays deployed for two more weeks.

**Exit:** two weeks at 100% within the limits of R2. **Q3 and Q4 are answered.** Then decide about the next consumer, or about the first provider. A provider needs a plan of its own, because the registry is at risk there.

## Going back

| Stage | How | What stays behind |
|---|---|---|
| R1, R2 | Stop the process | Nothing. It has not written to ZooKeeper, and its operations only read |
| R3 | Send all calls to Java again | The same |

**Go back at once, and look for the reason afterwards, if**

- a result is wrong, even one
- failures or p99 stay above the limits of R2 for 15 minutes
- a provider's owner reports overload

## Risks

| Risk | Likelihood | Impact | Response |
|---|---|---|---|
| Fields get lost unnoticed | High without P1 and P2 | High | P1 before the first call, P2 at run time, comparison in R2 |
| Your nodes differ from this revision of the Java code | Medium | Medium: the calls fail | R1. No effect on other nodes |
| Shadow calls overload a provider | Low | High | 1% at first. `com.kepler.invoker.impl.maininvoker.threshold` limits the calls at once |
| An operation that "only reads" does write something | Low | High | Ask the provider's owner in R0. Twice as many calls, for example, can also mean twice as many audit entries |
| The ZooKeeper client is from 2019 | Certain | Medium | It worked with servers up to 3.9.3 (above). It can be replaced behind `IServiceRegistry` |
| A change breaks the port during the pilot | Medium without CI | Medium | [D25](#decisions) |

## Out of scope

Providers. Moving more than one consumer. A generator for contracts. Splitting calls between Java and .NET inside Kepler. Windows. Changes to the Java stack, and so also the late ACK timeout: a Java consumer can take twice its configured time to give up, the .NET one does not. Take that into account when you compare failures in R2.

## Decisions

| # | Question | Recommendation | Alternative |
|---|---|---|---|
| **D22** | Which consumer? | **Only you can say.** Take the dullest one that meets the criteria of R0 | — |
| **D23** | Build both P1 and P2? | **Yes.** Each sees what the other cannot, and together they cover the only silent failure that I found | P1 only. Then nobody notices if a provider is newer than the jar |
| **D24** | How does the consumer get the port? | **Packages in a private feed,** such as Azure Artifacts. They stay within your organisation, so [D5](spec.md#decisions-needed) can wait | A Git submodule with project references. No feed, but the consumer builds the port, with its rules and its SDK |
| **D25** | CI before the pilot? | **Before R2, together with P1.** From then on real calls depend on `master`, and nothing checks it | Later. Then somebody has to run all suites by hand before each package |

## Order

P3 and P1, then R0 and R1, then P2, then R2 and R3. R0 can start today: it needs nothing from the port. Each slice is test-first, reviewed independently and pushed separately, as before.

## Sign-off

| Item | State |
|---|---|
| P1 to P3 | Signed off by the user, 2026-12-26. Built |
| D23 to D25 | Accepted as recommended, 2026-12-26 |
| D22 | Open. Only you can answer it |
| R0 to R3 | Yours to start |
