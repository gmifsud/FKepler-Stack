---
title: Wire and registry contract
type: contract
status: descriptive (what Java peers send and accept)
date: 2026-12-23
revision: ddec6bf
tags: [kepler, dotnet-port, wire, hessian, zookeeper]
---

# Wire and registry contract

What a .NET node must read and write to work with unmodified Java nodes. The bytes are in [golden-vectors.txt](golden-vectors.txt); names in `CAPITALS` below refer to them.

**Paths:** `H/` is `com/caucho/hessian/io/`. All Java paths are relative to `src/main/java/com/kepler/`.

**Evidence:** *(vector)* means captured from live nodes. *(measured)* means observed in the [runtime runs](../build-and-run.md#measured-behaviour-worth-knowing). Anything else was read in the cited source.

## 1. Frame

```text
frame   := length serial payload
length  := 4 bytes, unsigned big-endian = 1 + len(payload)
serial  := 1 byte
```

- There is no magic number, version or message type. Direction is implied by the side of the connection.
- The width is configurable (1, 2, 4 or 8 bytes, `connection/codec/CodecHeader.java:20`) and is not negotiated. The port supports 4 only.
- The server answers with the request's serial (`connection/impl/DefaultServer.java:328`, `:331`).

| Serial | Format | Port |
|---|---|---|
| 0 | Hessian 1. **Java's default**, and the registry format | Yes, first |
| 1 | Hessian 2 | Yes |
| 2 | Jackson JSON | Later slice |
| 10 | Generic. Broken in Java: the request is written as `{"serial":10}` | No |

## 2. Hessian envelope (serials 0 and 1)

Bare consecutive Hessian values. The Hessian call and reply envelopes are never used.

```text
request  := int(headers << 4 | args) header{headers} arg{args} service version catalog method ack
header   := string (string | null)
arg      := true  value                    declared type = runtime type
          | false string(type) value       declared type sent by name
response := ack true  (value | null)
          | ack false throwable
```

Source: `serial/hessian/HessianSerial.java:421-487`, `:544-567`. *(vectors `H1-REQ-ECHO`, `H1-REQ-HEADERS`, `H1-RSP-VOID`)*

**Rules for a writer**

1. At most 15 arguments: the count has 4 bits. Reject more at registration.
2. Send `false` plus the declared Java type name for `byte`, `short`, `float`, their boxes, interfaces, superclasses, and any `null` argument. Send `true` otherwise.
   - **Primitive `float`: send `java.lang.Float`.** Java's own clients send `float`, which the server cannot resolve, so it never replies. The boxed name works *(measured)*.
   - **`char`:** no encoding reaches a Java provider. `java.lang.Character` at least gets an error reply instead of a timeout *(measured)*.
   - **`null` for `Float` or `Byte`:** Java replies with `NullPointerException` *(measured)*.
3. Never send `true` followed by null, or `false` followed by null in a response. Both throw `NullPointerException` in Java.
4. The ACK is opaque bytes that the server echoes. Java's default is a 4-byte big-endian counter. A .NET server treats one of more than 64 bytes as unreadable.
5. `void` and `null` results are identical on the wire.

**The service and method come after the arguments.** Java therefore instantiates every argument before it knows what is being called or who is calling. The port reads the envelope in two passes:

1. **Scan.** Walk the values without creating objects. Hessian is self-describing, so the scan needs no type knowledge. It must keep the class-definition table, because a Hessian 2 object takes its field count from an earlier definition (`H/Hessian2Input.java:2139-2145`). It must bound depth and size, and never allocate from a length the peer declared. It yields the headers, service, method, declared type names and ACK.
2. **Materialise.** After authentication and method lookup, decode the arguments into the method's parameter types.

This meets SEC-001, and SEC-002 for everything except the scan itself. The scan still reads unauthenticated bytes, so it is the remaining attack surface and is fuzzed in S1. Hessian lets a few bytes describe a large value, so both passes have limits beyond the size of the payload: values nest at most 128 deep, an array type has at most 255 dimensions, one payload creates at most 1,000,000 lists, maps and objects, and a `BigInteger` has at most 8,192 bits. The exception is recorded in [ADR 0002](../adr/0002-dotnet-port-architecture.md#exceptions-to-standards). It also fixes the `float`, `char` and `Set` cases, because the target type is known.

## 3. Hessian values

The grammar equals upstream Hessian 4.0.51. The traps are:

| # | Rule | Consequence of getting it wrong |
|---|---|---|
| 1 | **Reference, class and type tables span the whole payload.** Every list, map and object takes the next index, from 0. Strings, dates, binary and numbers take none *(vectors `H1-REQ-SHARED-REF`, `H2-REQ-SHARED-REF`)*. **Exception:** on Hessian 2, `byte`, `short` and `float` travel as handle objects and do take an index *(measured)* | Wrong object graphs |
| 2 | **Strings count UTF-16 units and encode each surrogate as its own 3-byte sequence** (CESU-8). Java rejects 4-byte UTF-8 (`H/Hessian2Input.java:2633-2655`) *(vectors `*-EMOJI`)* | `Encoding.UTF8` breaks on every emoji, both ways |
| 3 | String chunks hold at most 32,768 units and never split a surrogate pair | Corrupt text |
| 4 | Fields match **by name**, in any order. Unknown fields are dropped and missing ones stay zero (`H/UnsafeDeserializer.java:194-224`) | None: it is what makes additive change safe |
| 5 | Java binary names are the type identity: `oracle.Order$State`, `[Ljava.lang.String;` | `Map` where an object was expected |
| 6 | A top-level argument is decoded by Java with **no declared type**. A `Set` parameter needs a typed `java.util.HashSet` list, not an untyped list | `IllegalArgumentException` when the declared type is sent by name, as rule 2 above requires. `NoSuchMethodException` when it is not |
| 7 | Hessian 1 writes booleans as `T`/`F` only, and never null into a primitive field | Hessian 1 reads a numeric boolean inverted (`H/HessianInput.java:480-482`) |
| 8 | Hessian 2 doubles use `5f` (thousandths) when exact. Java's `(int)` cast saturates, so clamp before casting | Different bytes, or wrong values for large doubles |
| 9 | Accept any chunking of strings and binary. Do not compare bytes of large values | False test failures |

### Type mapping

| Java | On the wire | .NET |
|---|---|---|
| `int`, `long`, `double`, `boolean`, `String` | Native values | `int`, `long`, `double`, `bool`, `string` |
| `byte`, `short`, `float` | Hessian 1: int or double. Hessian 2, boxed: object `com.kepler.com.caucho.hessian.io.{Byte,Short,Float}Handle` with field `_value` *(vectors `H2-REQ-BYTE`, `H2-RSP-FLOAT`)* | `sbyte`, `short`, `float`. Also read the names without the `com.kepler.` prefix |
| `char`, `Character` | One-character string | `char` |
| `byte[]` | Binary | `byte[]` |
| `BigDecimal` | Object, field `value` = `toString()`, for example `1E+3` | `decimal`. Outside its range or precision: fail, do not round |
| `BigInteger` | Private fields `signum` and `mag`, plus JDK-specific ones | `System.Numerics.BigInteger`. Send only `signum` and `mag`: JDK 8 and 17 readers rebuild an equal value |
| `Date` | Milliseconds since the epoch, UTC | `DateTimeOffset` |
| `LocalDateTime` | Object, field `value` = date computed with a **fixed +8 offset** (`H/LocalDateTimeSerializer.java:14-38`) | `DateTime` (unspecified kind). Keep +8 on the wire. Read milliseconds correctly: Java treats them as microseconds, so 500 ms arrives as 0.5 ms *(measured)*. **Writing to Java:** refuse a value whose epoch milliseconds are negative and have a fraction, because the Java server never replies to it. With the +8 offset, that means before 1970-01-01T08:00 |
| Other `java.time` types | Cannot be sent *(measured)* | Reject at registration |
| `char[]` | One string | Reject at registration, and name `string` as the alternative |
| `java.sql.Date`, `Time`, `Timestamp` | Object, field `value` = date | Read as `DateTimeOffset`. Never written |
| Enum | Object, field `name` | `enum`, by member name or a mapped name |
| `ArrayList`, `HashMap` | Untyped list, untyped map | `List<T>`, `Dictionary<K,V>`. A null map key is refused: a dictionary cannot hold it |
| Other collections | Typed with the Java class name, for example `java.util.Arrays$ArrayList` | Read as the target collection type |
| Bean | Object with the class name | Class registered under that Java name |

## 4. Failures

**A Java provider with [ADR 0005](../adr/0005-callers-get-codes-not-exceptions.md)** sends what the port sends (see *Writing* below), with these differences:

| Failure | Type sent | `code` |
|---|---|---|
| Unknown service | `KeplerRoutingException`, because Java's fork/join falls back to a mock on this type | `NOT_FOUND`. The port does not read a code from this type |
| Unknown method | `KeplerRemoteException` | `NOT_FOUND` |
| Exception marked as quiet | Itself, as if declared | None |
| Result or exception that cannot be serialised | `KeplerRemoteException` | `INTERNAL` |

**An older Java provider, or one with `com.kepler.failure.remotefailures.disclose=true`,** sends no code. On an ordinary call, it sends the root cause of what the service method threw. That goes as it is when its class name starts with `java` or the method declares it; otherwise it becomes `com.kepler.KeplerRemoteException` with the text `class X (message) `. *(vectors `H1-RSP-FAIL-JDK`, `H1-RSP-FAIL-KEPLER`)* Every other failure is sent unfiltered. A reader must recognise these:

| Failure | Type sent |
|---|---|
| Unknown service | `KeplerRoutingException` |
| Unknown method | `NoSuchMethodException` |
| Argument validation | Whatever the validator throws |
| **Any failure of a generic call** | `KeplerGenericException` |
| Result or exception that cannot be serialised | `KeplerSerialException` |

Failures before the request is decoded, and rejected or expired requests, get no reply at all.

**Reading.** Expect `cause` to be a reference to the exception itself when there is no cause. `suppressedExceptions` can carry JDK-specific collection types. JDK 9+ adds fields to `StackTraceElement`. An unknown exception type becomes a remote failure that keeps the Java type name and message.

**Writing.** Send `com.kepler.KeplerRemoteException` with these fields:

| Field | Value |
|---|---|
| `detailMessage` | A safe message |
| `code` | A stable error code (see [spec § Failure model](spec.md#failure-model)) |
| `stackTrace` | Empty list typed `[java.lang.StackTraceElement` |

`code` is new. I checked that unmodified Java decoders ignore it, on Hessian 1 and 2: the caller gets a normal `KeplerRemoteException` with the message. A declared exception that has a registered Java name is sent under that name instead.

**For arguments that break a rule,** send `com.kepler.KeplerValidateException` with the same fields, and the text `[path=message][path=message]`. Path and message have at most 300 characters each, and the text ends with ` and more` if there is more to say than 3,000 bytes or 50 rules. Java clients that validate throw the same exception themselves.

**To a generic call,** send `com.kepler.KeplerGenericException` instead, once the service has been found and the credentials have been checked. Refusals before that, and those of a node that is full or stopping, stay a `KeplerRemoteException`. The fields are the same. For a declared exception, there is no `code` but these, as in Java:

| Field | Value |
|---|---|
| `detailMessage` | `[exception=class oracle.OrderException][message=no-stock]` |
| `classes` | List of Java names: the exception and the registered types that it derives from |
| `fields` | Map of its fields |

Unmodified Java readers understand all three on Hessian 1 and 2, on JDK 8 and 17 *(measured)*.

## 5. Headers

A string-to-string map on requests only. Java sends headers only when `com.kepler.header.headers.enabled=true`, but it always reads them. Generic calls always send them.

| Key | Meaning |
|---|---|
| `com.kepler.host.host.tag` | Requested host tag |
| `com.kepler.host.host.token` | Connect token |
| `token_header` (name configurable) | Access token |
| `com.kepler.ack.impl.ackfuture.timeout_propagate` | Absolute deadline, epoch ms on the caller's clock. **Read a negative value as no deadline:** Java overflows when its timeout is 0 or less (`ack/impl/AckFuture.java:173-176`). Never send or forward one, because Java servers treat it as expired and do not reply. Omit the header instead |
| `kepler.budget` | `<ms>;<sid>`: the time that is left when the request is sent, rounded up, and the `sid` of the instance it is sent to. .NET only. **Ignore one with another sid:** a Java node has passed it on, and it is out of date. Never forward one. Not on one-way calls |
| `com.kepler.generic.reflect.impl.defaultdelegate.delegate` = `generic_reflect` | Generic call marker |
| `trace` | Legacy trace ID: any text. Java creates 24 upper-case hexadecimal digits or a UUID. Never change one that exists |
| `span`, `start_time` | Legacy, for one hop: 24 hexadecimal digits, and epoch ms. Never forward them |
| `trace_to_cover` | The `trace` to use if there is none |
| `traceparent`, `tracestate` | [W3C trace context](https://www.w3.org/TR/trace-context/), from .NET nodes. A Java node with headers on passes them on unread, like every header it does not know |
| `user` | Application user |

## 6. Generic calls

An ordinary request with the marker header and one argument: `DelegateArgs` (`classes`, `args`) for positional calls, or `DelegateBean` (`args` map) for named ones. For `DelegateBean` Java still declares the type name `DelegateArgs`. The port declares `DelegateBean`, and a Java provider accepts both. *(vectors `H1-REQ-GENERIC-ARRAY`, `H1-REQ-GENERIC-MAP`)*

A Java provider resolves named arguments from debug information (`method/impl/ActualMethods.java:31`, `:115`). If its classes were compiled without `-g`, every `DelegateBean` call fails with `KeplerGenericException` *(measured)*; `-parameters` does not help.

A Java method accepts generic calls only if it has `@Generic`, or if `...defaultanalyser.automatic=true`. A client needs no DTO classes, so this is the cheapest first interop test.

**What a provider makes of the values.** Both columns are tested, by [`generic.tsv`](../../dotnet/oracle/generic.tsv):

| Sent | Java *(measured)* | .NET |
|---|---|---|
| Digits as text, or another integer type in range, for a number | Converted | Same |
| A fraction for an integer, a number out of range, null for a primitive | Refused | Same |
| Text other than `true` and `false` for a `boolean` | **`false`** | Refused |
| A list for a `String` | **Its first item** | Refused |
| A number for a `String` | Java's spelling: `1.0E300` | Same, except that a `BigDecimal` of `1E+3` becomes `1000` |
| Epoch ms, digits, or `yyyy-MM-dd HH:mm:ss` for a `Date` | Converted. Text is read in the time zone of the node, in the format of `com.kepler.generic.reflect.convert.impl.dateconvertor.format` | Same, but the text must match the format exactly |
| Text for a `LocalDateTime` | Refused | Same |
| Text for an enum | Its member | Same |
| A list of numbers for a `byte[]` | Item by item | Same |
| A map for a bean | By field name. Unknown fields are ignored. Null leaves a field as it is *(source)* | Same |
| `char` as a type name | Refused: `ClassNotFoundException` | Works |

**Which operation it runs:**

| Sent | Java *(measured)* | .NET |
|---|---|---|
| Types | The operation whose parameters fit them, subclasses included | As for ordinary calls: they decide only between overloads |
| No types, one operation with so many parameters | That one | Same |
| No types, several of them | **One of them. Which one depends on the JVM** | Refused |
| Names | Those of all parameters, in any order | Same. Several matches are refused |
| Names that fit no operation, but one takes a single `Map` or bean | They become the map or the bean. Several candidates are hardly told apart, not even by their fields *(source)* | Same, if there is only one, and a bean has at least one of the fields |

A call to a one-way operation is answered, too, once the operation is done.

## 7. JSON (serial 2)

One UTF-8 object per payload. *(vectors `JS-*`)*

- `types` lists declared Java type names, primitives included, so `float` and `char` work.
- Values other than string, boolean, `int` and `double` are wrapped once: `{"java.lang.Short":7}`. Inside a request argument, collection elements are not typed. In a `List`, `Set` or `Map` **result** they are: `[{"java.lang.Long":5}]` *(measured)*.
- `Map` results: `{"com.kepler.protocol.impl.JacksonInnerMap":{"clazz":…,"key":[…],"value":[…]}}`.
- **`List` and `Set` results cannot be read by Java clients** *(measured)*. Java writes `elememnt` but its setter is `setElement` (`protocol/impl/JacksonInner.java:71-75`). The port reads both names, and writes `element`.
- **Writing `element` helps only for elements that are strings, booleans, `int` or `double`.** Java's setter ignores type wrappers, so a wrapped `Long` or bean arrives as a map, and an unwrapped `Long` arrives as an `Integer` *(measured)*. No form works, so a .NET server fails such a result with a clear error. Use Hessian for them.
- **`LocalDateTime` gets no reply,** and neither does a map argument whose class has no default constructor, such as `Collections.singletonMap` *(measured)*.
- Old Java providers send a failure as a null result, so it cannot be told apart from success. See [testing.md](../testing.md#known-gaps).

## 8. Registry

Path: `/kepler/<service>/<version>[(<catalog>)]/<sequence>`. The last node is ephemeral-sequential, with a 10-digit name and a bare **Hessian 1** payload. *(vector `ZK-INSTANCE`)*

```text
com.kepler.zookeeper.ZkSerial        { version, catalog, service, host }
  com.kepler.host.impl.ServerHost    { sid, local }
    com.kepler.host.impl.DefaultHost { port, feature, priority, pid, tag, host, name, token, group, location }
```

**A .NET node must**

1. Use these three type names exactly. A wrong nested name is not a clean error in Java: it stores a `HashMap` in a typed field.
2. Send `sid`, `pid`, `host` and `tag` as non-null strings. Use `""` for no tag.
3. Make `service`, `version` and `catalog` match the path. Java trusts the payload over the path.
4. Create persistent parents first, and tolerate another node creating them at the same time. **Leave them open to everyone for create, read and delete.** Java nodes connect without a credential, and ZooKeeper checks the parent when a child is added or removed. A restricted parent would lock Java nodes out, for the two trees below those that only consume as well. This is the default; a setting restricts them later. Only the node's own data is restricted.
5. Publish a `pid` that is unique for each process start, not the real one. Java tells hosts apart by host, pid and port only (`host/impl/DefaultHost.java:127`), and ignores `sid`. A restarted container usually keeps all three, so Java clients would drop the new instance when the old node expires.
6. Publish an address that other hosts can reach. Java publishes `localhost` when it finds no private address.

**Risk to live Java nodes.** One node that Java cannot decode aborts the 10 s refresh of **every** service in each consumer that imports that service (`zookeeper/ZkContext.java:1090-1107`). A .NET build may join a shared registry only after a real Java reader has decoded its payload.

**Sibling trees:** `/kepler_status/<sid>` and `/kepler_configs/<sid>`, both ephemeral, for nodes that only consume as well. They are siblings of `/kepler`, not children. Both are bare Hessian 1 values:

```text
/kepler_status/<sid>    com.kepler.host.impl.DefaultHostStatus { sid, pid, host, port, group, application, status }
/kepler_configs/<sid>   Map<String, String>
```

- `port` is a string, although it is an `int` in the registry. A .NET node that provides nothing sends `0`.
- `status` is a `Map<String, Object>`. Java has 21 entries. .NET sends eight of them, under the same names and with the same types: `app_uptime` (`long`), `env_name`, `env_vm_name`, `env_vm_version`, `system_arch`, `system_name`, `system_version` and `system_processors` (`int`).
- **Java publishes secrets in both:** the ZooKeeper credential and the access token among the settings, and the whole command line as `app_arguments`. Everyone can read them *(measured)*. .NET sends neither.
- **A Java node that restarts with a fixed `sid` stays without both,** because those of its old session still exist when it tries. Nor do they come back once somebody has deleted them *(measured)*.

**A configuration push** is a `setData` on the target's own configuration node with a Hessian 1 string map. The node merges it, and then shows the result.

| | Java | .NET |
|---|---|---|
| Who may push | Everyone | Whoever has the node's credential. Nobody if it has none |
| Answer | Deletes the entry and creates it again, open to everyone | Writes in place, even if nothing changes. If the version has moved on since it read, it reads again |
| Several pushes at once | Within a few milliseconds one is lost, or the second finds no entry *(measured)* | Those overwritten before the node could read them are counted by the version, and logged |
| Unknown or unusable | Merged and shown, mostly without effect | The whole push is refused, and the entry shows what it did before |
| No map of texts | Logged, and the entry shows what it did before | The same |

A sender must therefore wait until the version has moved on from its own, or the entry has been created again, and only then compare what is there with what it has sent. If somebody writes without the version, what is there can also be their push.

## 9. Not known

- What Kepler-Admin requires of the status and configuration nodes. Its source is not here.
- Whether deployed Java nodes match this revision. Compare class names with a live registry before the first shared deployment.
