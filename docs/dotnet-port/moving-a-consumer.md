---
title: Moving a Java consumer to .NET
type: how-to
status: descriptive
date: 2026-12-26
tags: [kepler, dotnet-port, pilot]
---

# Moving a Java consumer to .NET

For an application that calls Java providers and provides nothing itself. When to do it, and in which steps, is in the [pilot plan](plan-pilot.md). [`dotnet/sample/Consumer`](../../dotnet/sample/Consumer/Program.cs) is a complete example. `PackageTests` builds it outside this repository and lets it call a Java provider.

## 1. Get the packages

```bash
cd dotnet && dotnet pack Kepler.slnx -p:KeplerPack=true -o <directory>
```

This makes six packages. Push them to your private feed. The application needs only `Kepler.Hosting`, which brings the others, and its tests `Kepler.ContractCheck`.

The version is in [`dotnet/src/Directory.Build.props`](../../dotnet/src/Directory.Build.props). **Raise it for every package that leaves your machine:** feeds and caches keep what they have for a version. **Map `Kepler.*` to your feed** with [package source mapping](https://learn.microsoft.com/nuget/consume-packages/package-source-mapping) in `nuget.config`, and `*` to nuget.org, because every package needs a source then. Otherwise NuGet also takes a package of that name from nuget.org, where anyone could publish one. There is no licence yet, so keep the packages within your organisation ([D5](spec.md#decisions-needed)).

## 2. Write the contract

Only the operations that you use. The rules are in the [README](../../dotnet/README.md#contracts), the types in the [wire contract](wire-contract.md#type-mapping).

| In Java | In .NET |
|---|---|
| `@Service` without a version | `[KeplerService("com.acme.OrderService", Version = "1.0.0")]`. **Always write the version:** Java's default is `1.0.0`, and .NET's is empty, which finds no provider |
| `Order getOrder(long id)` | `Task<Order> GetOrderAsync(long id)` |
| `List<Order> find(Query query) throws NotFound` | `[KeplerFault(typeof(NotFound))] Task<List<Order>> FindAsync(Query query)` |
| `Integer`, `Long`, `Boolean` | `int?`, `long?`, `bool?` |
| A parameter `List<Long>` | `IReadOnlyList<long>` or `List<long>`, not `IEnumerable<long>`: Java looks for a method with exactly this type |
| `throws NotFound` or a base class of it | `[KeplerFault(typeof(NotFound))]`. An unchecked exception that Java does not declare arrives as a `KeplerException`, whatever you write |
| `BigDecimal`, `Date`, an enum | `decimal?`, `DateTimeOffset?`, `OrderState?` |
| A nested class `Order.State` | `[KeplerType("com.acme.Order$State")]` |
| A field `qty` | A property `Qty`, or any name with `[KeplerName("qty")]` |

**Write every field of every class,** also those that you do not need. A field that is missing or misspelt is lost, and there is no error. For a result, the log has a warning the first time. For an argument, nobody is told, and the provider sees Java's default for it: a filter with a misspelt field selects too much.

**Leave out a `?` only where Java can have no null,** as with `int` and `boolean`. Otherwise one order without a total fails the whole call. So does a `BigDecimal` beyond the range or precision of `decimal`.

**Every member of an enum, too.** A result with a member that is missing fails the call.

**And every subclass that a provider can send,** with `AddType<T>()`. One that is not registered is read as the class that the contract names, and what it adds is lost, again with no more than a warning. A subclass of an exception needs its own `[KeplerFault]`. Otherwise it arrives as a `KeplerException`, and a `catch` of its base class misses it.

## 3. Check the contract

Nobody finds a missing field by reading. So let a test compare the contract with the Java classes.

**Write down what Java sends.** This needs only a JDK, and runs none of your code. `ContractText.java` is in the folder `java` of the package `Kepler.ContractCheck`, and in [`dotnet/src/Kepler.ContractCheck`](../../dotnet/src/Kepler.ContractCheck/ContractText.java).

```bash
java -cp "order-contract.jar:kepler.jar" ContractText.java orders.contract com.acme.OrderService
```

- On Windows, separate the jar files with `;`. JDK 8 cannot run a source file: compile it with `javac -d tool ContractText.java`, add `tool` to the class path, and write `ContractText` without `.java`.
- The class path needs your contract, what it refers to, and the Kepler jar, for its annotations.
- Name every service that the application uses, and classes that no operation mentions, such as a subclass from another jar. It finds subclasses and implementations in the same jar by itself. If it says that it skipped a class, something is missing on the class path. That matters only for a class that a provider can send.

**Compare it in a test,** and commit the text next to it. The project file of the test copies it to the output:

```xml
<None Include="orders.contract" CopyToOutputDirectory="PreserveNewest" />
```

```csharp
[Fact]
public void The_contract_is_that_of_the_providers()
{
    var java = JavaContract.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "orders.contract")));
    var differences = java.Compare(new ServiceCatalogue([typeof(IOrderService)], [typeof(ExpressOrder)]), new Dictionary<string, string>
    {
        ["com.acme.Order.internalNote: is a field only in Java, java.lang.String. What it has is lost"] = "This application does not show it",
        ["com.acme.ExpressOrder.internalNote: is a field only in Java, java.lang.String. What it has is lost"] = "The same",
    });
    Assert.Empty(differences);
}
```

The second list has the types of `AddType<T>()`. The dictionary has the differences that you want, as the test has printed them, each with its reason. So it covers nothing that changes later, and one that no longer exists is reported.

**It does not check** where a value can be null: such a null fails the call, or Java reads it as 0 in an argument. Nor what an `Object` or a type parameter of a Java class stands for. And it knows only the jar that you gave it: write the text anew when the providers change. **It is stricter than Java** in a few places: an argument `int` for a Java `long` would arrive, and so would the items of a `Set` in a property that is a list. Both are reported. If Java has such an operation next to one with an `Object`, the check compares the latter, although Java calls the former.

## 4. Take over the settings

```csharp
builder.Configuration.AddKeplerConf("kepler.conf").AddEnvironmentVariables().AddCommandLine(args);
builder.Services.AddKepler(kepler => kepler.UseZooKeeper().AddClient<IOrderService>());
```

Start with the `kepler.conf` of the Java consumer. Keys and defaults are the same. A later source overrides an earlier one, so environment variables and the command line come after the file. Without that order, a test consumer with the address of a test ZooKeeper in its environment calls production if the file says so. Take over as well what the Java consumer gets from `-D` and from its version and dynamic files: in Java they override `kepler.conf`.

**Read the log of the first start:** a warning names each key that has no effect in .NET.

| Key | What to do |
|---|---|
| `com.kepler.config.profile.enabled` | If it is `true`, settings can have a value for one service, such as `com.acme.orderservice.com.kepler.ack.impl.ackfuture.timeout`. **In .NET, name the profile:** `AddClient<IOrderService>("com.acme.orderservice")`. Java takes the lower-case name of the service if its bean has no `profile`. .NET does not, and then ignores these values without a warning |
| `com.kepler.zookeeper.zkfactory.auth` | **Leave it out.** Without it, and without `open_acl`, the node writes nothing to ZooKeeper. With it, the node shows itself there |
| `com.kepler.serial.serialid.serial` | Only `default` and `hessian2` exist. Leave out `jackson`: every Java provider reads Hessian |
| `com.kepler.connection.codec.codecheader.codec` | Must be `FOUR` on the Java side, the default. The port supports nothing else |
| `com.kepler.connection.codec.codecheader.max_frame` | .NET only, 16 MiB. Raise it if a reply can be larger |
| `com.kepler.zookeeper.zkcontext.root` | The same as in Java. Below another path there are no providers |

## 5. What is different for the caller

| | Java | .NET |
|---|---|---|
| Calls | Block the thread | `Task`. There is no blocking version |
| Time limit | In measurements, about half of the timeouts took twice the configured time | One deadline for the whole call, further attempts included |
| A connection is lost during a call | The call waits for its timeout | It fails at once with `CONNECTION_LOST`, or is repeated once if it has `[KeplerIdempotent]` |
| Failures of the framework | Several exceptions | `KeplerException` with a [code](spec.md#failure-model) |
| Exceptions that the operation does not declare | Arrive as they are, or as `KeplerRemoteException` | `KeplerException`. `RemoteType` has the name of what arrived. If that is `com.kepler.KeplerRemoteException`, the original name is only in the message |
| Headers | Can leak into later calls on the same thread | Belong to a `CallContext` |
| `@Async`, `@Compete`, `@Broadcast` | Have no effect | **Leave them out** to keep it that way. Their counterparts `[KeplerCompete]` and `[KeplerBroadcast]` do something, and need a switch |

## 6. What to watch

| Where | What |
|---|---|
| Meter `Kepler`, `rpc.client.call.duration` | Duration, and failures by `error.type` |
| Meter `Kepler`, `kepler.client.instances` | How many instances are connected, and how many are not |
| Meter `Kepler`, `kepler.contract.mismatches` | What a provider sends and the contract does not have, or the reverse. **It should stay at 0.** The log names each field and class once, at level warning. Arguments are not covered: Java does not say what it ignored |
| Meter `Kepler.ZooKeeper`, `kepler.registry.invalid_nodes` | Registrations that cannot be read |

[Traces and metrics](../../dotnet/README.md#traces-and-metrics) says how to export them.

## 7. Going back

Stop the application, and start the Java consumer. As long as the .NET one had neither `zkfactory.auth` nor `open_acl`, ZooKeeper has no trace of it, and no Java node knew of it, apart from the connections to its providers.
