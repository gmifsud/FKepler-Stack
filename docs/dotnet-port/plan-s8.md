---
title: "Plan: S8 generic server, validation, JSON"
type: plan
status: accepted (S8a, S8b)
accepted: 2026-12-24
date: 2026-12-23
baseline: 6e274f2
prd: dotnet-port/spec
slices: [S8a, S8b, S8c]
tags: [kepler, dotnet-port, plan]
---

# Plan: S8 generic server, validation, JSON

**Status:** S8a and S8b signed off by the user on 2026-12-24, with the [decisions](#decisions) as recommended. Both are built. S8c (JSON) was not built, and was dropped on 2026-12-26. What differs from the plan is noted there.

This refines the outline slice S8 of the [PRD](spec.md#build-plan). It covers three rows of the [parity matrix](parity-matrix.md). S6 and S9 stay as they are.

**In short:** build generic calls and validation now. Build JSON only if one of your nodes uses it: Java's own JSON fails for most structured data, and one search in your configuration settles the question (D10).

## Slices

| Slice | Delivers | Row | Exit test |
|---|---|---|---|
| **S8a** Generic server. **Built** | Callers without a contract can call a .NET provider | INV-10 | The two open rows of the expected-results table (`generic-array`, `generic-map`) pass from Java and from .NET |
| **S8b** Validation | A validator port, and an adapter for DataAnnotations | INV-15 | Invalid arguments never leave a validating caller, and never reach a validating service |
| **S8c** JSON, *only if D10 says so* | A .NET provider answers Java callers that send JSON | WIRE-04 | A Java client set to `jackson` matches the table, apart from the cases that Java itself cannot do |

**Why this order:** generic calls are the only gap that breaks callers when a Java provider with `@Generic` is replaced. Validation comes second because it must cover generic calls too: both put arguments of the declared types in the same place. JSON has the largest attack surface and the least evidence of use.

## What I measured

On JDK 8 with live Java nodes, 2026-12-23. The generic probes ran with `defaultanalyser.automatic=true`, so that every operation was reachable.

**Generic calls to Java**

| Sent | Java's result |
|---|---|
| `"7"` or a `long` for an `int` | Converted |
| `2.7` for an `int`, `300` for a `byte`, `null` for an `int` | `KeplerGenericException` |
| `"yes"` for a `boolean` | **`false`, without an error** |
| `["p", "q"]` for a `String` | **`"p"`, without an error** |
| `7` without types, with overloads for `String` and `Integer` | **The `String` one runs**, with `"7"` |
| `char` as a type name | `ClassNotFoundException` |
| Epoch ms, digits, or `yyyy-MM-dd HH:mm:ss` for a `Date` | Converted. Text is read in the time zone of the node |
| Text for a `LocalDateTime` | Refused |
| `{a: 1, b: 2}` as named arguments, for an operation with a single `Map` | The map becomes the argument |
| A name missing, added, or in another case | `KeplerGenericException` |
| An exception that the operation declares | `KeplerGenericException` with the text `[exception=class oracle.OrderException][message=no-stock]` |

**JSON between two Java nodes,** all cases of the table:

| Works | Fails |
|---|---|
| Text, all numbers, `char`, `byte[]`, `BigDecimal`, `Date`, enums, arrays, void, null, failures, generic calls | **Every `List` and `Set` result:** `NullPointerException`. **Every `LocalDateTime`:** no reply. **A map argument** whose class has no default constructor (`Collections.singletonMap`): no reply |

The two bean cases failed as well, but only because the test bean has no getters. That says nothing about yours.

**Failure types:** an unmodified Java reader accepts `KeplerGenericException` and `KeplerValidateException` with an additional field `code`, on Hessian 1 and 2, as it does for `KeplerRemoteException`.

## S8a: Generic server

### Design

**The path of a request.** A generic call takes the same path as any other. Only two steps differ:

| Step | Ordinary call | Generic call |
|---|---|---|
| Recognise | — | Marker header, and one argument of type `DelegateArgs` or `DelegateBean` |
| Access, deadline | Same | Same |
| **May it?** | Yes | Only if an operation of that name has `[KeplerGeneric]`. **Checked before any argument is created,** and again for the overload that is found |
| **Queue** | After the operation is known | The same, but the operation is known only once the envelope is read (see below) |
| **Arguments** | Read into the declared types | Read as untyped values, then converted into the declared types |
| Run, reply | Same | Same, but failures have another type |

Which overload is meant stands inside the argument. The dispatcher therefore joins the queue of the service first, and reads the argument when its turn comes. Limits belong to a service and not to an operation, so that changes nothing for others. A one-way operation is recognised only then, too, and until then its time is limited like that of any other call.

**Converting is a function in the core:** `Convert(object? value, TypeShape target)`. It needs no codec, so it works for every format, and tests need no bytes.

| Target | Accepts | Differs from Java |
|---|---|---|
| Integers | Any integer in range, digits as text | — |
| `float`, `double`, `decimal`, `BigInteger` | Any number that Java accepts, or its text | — |
| `bool` | A boolean, `true` or `false` in any case | Other text is refused, not `false` |
| `char` | One character | Java cannot call such operations |
| `string` | Text, a number or a boolean. Java's spelling: `true`, `1.0E300` | A list is refused |
| `DateTimeOffset` | Date, epoch ms, digits, text in the format of `dateconvertor.format`, read in the time zone of the node | — |
| Enum | Its Java name | — |
| Lists, sets, maps, arrays | Any collection, item by item | — |
| Bean | A map, by Java field name. Unknown keys are ignored | A value that is no map is refused |

Everything else fails with `INVALID_ARGUMENT`, and names the argument and the field but not the value.

**Java's 18 convertors and three annotations** (`@GenericParam`, `@GenericElement`, `@GenericReturn`) are not needed. They tell Java what erasure has removed: that a `List` holds `Integer`. In .NET, the type says so.

**Finding the operation**

- **By types:** as for ordinary calls.
- **Without types:** by the number of arguments. More than one match is refused. Java takes whichever comes first, and that depends on the JVM.
- **By name:** the parameter names must match exactly. `[KeplerName]` on a parameter sets another one. If none match and exactly one operation of that name takes a single bean or map, the arguments become that bean or map. A bean must have at least one of the fields.

**A shared value stays shared.** With references, 30 small lists can describe a tree of a billion items. A converter that follows them blindly needs exponential time. This one remembers each pair of value and target type, so its work is linear in the size of the request, and cycles end.

**Settings:** `…defaultanalyser.automatic=true` opens all operations, and `…defaultanalyser.enabled=false` closes all, as in Java. `[KeplerGeneric(false)]` keeps an operation closed whatever the first setting says.

### Acceptance

| # | Criterion | Checked by |
|---|---|---|
| S8a-1 | `generic-array` and `generic-map` give the same result for all four pairings, on both Hessian versions and both JDKs | Interop table |
| S8a-2 | For each line of the first table above, a Java client gets from .NET what this plan says | Interop, one case per line |
| S8a-3 | An operation without `[KeplerGeneric]` is refused, and no object from the request is created | Unit: a constructor that counts |
| S8a-4 | For any value of any registered type, taking it apart into maps and lists and converting it back gives an equal value | Property |
| S8a-5 | A request of nested shared references and one with a cycle end within the time limit of an ordinary request of that size | Unit, with 100 levels |
| S8a-6 | Every generic request gets exactly one reply, with queues, budgets and a stop at any moment | S5c's property test, extended |
| S8a-7 | An undeclared exception of the service does not reach the caller, neither its type nor its text | Unit |
| S8a-8 | Ordinary calls cost no more than before | `Kepler.Bench`, against `6e274f2` |

**What differs from the plan**

- **Without types, Java's choice really does depend on the JVM.** The same call ran the `String` overload on JDK 8 and the `Integer` one on JDK 17. A name that two overloads share gives the same lottery. .NET refuses both.
- **A generic call always gets a reply, a one-way operation included.** Its caller has no contract that would tell it not to wait. So its time is limited, too.
- **The refusals have codes of their own:** `PERMISSION_DENIED` for a closed operation, `NOT_FOUND` if no operation fits, and `INVALID_ARGUMENT` for the values.
- **The converter has two limits of its own,** both as for reading: a depth of 128, and a million objects. A reference can lead deeper than the request itself nests, and one value can be wanted as several types.
- **A `BigInteger` of more than 32 bytes does not become text.** Many can share their digits on the wire, but each would get its own copy as text.
- **An explicit null leaves a field as it is,** as in Java. So S8a-4 does not hold for a null in a field with another default.
- **Wrong types are ignored if there is only one operation to choose from,** as for ordinary calls. The values must fit all the same. Java refuses.
- **Keys that a peer chooses the class of are compared by reference.** Any registered class can arrive in a generic call. A record that contains itself never finishes its own `GetHashCode`, which would end the process. This now also holds where a contract declares `object` as the key of a map or the item of a set.
- **A class or field name has at most 256 characters** on Hessian 2. An object repeats it with two bytes, and it is hashed each time. That was open to ordinary calls, too.
- **A reply is given up as soon as it is larger than a frame.** It used to be written to the end first, and a short request can ask for a very long one: a reference, or the name of a field, costs the request next to nothing. That was open to ordinary calls, too.
- **S8a-8 holds.** With one caller, a call allocated 11,025 to 11,174 bytes before and 11,158 to 11,202 after. With 32, it was 10,897 to 11,035 and 10,894 to 11,034. The throughput differs by less than the runs among themselves.
- **The measured table is a test now:** `dotnet/oracle/generic.tsv`, with a column for Java and one for .NET.

## S8b: Validation

### Design

```csharp
public interface IRequestValidator
{
    /// <returns>What is wrong, or nothing.</returns>
    IReadOnlyList<Violation> Validate(Operation operation, IReadOnlyList<object?> arguments);
}
```

`services.AddKepler(kepler => kepler.AddValidation(…))` switches on the adapter for DataAnnotations: for calls that the node makes, for calls that it serves, or both. **Off by default,** as in Java. Other validators are registered as further implementations. All of them run, and all violations are reported together.

| Point | Behaviour |
|---|---|
| Caller | Once for each call, before retries, limits and the network. The call fails with `INVALID_ARGUMENT` |
| Provider | After the arguments are created, before the service runs. Generic and local calls included |
| Depth | Everything that an argument reaches, each object once |
| Parameters | Attributes on a parameter count, too: `Task GetAsync([Range(1, 100)] int id)`. In Java, only beans are validated |
| Null | A null argument breaks a rule only if its parameter says so |
| Retries, breaker | None, and no effect: `INVALID_ARGUMENT` says nothing about the instance |
| A validator that throws | `INTERNAL`. The log gets the exception, the caller does not |

**The text of a violation reaches the caller,** in Java's form `[path=message]`. Whoever wrote the attribute wrote the message. The offending value is never added.

**Validators cannot change arguments.** Java's may. That would turn a check into a step whose order matters, and nothing in this repository uses it.

**Where it lives:** the port in `Kepler.Core`, the adapter in `Kepler.Hosting`. DataAnnotations belongs to the .NET base library, so no project is needed.

### Acceptance

| # | Criterion | Checked by |
|---|---|---|
| S8b-1 | A call that breaks a rule leaves no frame on the network if the caller validates, and never runs the service if the provider does | Unit |
| S8b-2 | The same holds for generic calls and for calls within the node | Unit |
| S8b-3 | A Java caller of a validating .NET provider gets `KeplerValidateException` with the violations | Interop |
| S8b-4 | Nested beans, list items and map values are checked, and a cycle ends | Unit |
| S8b-5 | Invalid calls neither open a breaker nor count as failures of the instance | Unit |
| S8b-6 | With validation off, a call allocates no more than before | `Kepler.Bench` |

**What differs from the plan**

- **What an argument contains is found through the contract, not through its .NET type.** So exactly those objects are checked that the codec would write.
- **At most 50 violations are reported, and at most 3,000 bytes.** A short request can break very many rules, and neither the reply nor the log may grow with them. The check ends there. So the refusal stays below 4 KiB, from which on replies count towards the limit of the node.
- **A validator gets a `CancellationToken`,** which the sketch above lacks. A small request can hold a million objects. The check ends with the call, and the service of a call that has ended during it does not start.
- **The path does not show the key of a map,** only `(key)` or `(value)`. Keys are data, too.
- **A caller that validates sees why its own validator failed.** Only a provider keeps that to its log.
- **A refused call is measured** like any other, on the side that refuses it.
- **S8b-6 holds.** With validation off and one caller, a call allocated 11,022 to 11,164 bytes before and 11,164 to 11,202 after. With 32, it was 10,892 to 11,021 and 11,017 to 11,023. Both builds switch between two values, so this is noise. With validation on, a million small objects take about two seconds.

## S8c: JSON, only if needed

### Design

**Receive and reply only.** A provider answers in the format of the request (`connection/impl/DefaultServer.java:325`). A .NET caller chooses the format itself, and every Java provider reads Hessian. It would never have a reason to send JSON, so it never receives any either. **That removes half of the row:** nobody has to read both spellings of `element`.

- **A project of its own, `Kepler.Json`,** switched on with `AddJson()`. The [spec](spec.md#projects) wanted projects only for dependencies, and this one has none. I would make an exception: what is not referenced cannot be attacked.
- **Class names from the network are compared, never looked up.** Java's JSON creates whatever class the sender names, which is the classic Jackson vulnerability. Here a name must be that of the declared type or of a registered type that fits it, as with Hessian.
- **`System.Text.Json`'s reader only,** not its serialiser. The type catalogue already knows every type.
- **Results that Java cannot read fail clearly** with `INTERNAL`: lists and sets of anything but text, booleans, `int` and `double`. The node also warns at start, because the contract alone shows it.
- **`LocalDateTime` arguments** are refused with `INVALID_ARGUMENT`. Java does not reply at all.
- **Java clients older than `ddec6bf`** cannot read failures or null results, whoever sends them. That is a matter of [upgrade order](../testing.md#known-gaps).

### Acceptance

| # | Criterion | Checked by |
|---|---|---|
| S8c-1 | A Java client with `serial=jackson` matches the table. The cases that Java cannot do have their own expected result | Interop, both JDKs |
| S8c-2 | The five `JS-*` golden vectors: requests are read, and what .NET writes for the replies is read by Java | Golden vectors, oracle |
| S8c-3 | No class name from a payload creates an object outside the catalogue | Unit, with the wrapper in every position |
| S8c-4 | The scan survives any bytes, and nesting is limited as with Hessian | Fuzzing |
| S8c-5 | A list of `long` or beans fails with a message, and the node warns at start | Unit, interop |

## Formal skeleton

- **Conversion is a partial function indexed by type.** `conv_T : Untyped ⇀ T`, defined by recursion over the structure of `T`: `conv_{List⟨T⟩} = map conv_T`, and a bean is the product of its fields.
- **It is a retraction.** With `erase_T : T → Untyped`, `conv_T ∘ erase_T = id_T`. The other direction does not hold, because `"7"` and `7` become the same `int`. S8a-4 tests exactly that.
- **Sharing makes the difference between a graph and its unfolding.** A request is a graph `G` with `n` nodes, and its unfolding can have `2ⁿ`. Memoising on `(node, T)` computes a homomorphism on `G` itself, in `O(n · |types|)`.
- **Java needs annotations because of erasure.** `List⟨Integer⟩` and `List⟨String⟩` are one class at run time. .NET keeps the index, so `conv` can be chosen by it.
- **Validation is a homomorphism into a free monoid.** Violations of an argument list are the concatenation of those of its parts. As a set, they do not depend on the order in which validators run, as long as no validator changes an argument.

## Risks

| Assumption | Would be disproved by | Response |
|---|---|---|
| Java callers accept the failure types with a `code`. **Confirmed** on JDK 8, Hessian 1 and 2 | JDK 17, in S8a-2 | — |
| Reading a generic request as untyped values creates no unregistered type | S8a-3, and the security review | Convert straight from the bytes. Safer still, but once for each format |
| C# parameter names equal those in Java | Users who call by name | `[KeplerName]`. The README will say that renaming a parameter breaks such callers |
| Nobody relies on `"yes"` being `false`, or on the first item of a list | Users | None. Both hide a mistake of the caller, and the reply now says so |
| Checking everything that an argument reaches is what authors expect. Java follows only `@Valid` | Users | An attribute to stop at. Not now |
| No node uses JSON | The search in D10 | Build S8c |

## Out of scope

Validation of results. Asynchronous validators. FluentValidation and the like, which fit behind the port. Generic calls that stay within the node: they keep going over the network. Serial 10 (dropped, WIRE-05). JSON from .NET callers. Changes to the Java stack.

## Decisions

| # | Question | Recommendation | Alternative |
|---|---|---|---|
| **D10** | Build JSON (S8c)? | **Only if a node uses it.** Search your configuration, central settings included, for `com.kepler.serial.serialid.serial`. If no value is `jackson`, WIRE-04 stays open like OBS-04, and the server log names any request that proves this wrong (`There is no payload format 2`). `List`, `Set` and `LocalDateTime` fail in Java today, so I expect none | Build it now, for parity without exceptions. A third parser of hostile input to maintain, perhaps for nobody |
| **D11** | Which exception do failures of generic calls and of validation have in Java? | **Java's own:** `KeplerGenericException` and `KeplerValidateException`, with the safe message and `code` of the [failure model](spec.md#failure-model). `classes` names a declared exception. Existing `catch` blocks keep working. .NET callers read the `code` | `KeplerRemoteException` for everything. One rule fewer, but callers written for Java providers stop recognising failures |
| **D12** | Support `automatic=true`, which opens every operation to generic calls? | **Yes, off by default,** with a warning at start. A node that relies on it would otherwise lose its callers | Only `[KeplerGeneric]`. Smaller surface, and each operation must be marked before the move |
| **D13** | Validate by default? | **No.** Existing attributes, written for a web API for example, would suddenly refuse calls | On for providers. Safer for new services, a surprise for those being ported |

Failures before the operation is looked up, such as a missing credential, stay `KeplerRemoteException` for generic calls as well.

## Housekeeping

- README: `[KeplerGeneric]`, parameter names, `AddValidation`. Known limits in the [M1 notes](m1.md) are updated.
- [Wire contract](wire-contract.md) §4 and §6: the failure types and the rules for conversion. The measurements above move to §6 and §7.
- `ParityCoverageTests` counts S8 as delivered after S8b. If S8c is not built, WIRE-04 loses its slice, as OBS-04 did.
- Reviews: one independent review for each slice, and a security review for S8a and S8c, because both turn untrusted, untyped input into objects.

## Sign-off

| Item | State |
|---|---|
| S8a, S8b | Signed off, 2026-12-24 |
| S8c | Not built (D10). Dropped by the user, 2026-12-26 |
| D10 to D13 | Accepted as recommended, 2026-12-24 |
