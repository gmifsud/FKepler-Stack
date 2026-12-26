---
title: "Plan: S9 fork/join, broadcast, compete and compensation"
type: plan
status: accepted
date: 2026-12-25
accepted: 2026-12-25
baseline: 46feb74
prd: dotnet-port/spec
slices: [S9a, S9b, S9c]
tags: [kepler, dotnet-port, plan]
---

# Plan: S9 fork/join, broadcast, compete and compensation

**Status:** [signed off](#sign-off) on 2026-12-25, with D18 to D21 as recommended. All three slices are built.

This refines the outline slice S9 of the [PRD](spec.md#build-plan). It covers the last five open rows of the [parity matrix](parity-matrix.md) that belong to a slice: INV-06, INV-07, INV-08, TXN-01 and TXN-02.

**In short:** one call can go to every tag, to every instance, or to the fastest of several. A failed step of the application gets undone, also after a crash. All of it is on the client: the wire format does not change, and Java providers notice nothing.

**The exit test in the PRD cannot be met as written.** "Never compensates a finished call" is impossible if the process dies between the end of the call and the note of it. [S9b](#what-can-be-promised) says what can be promised instead.

## Slices

| Slice | Delivers | Rows | Exit test |
|---|---|---|---|
| **S9a** All of them | Fork/join over tags, broadcast to all instances | INV-06, INV-07 | A missing tag or instance is a failure, never a result with a gap |
| **S9b** Compensation | Durable records, and steps that get undone | TXN-01, TXN-02 | After `kill -9` at any point: a call whose success the application has seen is never undone, and any other that began is undone at least once |
| **S9c** The fastest | Compete | INV-08 | One slow instance does not slow down the call |

**Why this order:** by evidence of use. Fork/join and compensation work in Java once they are switched on, so somebody may rely on them. Broadcast shares nearly all its code with fork/join. Compete has never worked in Java, and nothing else needs it.

## What I measured

On JDK 8 with live Java nodes and ZooKeeper 3.4.6, 2026-12-25. Three providers: `a` and `b` with a tag of the same name, `c` without one.

**Calls to several instances**

| Case | Java's result |
|---|---|
| Fork/join switched on, headers not | **`[c]`.** The switch does nothing unless `com.kepler.header.headers.enabled` is on as well |
| Fork/join over `a;b` | `[a, b]`. For maps, the last tag wins |
| **Fork/join over `a;zz;yy`,** where nobody has the last two | **`[a, c, c]`.** A tag without a provider falls back to the untagged one, so its data comes twice, without an error |
| Fork/join of an `int` | `ClassCastException`, after all providers have worked |
| One branch fails | The call fails with that exception |
| Fork/join, 66,524 calls over the network | All correct |
| Fork/join with 8 branches in the same process, 261,258 calls | **1 had not returned after 3 s.** The counter of branches goes up without a lock, and down with one (`invoker/forkjoin/impl/ForkJoinInvoker.java:273`, `:293`) |
| Broadcast switched on, three providers | One gets the call, with success for the caller |
| Compete switched on | One gets the call |

By the code, compete would also take the first instance to *finish*, even if it failed (`invoker/impl/CompeteInvoker.java:152`), and could choose the same one twice.

**Compensation**

| Case | Java's result |
|---|---|
| `@Rollback` without importing `kepler-transaction-delegate.xml` | Nothing happens. No other file of Kepler imports it |
| Imported, but not switched on | The call fails, and its file stays for ever. Nobody reads it |
| Switched on, the call fails | Undone after 0.5 s. If that fails: again after 0.6, 0.7, 0.8 s and so on, up to 1.5 s, without an end |
| Killed during the call | Undone after the restart |
| **Its file survives a successful call.** I put a copy back. By the code, this happens if the deletion fails, which nobody checks, or if the process dies just before it | **Undone after the restart.** After a failed deletion, the caller has seen the success |
| **The record cannot be written:** no directory, or an argument that is not `Serializable` | The call does not run, **and is undone all the same** |
| **A second node starts in the same directory,** which by default is the working directory | **It undoes a call that is still running in the first one.** That call then succeeds |
| `delay_times=2`, and undoing keeps failing | Two attempts, then silence. The file stays, so each restart makes two more |
| A file that was cut off | One line in the log at each start. The file stays |

The [audit](../audits/2026-12-20-backend-audit.md) had found the surviving file and the endless attempts, by reading the code. **The other two bold ones are new.**

## S9a: All of them

### Design

```csharp
[KeplerForkJoin]                       // equal arguments for each tag, and the results in one
Task<IReadOnlyList<Order>> FindAsync(string customer, CancellationToken cancellationToken = default);

[KeplerBroadcast]                      // every instance gets it
Task EvictAsync(string key, CancellationToken cancellationToken = default);
```

**One new invoker,** in the core, between the client's guard and the local short cut. Each branch is an ordinary call from there on, with its own attempts, breaker, span and tokens. So the whole counts as one call for `maininvoker.threshold`, as in Java, and a fallback answers for the whole.

| Point | Fork/join | Broadcast |
|---|---|---|
| Branches | One per entry of `forkjoininvoker.tags`, separated by `;`, by profile. Without it, one with the tag of the node, as in Java | One for each instance in the registry that an ordinary call could reach: the first of the wanted tags that anyone has, or else those without a tag |
| Who gets a branch | An instance **with that tag.** No fallback to untagged ones (D19) | Exactly that instance, by its whole identity. Two nodes can have the same configured `sid` |
| Priority `0`, open breaker | As for any call | **Gets it as well.** A node that is out of service for a while still has its cache |
| In the registry, but not connected | Another one with the tag | Tried until the retry time is over, then a failure. Java leaves it out in silence |
| Result | Joined in the order of the tags, whichever comes first | None. The operation must return nothing |
| One branch fails | The call fails at once. The others are given up | **The others go on.** The failure comes at the end, and names every instance that failed |
| Time | One deadline for everything | One deadline for everything |

**Joining.** The built-in `complex` appends lists, sets and arrays, and merges maps, where the last tag wins. Any other result type stops the node at the start instead of failing each call. `equals` sends the same arguments everywhere. Others are registered by name, as in Java:

```csharp
kepler.AddFork("by-region", (arguments, tag, index) => …)
      .AddJoin("sum", (left, right) => (int)left! + (int)right!);
```

**The failure code of the whole.** `UNAVAILABLE` promises that nothing has run, and others rely on it: an ordinary call is repeated then, and a fallback answers. So the whole has it only if *every* branch does. If one ran and another reached nobody, the code is `INTERNAL`, with the failures of the branches inside. An exception that the operation declares comes through as itself.

**What broadcast does not promise.** It reaches the instances that the registry lists when the call begins. One that starts a moment later misses it. If the caller dies halfway, some have the message and others do not. Whoever needs more needs a log or a queue, not a call.

### Acceptance

| # | Criterion | Checked by |
|---|---|---|
| S9a-1 | Three tags on Java and .NET providers give one joined result, in the order of the tags whatever the order of arrival | Unit with every order, interop on both JDKs |
| S9a-2 | A tag that nobody has fails the call, also if untagged instances are there | Unit, and interop with the case measured above |
| S9a-3 | A broadcast reaches every instance once, also with priority `0`, an open breaker, or two nodes with the same `sid` | Unit |
| S9a-4 | One instance out of three fails or is not connected: the other two have the message, and the failure names the third | Unit, and interop |
| S9a-5 | The whole is `UNAVAILABLE` only if no branch can have run. A fallback never answers a call that ran in part | Property test over all combinations of codes |
| S9a-6 | No call outlasts its deadline or never returns, whatever the branches do | Property test with random ends |
| S9a-7 | A call without these attributes allocates no more than before | `Kepler.Bench`, against `46feb74` |

**What differs from the plan**

- **More codes than `UNAVAILABLE` and `INTERNAL`.** If all failed instances of a broadcast have the same code, the whole has it, unless it promises that nothing has run and something may have. A broadcast that ran out of time says so. A fork/join has the code of the branch that failed first, with the same exception.
- **Whether something ran is counted, not derived from codes.** When one branch of a fork/join is refused, the others are given up, and have no code. Each branch therefore notes when a request leaves and when it is refused.
- **Without tags, or with `CallContext.Instance`, a fork/join is one ordinary call,** which may fall back to untagged instances.
- **A broadcast to the node itself takes the network.** The local short cut would answer every branch.
- **One target for each address, not for each entry of the registry.** A provider that crashed and is back is listed twice until its old session ends. Both entries lead to the same process, which would run the operation twice.
- **A local branch notes that it begins before it looks for the last time whether the call is over.** The other way round, a call could report `UNAVAILABLE`, let a fallback answer, and run the operation all the same. The independent review found this, and a test now stops the branch just before it begins. The order of the two steps itself rests on an argument: each side writes before it reads, so at least one of them sees the other.
- **S9a-7 needed a correction.** An ordinary call cost 24 bytes more at first, because of what an `async` method keeps. Now both builds need 11,145 bytes (one caller, three runs each, differences up to 5).
- **The tags cannot be [pushed](plan-s6.md#s6b-push).** Java reads them for each call, so there they can.

## S9b: Compensation

### Design

```csharp
public sealed class CancelPayment(IPaymentService payments) : ICompensation<Payment>
{
    public Task CompensateAsync(Payment payment, CompensationContext context, CancellationToken cancellationToken) =>
        payments.CancelAsync(context.Id, cancellationToken);
}

kepler.AddCompensation<Payment, CancelPayment>("cancel-payment");   // the name stands in the files, so it must not change

public sealed class Checkout(IPaymentService payments, Undoable<Payment, CancelPayment> step)
{
    public Task<Receipt> PayAsync(Payment payment, CancellationToken cancellationToken) =>
        step.RunAsync(payment, (id, ct) => payments.PayAsync(id, payment, ct), cancellationToken);
}
```

**A method call instead of an interceptor.** Java wraps any Spring bean with a marked method. .NET has no such hook without a further dependency, and a proxy that silently does nothing when somebody calls the class directly is what makes `@Rollback` do nothing without its XML file. Here the step, its data and what undoes it stand in one place, and the compiler checks the types.

**The order of things**

| Step | Rule |
|---|---|
| 1. Record | Written to a temporary file, `fsync`, renamed, and the directory `fsync`ed (REL-002). **If that fails, the step does not run, and nothing is undone** |
| 2. Run | With the `id`, so that the provider can recognise a repetition, and so that undoing can refer to it |
| 3a. Success | **Noted in the file and `fsync`ed before the application hears of it.** Then the file is deleted. If the deletion fails, the note is still there |
| 3b. Failure | Any exception, cancellation and deadline included. The application gets it at once, and undoing starts in the background |
| 3c. The note fails | Counts as a failure, and is undone. Otherwise the application would hear of a success that a restart takes back |
| 4. Undo | Until it succeeds, then the file goes. The handler learns why: the step failed, or the process ended |
| At the start | Whatever has no note of success is undone |

### What can be promised

Between "the provider has finished" and "the note is on the disk" there is always a moment in which the process can die. No protocol on one side closes that gap: it is the two generals' problem. So the promise has two halves:

- **Safety:** a step whose success the application has seen is never undone.
- **Liveness:** every step without a note of its success is undone at least once, as long as the file is there and the handler can succeed.

**What that asks of a handler.** The README will say so in these words:

| It must cope with | Because |
|---|---|
| Being run twice | The process can die after it has finished, and before the file is gone |
| A step that never ran | The call may never have reached the provider |
| **A step that is still running** | After a timeout, the provider may still be working. The first attempt comes after `delay_interval`, but nothing guarantees that this is enough. The provider should remember the `id` as cancelled |

### The rest

| Point | Behaviour |
|---|---|
| Format | JSON with a version, `System.Text.Json`. The file has the **name** under which the handler is registered, **never the name of a type** (SEC-001). An unknown name is an error in the log, and the file stays |
| Data that JSON cannot bring back, such as a property without a setter | Noticed before the step runs: what was written is read and compared |
| Headers and tag of the call | Recorded and restored, as in Java, without secrets. The deadline is not: undoing has its own time |
| Damaged file | Cannot be a step that began, unless the disk is at fault. Reported once at each start, kept |
| Directory | `filepersistent.dir` must be set. No default: the working directory of a container is gone after a restart |
| **Two nodes, one directory** | **The second one does not start.** The first holds a lock, which ends with its process, also after `kill -9` (tried out). Network drives may not support it |
| Rights | Only the owner can read files and directory. They have the arguments in plain text |
| Java's files in the directory | A warning at the start with their number. They cannot be read: [drain them first](parity-matrix.md) |
| Pauses | `delay_interval` at first, 0.5 s by default. Then it doubles, up to a minute, with jitter (D20). `interval_adjust` and `interval_max` described Java's steps of 0.1 s, and are not used |
| Slots | `defaulttransaction.thread` at once, 1 by default. Pauses take no slot, so one that keeps failing does not hold up the others |
| Shutdown | An attempt that runs is cancelled. The file stays for the next start |
| Metrics | Records that are open, the age of the oldest, attempts by result. The age is the one to put an alert on |

`ICompensationStore` is the port, as the [spec](spec.md#ports) says. The file adapter needs only the base library, so it goes into `Kepler.Hosting`. The state machine and the pauses are in the core, and are tested without a disk.

**What it costs:** 0.5 ms per step here (median of 400, p99 0.9 ms), against 0.15 ms for a write as in Java, which can be lost. That is a virtual disk. Real ones range from less than 0.1 ms to over 10 ms.

### Acceptance

| # | Criterion | Checked by |
|---|---|---|
| S9b-1 | `kill -9` at each point between the steps, then a restart: both halves of the promise hold | A real process, killed at each named point, and at random ones under load |
| S9b-2 | The same for every failure of the disk: no space, no right, a file cut off at any byte | Unit, on a store that fails on demand |
| S9b-3 | A record that cannot be written means no step and no undoing. A note that cannot be written means a failure and undoing | Unit |
| S9b-4 | A second process in the same directory does not start, and undoes nothing. After the first was killed, it does | Two real processes |
| S9b-5 | A handler that fails for ever has at most one attempt a minute in the end, and holds up no other | Unit, on a manual clock |
| S9b-6 | A file cannot make the node create a type that nobody registered | Unit, security review |
| S9b-7 | No secret header is in a file, and nobody else can read it | Unit, on Linux for the rights |

**What differs from the plan**

- **The last pause is one to two minutes,** not up to one. The setting is the least that a pause takes, and as much again is added at random. S9b-5 asks for at most one attempt a minute.
- **A test cannot show that `fsync` is called.** What a process has written survives `kill -9` without it. I traced the system calls of one step once: write, `fsync`, rename, `fsync` of the directory, the step, the note, `fsync`, deletion, and only then the answer.
- **If the application has seen a step fail, it is undone, whatever the file says.** The disk can refuse a note and keep it all the same.
- **What the application saw fail is what counts, so a note that fails must not stay.** It is cut off, and if any part of that fails, `failed` is written behind whatever is there. If the disk refuses that as well, and the process dies before the step is undone, the next start takes it for a success. The reviews found that the first version only cut, and that the second wrote the note again if only the `fsync` after the cut had failed.
- **The second half of the promise is about the note, not about the application.** If the process dies between the note and the answer, the step stands.
- **An interval of more than a minute stays as it is,** instead of being cut to a minute.
- **A handler cannot hold up the shutdown,** neither by what it registers for its cancellation nor by hanging. A disk that hangs cannot do so for ever: the attempts and the store each wait 5 s at most when the container is disposed, and the lock then ends with the process.
- **The log gets no text of an exception about a file's content,** only its type. The text can quote arguments.
- **The owner of the directory is not checked,** and links are followed. Whoever can write there chooses what the node undoes. .NET has no call for the owner, and the README asks for a directory that belongs to the node alone.
- **Files are written on threads of the pool.** A slow disk with many steps at once keeps those threads from other calls. Not measured.
- **A handler can be registered under one name only.** `Undoable<TArguments, TCompensation>` could not tell two apart.
- **`delay_max` of Java is not used.** It limits how many steps may wait to be undone, without a limit by default. Java forgets the others until the next start. Here, a step that waits costs an identifier and a timer, and its data stays on the disk.

## S9c: The fastest

```csharp
[KeplerCompete(Span = 2), KeplerIdempotent]
Task<Price> QuoteAsync(string article, CancellationToken cancellationToken = default);
```

| Point | Behaviour |
|---|---|
| Place | Below the local short cut. If the node has the service itself, it answers alone, and does not compete with itself |
| Instances | `Span`, or `competeinvoker.span`, or all there are if fewer. **Different ones** |
| Winner | The first **answer:** a result, or an exception that the operation declares. Any other failure only counts if all have failed. Java would take the first to finish |
| Losers | The caller stops waiting. The provider is not told, because Kepler has no message for that. The budget ends its work, if it is a .NET one |
| Breakers | Losing is not a failure of the instance |
| Start | An operation without `[KeplerIdempotent]`, or a one-way one, stops the node: it runs several times by design |

**It multiplies the load by `Span`,** also when nothing is slow. That is why it is the last slice.

| # | Criterion | Checked by |
|---|---|---|
| S9c-1 | One of three instances hangs: no call waits for it | Unit, and interop with a Java provider that sleeps |
| S9c-2 | A failure never beats a result that still comes. If all fail, the call does | Property test over all orders |
| S9c-3 | Two branches never go to the same instance | Property test |
| S9c-4 | Losing opens no breaker, and leaves no waiting call behind | Unit |

**What differs from the plan**

- **A branch owns every instance it has tried, until the call ends,** by address. Otherwise a repeated attempt could go where another branch already is, and a provider that is listed twice after a crash would compete with itself.
- **A branch that finds everything taken gives up, unless it is the last one.** The last does what an ordinary call would: it waits for an instance, and may go wherever those that gave up have been. The review found that otherwise the loss of all connections ended the call at once, while an ordinary one survives it. No branch goes to instances with a tag that suits less because the better ones are taken.
- **There are never more branches than suitable instances,** so there are no branches that must fail, and none that show up as failures in the metrics.
- **If all fail, the caller gets the first failure that does not promise that nothing has run.** Such a promise speaks for one instance only. If all promise it, it holds. `UNAVAILABLE` then goes first, whatever the order was, so a fallback can answer, as with a broadcast.
- **Losing is no failure even at the last moment.** A cancellation within 50 ms of the deadline looks like a timeout to the breaker, so losers are left out before it judges.
- **With `roundrobin`, only the first branch uses a turn.** If each did, one of three instances would get every call, and another a third of them.
- **An instance that always hangs is never suspended by these calls,** because they always end before its time is over. The README says so.
- **`Span` cannot be [pushed](plan-s6.md#s6b-push),** as with the tags of fork/join.

## Formal skeleton

- **The three patterns are folds over the same set of branches, with different monoids.** Fork/join folds results with `⊕`, broadcast folds successes with `∧`, compete folds answers with "first defined". The empty fold is the unit, and for fork/join that is exactly the trap: a missing shard would look like an empty one. So a branch without a provider is a failure, not a unit.
- **Joining is associative, not commutative.** Concatenation is a free monoid, and merging maps is a right-biased union. Folding in the order of the tags makes the result independent of the order of arrival. A custom `join` must be associative only if someone wants to nest it.
- **"Nothing has run" is a homomorphism to `∧`.** `safe(x ∥ y) = safe(x) ∧ safe(y)`. Taking the code of the first failure instead breaks it, and then a repeated call or a fallback runs work twice.
- **Compensation is a write-ahead log for one step.** Intent before effect, outcome before acknowledgement. The outcome is a write-once register with three values: none, success, undone. Recovery is idempotent, because it reads that register and never the world.
- **At least once is the best there is.** Exactly once needs the effect and the note to be one atomic step. The `id` moves the missing part to the provider: at least once, together with a provider that recognises repetitions, has the effect of exactly once.

## Risks

| Assumption | Would be disproved by | Response |
|---|---|---|
| Nobody wants fork/join to fall back to untagged instances | A service whose untagged nodes hold the rest of the data | Begin the tags with an empty entry: `;a;b` has one more branch, for the untagged ones |
| Handlers cope with a step that is still running | A provider that does not remember cancelled ones | Only the application can solve it. The README says it, and the handler gets the `id` |
| `fsync` reaches the disk | Cheap or virtual disks that lie | Nothing helps against a power failure then. The promise for a killed process does not depend on it |
| A directory can be `fsync`ed | .NET has no call for it, so this needs `fsync` of the C library on Linux and macOS. Windows has no equal, so the last records can be missing after a power failure there | S9b-1 covers killed processes. **A power failure is not tested** |
| A broadcast is small, and goes to few | Large arguments to hundreds of instances: each gets its own copy in memory | Documented. A limit on branches would be a small addition |

## Out of scope

- **A delay before the second competitor** ("hedged requests", Dean and Barroso, *The Tail at Scale*, 2013). It keeps most of the gain for little additional load, and is what I would use instead of compete. It is a small addition to S9c once somebody has a latency problem to measure it against.
- **Results with a gap,** marked as such. Java's quiet exceptions leave them out without a mark.
- **Sagas of several steps.** Each step has its own record. If one step runs within another, both are undone if both fail. In Java, the inner one has none.
- **Telling a provider to stop.** The wire format has no message for it.
- **The Java stack.** Its defects above stay. The two about undoing calls that run, or never ran, are the serious ones.

**Keys that .NET does not use:** both `.cancel` (in Java, they only end the waiting), `interval_adjust`, `interval_max`, `delay_max`, `filepersistent.max`, `.buffer`, `.prefix` and `persistents.name`. Only an identifier stays in memory for each record, so there is no queue to limit.

## Decisions

| # | Question | Recommendation | Alternative |
|---|---|---|---|
| **D18** | An operation is marked, but its switch is off, as it is by default ([D1](spec.md#decisions-needed)). What does a call do? | **It fails, and names the key.** For compensation, too. Otherwise one instance out of five gets the message, or one part of the data comes back, and both look like a success. Compete is the exception: an ordinary call has the same result | Call one instance, as Java does, with a warning at the start. Or no switch: the attribute alone decides. Simpler, but drops Java's key |
| **D19** | Fork/join has a tag that no instance has | **The call fails** | Fall back to untagged instances, as in Java. The measured result has their data once for each missing tag |
| **D20** | How long does a node try to undo a step? | **Without an end, with growing pauses, up to a minute.** `delay_times` sets a limit if you want one. After it, the file stays, and the next start tries again. The [matrix](parity-matrix.md) says "bounded retry": this bounds the rate, not the number | A limit by default. A provider that is away for longer then leaves steps that nobody undoes until a restart |
| **D21** | Is compete worth building? It has never worked in Java, so no one can rely on it | **Yes, as the last slice.** It is small, and you asked for parity with what Java intended (D1) | Drop INV-08 from the matrix. I would not miss it: see hedged requests above |

**One search helps with all of them:** `grep -rE 'forkjoininvoker|broadcastinvoker|competeinvoker|defaulttransaction' ` over the configuration of your services. What is not there is not in use, because all four are off by default.

## After S9

Every row that belongs to a slice then has a test. Two rows with "Keep" or "Fix" had no slice: JSON (WIRE-04, [D10](plan-s8.md#decisions)) and the feeds for Kepler-Admin (OBS-04, [D4](plan-s7-s5.md#decisions)). **The user dropped both on 2026-12-26, so [G2](spec.md#goals-and-success-criteria) is reached.** `ParityCoverageTests` now fails if a row to be ported has no slice.

## Housekeeping

- README: a section for each slice, and what a handler must cope with. [M1 notes](m1.md): the last line among the limits goes, and REL-002 applies.
- `ParityCoverageTests` counts S9 as delivered after S9c, or after S9b if D21 drops INV-08.
- PRD: the exit test of S9 gets the wording above.
- Reviews: one independent review for each slice, and a security review for S9b, because it reads files and stores arguments.

## Sign-off

| Item | State |
|---|---|
| S9a, S9b, S9c | Signed off by the user, 2026-12-25 |
| D18 to D21 | Accepted as recommended, 2026-12-25 |
