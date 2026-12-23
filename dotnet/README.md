# Kepler for .NET

The .NET port of the Kepler RPC stack. It joins a Kepler estate without changes to the Java nodes. The requirements and the plan are in the [PRD](../docs/dotnet-port/spec.md).

**State: slice S2.** Configuration, the service catalogue, the Hessian codec and the ZooKeeper registry are implemented. There is no client or server yet.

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
| `src/Kepler.ZooKeeper` | Registry in ZooKeeper | `Kepler.Core`, `Kepler.Hessian` |
| `src/Kepler.Hosting` | Configuration files, dependency injection, the advertised address | Every other source project |
| `test/Kepler.Core.Tests` | Unit tests, the dependency rule, matrix coverage | |
| `test/Kepler.Contract.Tests` | Tests of each port's adapters, without a network | |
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

## Configuration

`AddKeplerConf(path)` reads a `kepler.conf` in Java's `.properties` format as an ordinary configuration source. Sources added later override it, so add environment variables and command-line arguments after it. Java's version and dynamic files need no special support: add them in the same way.

Keys, defaults and profiles are those of the [Java configuration reference](../docs/configuration-keys.md). These keys exist in .NET only:

| Key | Default | Meaning |
|---|---|---|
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
- **To use another registry**, register your own `IServiceRegistry`. `test/Shared/ServiceRegistryContract.cs` tests what it must do.
