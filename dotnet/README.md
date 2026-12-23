# Kepler for .NET

The .NET port of the Kepler RPC stack. It joins a Kepler estate without changes to the Java nodes. The requirements and the plan are in the [PRD](../docs/dotnet-port/spec.md).

**State: slice S3.** A .NET node can call Java providers. It cannot provide services yet.

## Build and test

You need the .NET 10 SDK, a JDK (8 to 21) in `JAVA_HOME`, Maven and bash. On Windows, use WSL2.

```bash
cd dotnet && dotnet test
```

Run it from this folder, because `global.json` here selects the test runner. It builds the Java oracle, starts ZooKeeper and Java nodes on free ports, on the loopback interface only, and stops them again. Set `KEPLER_ORACLE_JAVA_HOME` to use a JDK other than `JAVA_HOME`.

| Project | Holds | May reference |
|---|---|---|
| `src/Kepler.Core` | Domain and ports | The .NET base library only |
| `src/Kepler.Hessian` | Hessian 1 and 2 codec | `Kepler.Core` |
| `src/Kepler.Sockets` | Frames on TCP connections | `Kepler.Core` |
| `src/Kepler.ZooKeeper` | Registry in ZooKeeper | `Kepler.Core`, `Kepler.Hessian` |
| `src/Kepler.Hosting` | Configuration files, dependency injection, the advertised address | Every other source project |
| `test/Kepler.Core.Tests` | Unit tests, the dependency rule, matrix coverage | |
| `test/Kepler.Contract.Tests` | Tests of each port's adapters, without other processes | |
| `test/Kepler.Interop.Tests` | Tests against live Java nodes | |
| `oracle` | The Java side: a service, a client that runs every case, a benchmark | |

## Rules that the tests enforce

- **Dependencies point inward** (`ArchitectureTests`). To add a project, add it to the rule there.
- **A delivered parity row has a test** (`ParityCoverageTests`). Mark a test with `[Parity("KP-…")]`. When a slice is done, raise `DeliveredThroughSlice`.
- **`oracle/expected.tsv` holds the result of every case for every client and server pairing.** Change a cell only with a reason: it is the definition of interoperability.

## Contracts

A contract is an interface that mirrors the Java one. `test/Shared/OracleContracts.cs` is a full example.

- Give the interface `[KeplerService]`, and every class, enum and exception of yours `[KeplerType]`, each with its **Java binary name**. Only registered types cross the wire.
- Methods return `Task` or `Task<T>`. Names follow Java's convention (`GetOrderAsync` is `getOrder`); `[KeplerName]` overrides one.
- Use nullable types for Java's boxed types: `int?` is `Integer`, `int` is `int`.
- `[KeplerFault]` is Java's `throws`.
- Every public property needs a public getter and setter, because it is a Java field. `[KeplerIgnore]` leaves one out.
- Prefer simple types as map keys and set items. A class of yours there is compared by its own `Equals` and `GetHashCode`, so they must cope with keys that a peer chose to collide, and with an object that contains itself. A record copes with neither.
- The catalogue is built when the node starts, and reports every problem at once.

## Calling a service

```csharp
builder.Configuration.AddKeplerConf("kepler.conf");
builder.Services.AddKepler(kepler => kepler.UseZooKeeper().AddClient<IOrderService>());
```

`IOrderService` is then an ordinary injected service. It works once the host has started, because that is when the node looks for providers.

- **One deadline covers the whole call**, further attempts included: `com.kepler.ack.impl.ackfuture.timeout`, or `CallContext.Timeout` for some calls. A `CancellationToken` as the last parameter of an operation cancels the wait. The provider does not learn of it.
- **A call is repeated only if that is safe.** If nothing has run, it goes to another instance for up to `actualinvoker.timeout` (3 s). If it may have run, it fails with `CONNECTION_LOST`, unless the operation has `[KeplerIdempotent]`: then it is repeated once. An error from a Java provider is never repeated, because it does not say what ran.
- **A lost connection fails its calls at once**, and is opened again after 100 ms at first and at most every `defaultconnects.delay` (5 s). The log says once when an instance is lost, and once when a new connection has lasted for `defaultconnects.delay`. On Linux, a provider that vanishes without a word is noticed within about a minute.
- **Failures are `KeplerException`** with a [code](../docs/dotnet-port/spec.md#failure-model). An exception that the operation declares with `[KeplerFault]` arrives as itself, unless a Java provider threw it with a cause: Java then sends only the root cause. `RemoteType` names any other Java exception.
- **`[KeplerOneWay]`** operations return when the request is handed to the connection. The caller never learns of a failure after that.
- **Headers and tags** belong to a context that flows into the calls below it, and never leaks into others:

  ```csharp
  using (CallContext.Current.With("user", id).Use())
  {
      await orders.GetOrderAsync(7);
  }
  ```

  A call with a tag prefers instances with that tag, then untagged ones. A tagged instance never gets a call that did not ask for it. The tag comes from `CallContext.Tag`, else the header `com.kepler.host.host.tag`, else the setting of that name. The setting needs no `headers.enabled` here. A Java client ignores it without that switch.
- **Generic calls** need no contract. Register the service with `AddGenericClient(key)`, then use `GenericClient`. Results of unregistered types arrive as maps of their fields. The Java method needs `@Generic`. As arguments, use simple types, `object[]`, `string[]`, `List<object>` and `Dictionary<string, object>`. Register any other type with `AddType<T>()`, `List<string>` included.

## Configuration

`AddKeplerConf(path)` reads a `kepler.conf` in Java's `.properties` format as an ordinary configuration source. Sources added later override it, so add environment variables and command-line arguments after it. Java's version and dynamic files need no special support: add them in the same way.

Keys, defaults and profiles are those of the [Java configuration reference](../docs/configuration-keys.md). These keys exist in .NET only:

| Key | Default | Meaning |
|---|---|---|
| `com.kepler.connection.codec.codecheader.max_frame` | `16777216` | The largest frame in bytes. A larger request is refused before it is sent. A larger reply ends the connection, because the rest of the stream cannot be trusted. Java allows 2 GB, so raise it if your replies are larger |
| `com.kepler.host.host.token_publish` | `false` | Publish the connect token, `host.token`, in the registry. Java clients take it from there, and so can anyone else who reaches ZooKeeper |
| `com.kepler.zookeeper.zkfactory.open_acl` | `false` | Publish without a credential. Anyone who reaches ZooKeeper can then change or remove the node's entries |
| `com.kepler.zookeeper.zkfactory.restrict_parents` | `false` | Let only the credential add nodes below the parents that this process creates. **This locks Java providers out**, so switch it on only once none are left |
| `com.kepler.zookeeper.zkfactory.start_unconnected` | `false` | Start without ZooKeeper and keep trying. Otherwise a node fails after `zkfactory.timeout_connect` |

The port ignores `zkfactory.retry_interval` and `retry_times`. It retries for as long as it runs, after 100 ms at first and at most every 10 s.

## Registry

```csharp
services.AddKepler(kepler => kepler.UseZooKeeper());
```

- **Publishing needs a credential**, unless `open_acl` is set. For the default `digest` scheme, set `com.kepler.zookeeper.zkfactory.auth` to `user:password`, from an environment variable or a secret store. With `restrict_parents`, every provider needs the same one. A consumer needs none.
- **A node publishes a private address that is not loopback, or fails to start.** This applies from slice S4, when a node can provide services. Java falls back to `localhost`. For a public address or a test on one machine, set `com.kepler.host.impl.serverhost.check` to `false`. Loopback is then the last choice, unless `serverhost.pattern` selects it.
- **A node that cannot be read is skipped.** The counter `kepler.registry.invalid_nodes` of the meter `Kepler.ZooKeeper` counts it once, and a warning names its path.
- **To use another registry**, register your own `IServiceRegistry`. `test/Shared/ServiceRegistryContract.cs` tests what it must do. `IChannelFactory` and `IPayloadCodec` can be replaced in the same way. A codec replaces the built-in one with the same serial.
