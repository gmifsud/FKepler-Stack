# Kepler for .NET

The .NET port of the Kepler RPC stack. It joins a Kepler estate without changes to the Java nodes. The requirements and the plan are in the [PRD](../docs/dotnet-port/spec.md).

**State: slice S1.** Configuration, the service catalogue and the Hessian codec are implemented. There is no client or server yet.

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
| `src/Kepler.Hosting` | Configuration files, later the composition root | Every other source project |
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
