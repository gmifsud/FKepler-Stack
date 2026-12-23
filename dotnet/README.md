# Kepler for .NET

The .NET port of the Kepler RPC stack. It joins a Kepler estate without changes to the Java nodes. The requirements and the plan are in the [PRD](../docs/dotnet-port/spec.md).

**State: slice S0.** Only configuration is implemented. There is no client or server yet.

## Build and test

You need the .NET 10 SDK, a JDK (8 to 21) in `JAVA_HOME`, Maven and bash. On Windows, use WSL2.

```bash
cd dotnet && dotnet test
```

Run it from this folder, because `global.json` here selects the test runner. It builds the Java oracle, starts ZooKeeper and Java nodes on free ports, on the loopback interface only, and stops them again. Set `KEPLER_ORACLE_JAVA_HOME` to use a JDK other than `JAVA_HOME`.

| Project | Holds | May reference |
|---|---|---|
| `src/Kepler.Core` | Domain and ports | The .NET base library only |
| `src/Kepler.Hosting` | Configuration files, later the composition root | Every other source project |
| `test/Kepler.Core.Tests` | Unit tests, the dependency rule, matrix coverage | |
| `test/Kepler.Interop.Tests` | Tests against live Java nodes | |
| `oracle` | The Java side: a service, a client that runs every case, a benchmark | |

## Rules that the tests enforce

- **Dependencies point inward** (`ArchitectureTests`). To add a project, add it to the rule there.
- **A delivered parity row has a test** (`ParityCoverageTests`). Mark a test with `[Parity("KP-…")]`. When a slice is done, raise `DeliveredThroughSlice`.
- **`oracle/expected.tsv` holds the result of every case for every client and server pairing.** Change a cell only with a reason: it is the definition of interoperability.

## Configuration

`AddKeplerConf(path)` reads a `kepler.conf` in Java's `.properties` format as an ordinary configuration source. Sources added later override it, so add environment variables and command-line arguments after it. Java's version and dynamic files need no special support: add them in the same way.
