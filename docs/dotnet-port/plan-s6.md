---
title: "Plan: S6 status, configuration and push"
type: plan
status: accepted
accepted: 2026-12-25
date: 2026-12-25
baseline: 630586c
prd: dotnet-port/spec
slices: [S6a, S6b, S6c]
tags: [kepler, dotnet-port, plan]
---

# Plan: S6 status, configuration and push

**Status:** S6a, S6b and S6c signed off by the user on 2026-12-25, with the [decisions](#decisions) as recommended.

This refines the outline slice S6 of the [PRD](spec.md#build-plan). It covers three rows of the [parity matrix](parity-matrix.md): CFG-04, OBS-05 and SEC-04. S9 stays as it is.

**In short:** every node shows who it is and how it is configured, without its secrets. An operator can change 18 settings of a running node. A push is applied as a whole or not at all. **Nothing in this repository sends pushes,** so S6b is only worth building together with a sender (D14).

## Slices

| Slice | Delivers | Rows | Exit test |
|---|---|---|---|
| **S6a** Status and configuration nodes. **Built** | One of each per node, readable by Java, without secrets | OBS-05, SEC-04 | A Java reader decodes both. No secret is in either |
| **S6b** Push | Settings that change while the node runs | CFG-04 | A bad push changes nothing. A good one takes effect with the next call |
| **S6c** Sender, *depends on D14* | A small client that pushes, and says what became of it | CFG-04 | It tells applied, refused and overwritten apart, for .NET and Java nodes |

**Why this order:** S6a only writes, so it cannot change how a node behaves. S6b gives others control over a running node, and needs S6a's node to receive pushes. S6c needs both.

## What I measured

On JDK 8 with live Java nodes and ZooKeeper 3.4.6, 2026-12-25.

**What Java publishes**

| Node | Content | Problem |
|---|---|---|
| `/kepler_configs/<sid>` | A `TreeMap` with 57 to 60 entries, 4 to 7 of them Kepler's. The rest are JVM properties | **Contains the ZooKeeper credential and the access token in plain text** |
| `/kepler_status/<sid>` | `DefaultHostStatus`: sid, pid, host, port, group, application, and a map with 21 entries. Written once per session | **`app_arguments` holds the command line, and with it every secret passed as `-D`.** The [audit](../audits/2026-12-20-backend-audit.md) had not found this one |

Both nodes can be read and written by everyone. Nodes that only consume have them, too.

**What Java does with a push**

| Pushed | Java's result |
|---|---|
| A number, in a `HashMap` or `TreeMap`, name in any case | Applied. The node is deleted and created again with the merged settings |
| **`abc` as the timeout, with a second valid setting** | Both are stored. **Every call then fails with `NumberFormatException`,** until someone pushes a number |
| `abc` as the retry interval | The old value stays in force, but memory and node both say `abc` |
| A null, a value that is no text, no map, no Hessian, nothing | Ignored, with an entry in the log. The node looks as after a success |
| An unknown key | Stored and shown |
| A tag | Shown at once. By the code, calls carry it at once, but the registry has the old one until the next session (`header/impl/TagProcessor.java:28`, `zookeeper/ZkContext.java:338`) |
| **Two pushes without a pause** | **One of the two is always lost, without a trace** |
| Two pushes 2 ms apart | The second fails with `NoNode` (22 of 25), or is lost without a trace (3 of 25) |
| Two pushes 5 ms apart or more | Both applied |

**Two ways for a Java node to lose its nodes for good**

- **A restart with a fixed `sid`:** the entries of the old session still exist, so Java logs a warning and goes on without them. When the old session expires, the node has neither. 26 s later there was still nothing.
- **Somebody deletes the entry:** it does not come back.

## S6a: Status and configuration nodes

### Design

**A second port in the core, beside the registry.** The core says what to show and decides about pushes. The adapter only moves it:

```csharp
/// <summary>Where a node shows what it is and how it is configured, and where others ask it to change.</summary>
public interface INodeBoard
{
    /// <param name="status">Who this node is.</param>
    /// <param name="settings">What it shows of its settings.</param>
    /// <param name="onPush">Gets what somebody has written, and returns what the node shows from then on. Used from S6b on.</param>
    void Show(NodeStatus status, IReadOnlyDictionary<string, string> settings, Func<IReadOnlyDictionary<string, string>, IReadOnlyDictionary<string, string>> onPush);
}
```

This replaces the `ISettingsSource` that the [spec](spec.md#ports) had outlined. A source that only supplies changes could not answer them.

| Point | Behaviour |
|---|---|
| Session | The registry's own. `ZooKeeperRegistry` implements both ports, and its loop already restores what is missing. A second session would double the connections to ZooKeeper |
| Name taken by an earlier session | Tried again with each refresh, until that session has expired |
| Deleted, or replaced by someone else | Written again. Only a node of the own session counts |
| ZooKeeper refuses | A warning. **Never a reason not to start, or not to serve** |
| No credential, no `open_acl` | Neither node is written, with one entry in the log. A consumer needs no credential today, and that stays so |
| Paths | Java's keys `…zkcontext.status` and `…zkcontext.config` are honoured |
| Rights | As for services: the credential writes, everyone reads. Parents are open, as in [ADR 0002](../adr/0002-dotnet-port-architecture.md#exceptions-to-standards) |

**What the configuration node shows:** the Kepler settings that are set and that the port uses, with their profiles, except for secrets. No environment variables, no other settings of the application, and no unknown keys: nobody can tell whether those are secret.

**A key says itself whether it is secret.** Today these are `host.host.token`, `accesstokencontext.token_profile` and `zkfactory.auth`. A test holds the list of all other keys that take any text. It fails for a new one until somebody has said which kind it is.

**What the status node shows:** Java's identity fields, and from its map only what has an equal in .NET and gives nothing away: `system_*`, `env_name`, `env_vm_name`, `env_vm_version`, `app_uptime`. **Not** `app_arguments`, `app_path` or the paths of configuration files. Memory and GC are in the runtime's meters since S7, and Java's values are from the start of the process anyway.

**Why have a status node at all, without Kepler-Admin?** It is the only place that says which host a `sid` belongs to, and the only one where consumers appear. Whoever wants to push needs exactly that.

### Acceptance

| # | Criterion | Checked by |
|---|---|---|
| S6a-1 | A Java reader decodes both nodes with Java's own classes | Interop, both JDKs |
| S6a-2 | With every secret set, plain and with a profile, no node contains its name or its value | Unit, over all of `KeplerKeys.All` |
| S6a-3 | Both nodes return after an expired session, after a deletion, and after a restart with the same `sid` | Contract test, on the fake and on real ZooKeeper |
| S6a-4 | If neither can be written, the node starts and serves, and its services are published | Unit |
| S6a-5 | Without a credential, a consumer writes nothing | Real ZooKeeper |

**What differs from the plan**

- **`onPush` is not there yet.** Nothing would call it before S6b. Until then, whoever has the credential can change what a node shows, and the node does not notice.
- **A deleted entry returns with the next refresh,** after 10 s at most, and not at once. S6b watches the configuration entry, but nothing needs to be faster for the status.
- **Restart with the same `sid` is tested on the fake and on ZooKeeper. A new session and a deletion are not,** because the fake has neither.
- **`restrict_parents` applies to these two parents as well.** A Java node of any kind then does not start, because it cannot create its entries. The README used to name providers only.
- **A consumer has the port `0`, and its machine name as the host if no address suits.** It needs no address that others can reach.
- **An entry over 512 KiB is not written.** ZooKeeper would end the connection at each attempt, and with it everything else that the node does there.
- **`Show` fails for no reason that has to do with ZooKeeper.** It returns at once, and the registry's loop does the work after everything that concerns services.

## S6b: Push

### Design

**The path of a push**

| Step | Rule |
|---|---|
| 1. Read | A Hessian map from text to text, of any map class. Nothing else creates an object |
| 2. Compare | **Only differences from what the node shows count.** A tool that reads everything, edits one line and writes everything back changes one setting |
| 3. May it? | Every difference must be a setting that can change while the node runs. Otherwise **the whole push is refused** (D15) |
| 4. Check | The new settings go through **the same functions as at start:** `CallPolicy.From`, `Protection.From`, `Balancer.From`, the access rules and the limits, for every service and profile. There is no second set of rules that could disagree |
| 5. Apply | One reference is exchanged. Nobody sees half a push |
| 6. Answer | The node shows what is in force now: the merged settings, or the old ones after a refusal. The reason goes to the log, without values |

**What can be pushed** (names as in Java, except for `.budget`, which only .NET has)

| Area | Settings | Takes effect |
|---|---|---|
| Calls | `ackfuture.timeout`, `.timeout_propagate`, `.budget`, `actualinvoker.interval`, `.timeout`, `trace.enabled` | With the next call |
| Choice | `defaulthostcontext.routing`, `loadbalance.location_priority.*` | With the next call |
| Protection | `acktimeoutimpl.demotion`, `maininvoker.threshold_enabled`, `.threshold`, `defaultmockercontext.mock`, `demoteinvoker.demote` | With the next call |
| Provider | `defaultrejectcontext.reject`, `servicereject.reject`, `addressreject.address` | With the next request |
| Registration | `host.priority`, `host.tag` | At once, in the registry as well (D16) |

These are the 18. All others need a restart, as in Java, where a push for most of them is accepted and does nothing. **Some can be pushed in Java and not here:**

| Setting | Why not |
|---|---|
| `accesstokencontext.token_profile` | A pushed secret stands in ZooKeeper, where everyone can read it |
| `zkcontext.export`, `.import` | In Java, they take effect with the next session, at a time nobody chooses. To take a node out of service, push the priority `0` |
| `resourcehandler.resources`, `start.demote_waiting`, the queue sizes | Nobody has needed them yet. Each would be a small addition |

**What a running call sees.** `Settings` stays immutable. A holder has the current one, and each invoker rebuilds what it has derived when that reference has changed. A call reads it once, so what is under way ends by the rules it began with.

**State outlives settings:**

| State | On a push |
|---|---|
| Calls on their way, for `maininvoker.threshold` | Counted on. A lower limit refuses new calls until enough have ended |
| Breakers | Open ones stay open. The limit moves from the breaker to the call that reports its result |
| Connections | A new address rule applies to new connections, and to every request on old ones |

**No push is lost without a trace.** Java deletes its entry and creates it again, and what arrives in between is gone. .NET writes in place, and only if the version is still the one it has read. Otherwise it reads again. A push that another has overwritten can no longer be read, but the version number gives it away, and the log says so. A sender that names the version it has read cannot overwrite anything in the first place.

**Who may push:** whoever has the credential of the node, as [ADR 0002](../adr/0002-dotnet-port-architecture.md#consequences) says already. That includes switching a service off, and changing its reject rules. Two consequences:

- **The credential must not be shared with a Java node.** Java publishes its own, as measured. This holds today, for service entries as well, and the README now says so.
- **With `open_acl`, pushes are refused** (D17). Otherwise anyone who reaches ZooKeeper could change the access rules of a node.

**A push lasts as long as the process.** It survives a new session but not a restart, as in Java without `-Dupdate=true`. What is to last belongs in the configuration ([CFG-05](parity-matrix.md)).

### Acceptance

| # | Criterion | Checked by |
|---|---|---|
| S6b-1 | After each line of the second table above, and after any push with one bad entry, settings and node are as before | Unit for the table, property test against a model |
| S6b-2 | Each of the 18 settings takes effect without a restart | Unit, one case per setting. A test fails if a setting is marked but has no case |
| S6b-3 | During endless pushes that change two settings together, no call sees one of them alone | Property test |
| S6b-4 | A push resets neither the count of running calls nor a breaker | Unit |
| S6b-5 | Of two pushes in a row, none is lost without an entry in the log | Real ZooKeeper, with the pauses measured above |
| S6b-6 | A Java program reads the node, changes one line and writes all of it back. Only that line changes | Interop, both JDKs |
| S6b-7 | After the priority `0` has been pushed to one of two .NET providers, a Java client calls the other one | Interop |
| S6b-8 | An entry that another session has put in the node's place changes nothing | Real ZooKeeper |
| S6b-9 | A call allocates no more than before | `Kepler.Bench`, against `630586c` |

**What differs from the plan**

- **A setting whose switch is off is refused as well,** such as `demoteinvoker.demote` without `demoteinvoker.actived`. It would be shown, and do nothing. The switches themselves are read at the start only.
- **So is a profile that nothing on the node has.** That is a typing error, or meant for another node.
- **Calls that began without any limit are not counted** when a limit is pushed. Counting them would cost every call of every node something.
- **S6b-5 also holds when a reply is lost.** The node then cannot know whether ZooKeeper has carried out its own request, so it compares contents as well as versions. If it cannot tell whether a push was lost, the log says that one may have been.
- **S6b-5 does not cover the end of a session.** If a push arrives after a node has lost its connection, and the session then expires, the entry is gone with the push. The log only says that the session was lost.
- **The node answers every push,** also one that already looks like the answer. Otherwise a sender could not tell the two apart.
- **A push is refused if it and what is there exceed 512 KiB** together. The node could not show the result.
- **S6b-9: 11,105 bytes for each call, and 11,107 before** (mean of three interleaved runs, one caller). The [table](performance.md#with-settings-that-can-change) has the rest.
- **A failed registration is tried again until it succeeds.** The node has the new priority or tag by then, so it cannot take the push back.

## S6c: Sender, if you have none

```csharp
var result = await sender.PushAsync(sid, new Dictionary<string, string> { ["com.kepler.ack.impl.ackfuture.timeout"] = "5000" });
// Applied, Refused, or NotConfirmed after a timeout
```

It reads the node, writes the changes with the version it has read, repeats that if someone was faster, and waits for the answer. The tests of S6b need nearly all of it anyway. It is a class in `Kepler.ZooKeeper`, not a tool with a user interface. One node per call: a loop over all nodes needs a policy for partial success, and that belongs to whoever writes the loop.

| # | Criterion | Checked by |
|---|---|---|
| S6c-1 | It reports applied and refused correctly for a .NET node | Real ZooKeeper |
| S6c-2 | It changes a setting of a live Java node. A Java node never refuses, so the answer is "applied" even for `abc` | Interop |
| S6c-3 | Ten senders at once with different settings: all ten are applied | Real ZooKeeper |

**What differs from the plan**

- **Whoever sends to a Java node says so with `isOpen: true`.** Anyone can write there, and forge the answer. Otherwise the sender accepts only an entry that nobody but the owner of the credential can write.
- **An answer counts only in the entry that the push went to.** Anyone can delete an entry below an open parent and put a copy there, with the same rights, which shows what the sender hopes for. The result is then `NotConfirmed`.
- **The sender marks its push** by the class name of the map, `java.util.LinkedHashMap`, which no node uses for what it shows. Other senders then wait for the answer instead of overwriting the push. Every node can read it.
- **A Java node can miss a push,** because it begins to watch its entry only after it has created it. If a push stays unanswered for 2 s and `isOpen` is set, the next sender writes it again together with its own.
- **A refusal takes half a second longer.** What another tool writes over the push without a version looks the same until the node has answered.
- **A sender that writes again first waits for 0.7 s without a change.** Otherwise two senders whose pushes are refused would keep each other from seeing that. The first attempt is immediate, so ten senders at once do not wait for each other.
- **It refuses to send secrets.** The node would refuse them as well, but by then everyone could have read them.

## Formal skeleton

- **A push is a right-biased union of partial maps:** `s ⊕ p`. Partial maps under `⊕` are an idempotent monoid (a band). `(s ⊕ p) ⊕ p = s ⊕ p`, so reading the same push twice is harmless, and watches may fire as often as they like.
- **It is not commutative.** For two pushes with a common key, the order decides. The version number of the ZooKeeper node supplies that order, and a conditional write is compare-and-set on it.
- **Validity is a predicate on the result, not on the push.** `apply(s, p) = s ⊕ p` if `valid(s ⊕ p)`, otherwise `s`. By induction, every state that can be reached from a valid start is valid. Java checks neither, so `abc` reaches the calls.
- **The current settings are an atomic register.** Each call reads it once, so its value belongs to exactly one point in the order of pushes. That is S6b-3.
- **What the node shows is a projection `π`** that removes secrets. Comparing with `π(s)` instead of `s` makes writing back an unchanged view the identity: `s ⊕ (π(s) ∖ π(s)) = s`.

## Risks

| Assumption | Would be disproved by | Response |
|---|---|---|
| Java's classes read what .NET writes | S6a-1 | Compare with the bytes that the Java nodes have written above |
| Whatever displays these nodes copes with a change in place, where Java deletes and creates | Kepler-Admin, whose source is not here | Delete and create as Java does. The gap then returns |
| Nobody else holds the credential of a .NET node | A Java node with the same one | The README's warning. A node cannot detect it, because only the Java side knows |
| Two additional entries per node are no load for ZooKeeper | A registry with thousands of nodes | One write at start, and one per push. Less than for the services |
| The settings on the list are the ones operators need | Users | Each further one is a mark on the key and a test |

## Out of scope

Persisting pushes (dropped, CFG-05). The Kepler-Admin feeds (OBS-04). Application settings in a push: Java hands them to every `@Config` method, .NET applications have `IOptionsMonitor` with their own sources. Reloading a changed configuration file: the holder of S6b would make that a small addition, but two sources then need an order of precedence, and nobody has asked. Changes to the Java stack.

## Decisions

| # | Question | Recommendation | Alternative |
|---|---|---|---|
| **D14** | Who sends pushes? This repository has no sender | **Build S6c,** unless you have a tool. Without either, S6b has no user | You have one, Kepler-Admin for example: leave out S6c. The tool must use the credential of the .NET nodes. Or nobody will push: build S6a only, and leave CFG-04 open |
| **D15** | A push contains something that cannot be changed while running, or that is unknown | **Refuse all of it.** Otherwise the node would show a value that is not in force, and a typing error would look like a success | Apply the rest, with a warning. Lets one push serve Java and .NET nodes, but is no longer "all or none" |
| **D16** | Does a pushed priority or tag change the registry at once? | **Yes.** That makes priority `0` a way to take traffic off a node without stopping it. Java waits for its next session | Refuse both. Smaller, but then nothing else can do it |
| **D17** | Pushes to a node with `open_acl` | **Refuse them.** The node still shows both entries | Allow them, as Java does. Anyone on the network could then lift the reject rules |

## Housekeeping

- README: the two entries, what can be pushed, and how. [M1 notes](m1.md): one line less among the limits.
- [Wire contract](wire-contract.md) §8: layout of both nodes, and the protocol for pushes. The measurements above move there.
- `ParityCoverageTests` counts S6 as delivered after S6b.
- Reviews: one independent review for each slice, and a security review for S6a and S6b. S6a publishes configuration, and S6b lets others control a node.

## Sign-off

| Item | State |
|---|---|
| S6a, S6b, S6c | Signed off, 2026-12-25 |
| D14 to D17 | Accepted as recommended, 2026-12-25 |
