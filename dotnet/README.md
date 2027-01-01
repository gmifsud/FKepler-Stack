# Kepler for .NET

The .NET port of the Kepler RPC stack. It joins a Kepler estate without changes to the Java nodes. The requirements and the plan are in the [PRD](../docs/dotnet-port/spec.md).

**State: slices S0 to S9 are built, without JSON (S8c) and the Kepler-Admin feeds.** .NET and Java nodes can call each other in every combination. [What M1 contains, and what it does not](../docs/dotnet-port/m1.md).

## See it work

A demo shop of Java and .NET processes, and a page to break it: kill an instance during a call, slow one down, undo a payment.

```bash
cd dotnet && dotnet run --project sample/Shop
```

Open the address that it prints, which is `http://127.0.0.1:5080` unless you add `-- --port <number>`. Ctrl+C ends everything.

- **It needs** what [the tests](#build-and-test) need, except bash, and about 450 MB of memory. The first start takes longer, because Maven downloads the libraries of the Java part.
- **Only this machine can reach it.** The page kills processes, and Java nodes decode whatever they are sent, so nothing listens on another address. To see it from elsewhere, forward the port, and open it as `localhost` or `127.0.0.1`.
- **It is no template for production.** It is made to show failures. [What it shows, and how](../docs/dotnet-port/demo-design.md).

Tested on Linux. On Windows, use WSL2.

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
| `src/Kepler.Hosting` | Configuration files, dependency injection, the advertised address | Every source project above |
| `src/Kepler.ContractCheck` | Compares a contract with the Java classes, in the [tests of an application](../docs/dotnet-port/moving-a-consumer.md#3-check-the-contract) | `Kepler.Core` |
| `test/Kepler.Core.Tests` | Unit tests, the dependency rule, matrix coverage | |
| `test/Kepler.Contract.Tests` | Tests of each port's adapters, without other processes | |
| `test/Kepler.Interop.Tests` | Tests against live Java nodes | |
| `test/Kepler.Shop.Tests` | Plays the demo through HTTP, as its page does | |
| `sample/Shop` | The [demo](#see-it-work) | `Kepler.Hosting` |
| `oracle` | The Java side: a service, a client that runs every case, a benchmark | |
| `bench/Kepler.Bench` | The same benchmark for .NET. `oracle/baseline.sh` runs both | |

**To use the port in another application,** make packages: `dotnet pack Kepler.slnx -p:KeplerPack=true -o <directory>`. [Moving a Java consumer](../docs/dotnet-port/moving-a-consumer.md) goes on from there, and `sample/Consumer` is an example.

## Rules that the tests enforce

- **Dependencies point inward** (`ArchitectureTests`). To add a project, add it to the rule there.
- **A delivered parity row has a test** (`ParityCoverageTests`). Mark a test with `[Parity("KP-…")]`. When a slice is done, add it to `Delivered`.
- **`oracle/expected.tsv` holds the result of every case for every client and server pairing.** Change a cell only with a reason: it is the definition of interoperability. `oracle/generic.tsv` does the same for generic calls.

## Contracts

A contract is an interface that mirrors the Java one. `test/Shared/OracleContracts.cs` is a full example.

- Give the interface `[KeplerService]` with the version of the Java one (`1.0.0` if that has none), and every class, enum and exception of yours `[KeplerType]`, each with its **Java binary name**. Only registered types cross the wire.
- Methods return `Task` or `Task<T>`. Names follow Java's convention (`GetOrderAsync` is `getOrder`); `[KeplerName]` overrides one.
- Use nullable types for Java's boxed types: `int?` is `Integer`, `int` is `int`.
- `[KeplerFault]` is Java's `throws`.
- `[KeplerExpected]` is Java's `@QuietThrowable` on an exception, and `@QuietMethod` on an operation, where it names the exceptions. See [Traces and metrics](#traces-and-metrics).
- Every public property needs a public getter and setter, because it is a Java field. `[KeplerIgnore]` leaves one out.
- Prefer simple types as map keys and set items. A class of yours there is compared by its own `Equals` and `GetHashCode`, so they must cope with keys that a peer chose to collide, and with an object that contains itself. A record copes with neither. Where the key is an `object`, your classes are compared by reference.
- The catalogue is built when the node starts, and reports every problem at once. It does not know the Java classes, so what a missing field has gets lost, for an argument without a word. [Check the contract](../docs/dotnet-port/moving-a-consumer.md#3-check-the-contract) in a test.
- A running node warns when a result or a declared exception does not fit its contract: a field that only one side has, or a class within it that is not registered. It does so once for each difference, for the first 200. Your own `IContractObserver` replaces both the log and the [count](#traces-and-metrics). Call `NodeTelemetry.Mismatched` in it to keep the count.

## Calling a service

```csharp
builder.Configuration.AddKeplerConf("kepler.conf");
builder.Services.AddKepler(kepler => kepler.UseZooKeeper().AddClient<IOrderService>());
```

`IOrderService` is then an ordinary injected service. It works once the host has started, because that is when the node looks for providers.

- **One deadline covers the whole call**, further attempts included: `com.kepler.ack.impl.ackfuture.timeout`, or `CallContext.Timeout` for some calls. A `CancellationToken` as the last parameter of an operation cancels the wait. The provider does not learn of that, but it knows how much time the call has.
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
- **To reach one instance,** set `CallContext.Instance` to its sid (`com.kepler.host.impl.serverhost.sid`). Tags and weights do not matter then. If it is not connected, the call fails with `UNAVAILABLE` and goes nowhere else. Such a call always takes the network, even to the node itself. The calls that the service makes are free again.
- **Generic calls** need no contract. Register the service with `AddGenericClient(key)`, then use `GenericClient`. Results of unregistered types arrive as maps of their fields. The operation must allow it: with `@Generic` in Java, and [here](#generic-calls) in .NET. As arguments, use simple types, `object[]`, `string[]`, `List<object>` and `Dictionary<string, object>`. Register any other type with `AddType<T>()`, `List<string>` included.

### Calls to several instances

Three attributes on an operation of the contract. The provider needs none of them, and can be a Java node. Two follow here, and the third is [compete](#the-fastest-of-several-instances).

```csharp
[KeplerForkJoin]                       // one instance for each tag, and one result out of all
Task<IReadOnlyList<Order>> FindAsync(string customer);

[KeplerBroadcast]                      // every instance
Task EvictAsync(string key);
```

**Both need a switch,** as in Java. Without it, the call fails and names the setting, because one instance instead of all would look like a success.

| Setting | Effect |
|---|---|
| `com.kepler.invoker.forkjoin.impl.forkjoininvoker.actived` | Allows fork/join |
| `com.kepler.invoker.forkjoin.impl.forkjoininvoker.tags` | One branch for each entry, separated by `;`. It can have a value per profile. An entry can be a list with commas, like any tag. An empty one is for the instances without a tag, but not at the end. Without this setting, it is an ordinary call |
| `com.kepler.invoker.impl.broadcastinvoker.actived` | Allows broadcast |

| | Fork/join | Broadcast |
|---|---|---|
| Who gets it | One instance **with the tag,** for each entry. Java takes an untagged one if there is none | Every instance that the registry lists when the call begins: those with the first tag of the call that anyone has, or else those without a tag. Also with the priority `0`, or while [suspended](#when-a-provider-fails) |
| One of them fails | The call fails at once, and gives up the others | The others still get it. Then the call fails, and names every instance that did, unless it was for one only |
| Result | Joined in the order of the tags. A branch that returns null is left out | None. The operation must not have one |

- **For everything around it, it is one call:** one deadline, one place in the client limit, one answer of a fallback. Each branch has its own attempts, and shows as a call of its own in [traces and metrics](#traces-and-metrics).
- **`UNAVAILABLE` still promises that nothing has run,** in no branch. If it ran in part, the code is `INTERNAL`, unless a failure says more. An exception that the operation declares arrives as itself, but only inside if several instances of a broadcast fail.
- **An instance that is listed but not connected** gets a broadcast if the connection comes up within `actualinvoker.timeout` (3 s). Otherwise it counts as failed. So a node that has just died can make a broadcast fail until ZooKeeper notices.
- **A broadcast is not a queue.** An instance that registers a moment later misses it, and if the caller dies halfway, some have it and others do not.
- **An operation for a broadcast should stand repetition.** A node that crashed and is back gets it once, although the registry lists it twice for a while. But whoever repeats a broadcast that failed sends it to everybody again.
- **With `CallContext.Instance`,** only that instance gets the call.

**Joining.** Lists, sets and arrays are appended, and maps are merged: if two tags have the same key, the last one wins. Any other type needs a join of yours, or the node does not start. Arguments are the same for all, unless a fork of yours changes them. It must not change the lists or objects that it gets, because all branches share them. If a node [validates](#validation) the calls that it makes, it checks what the caller has passed, and not what a fork makes of it.

**The entries must not overlap.** If one instance has two of the tags, it can answer for both, and its data comes twice.

```csharp
kepler.AddFork("by-region", (arguments, tag, index) => [arguments[0], tag])
      .AddJoin("sum", (left, right) => (int)left + (int)right);

[KeplerForkJoin(Fork = "by-region", Join = "sum")]
Task<int> CountAsync(string customer, string region);
```

### The fastest of several instances

```csharp
[KeplerCompete(Span = 2), KeplerIdempotent]
Task<Price> QuoteAsync(string article);
```

The call goes to two different instances at once, and the first **answer** counts: a result, or an exception that the operation declares. Any other failure counts only if all have failed. So an instance that hangs does not slow the call down, as long as another one answers.

**It multiplies the load by `Span`,** also when nothing is slow. If your providers are slow because they are busy, it makes that worse.

| Setting | Effect |
|---|---|
| `com.kepler.invoker.impl.competeinvoker.actived` | Allows it. Without it, this is an ordinary call: the result is the same |
| `com.kepler.invoker.impl.competeinvoker.span` | Goes before the `Span` of every operation. It can have a value per profile. `1` makes the calls ordinary ones |

- **Only instances compete that the call could get to by itself:** those with its tag, or else the untagged ones, and none that has the priority `0` or is [suspended](#when-a-provider-fails). If there are fewer than `Span`, those do. If there is only one, or if you set `CallContext.Instance`, it is an ordinary call.
- **If all fail, you get one of the failures:** one after which something may have run, if there is any. Else `UNAVAILABLE`, if there is any, so that a [fallback](#when-a-provider-fails) can answer.
- **A node that has the service itself answers alone,** unless `com.kepler.invoker.impl.actualinvoker.local` is off.
- **All instances run the operation, and the losers are not told that they have lost.** So it must be `[KeplerIdempotent]`, and it cannot be one-way, or the node does not start.
- **Losing is not a failure of the instance.** So one that always hangs is never suspended by such calls, and gets its share of them for ever.
- **With [`roundrobin`](#which-instance-gets-a-call), only the first branch uses a turn.** Chance picks the others.
- **For the caller it is one call,** with one deadline and one place in the client limit. Each branch has its own attempts, and shows as a call of its own in [traces and metrics](#traces-and-metrics), the losers as `CANCELLED`.

### Undoing a step that failed

For work in several steps where a later one can fail: record what is needed to undo a step, run it, and undo it if it did not succeed, also after a crash.

```csharp
public sealed class CancelPayment(IPaymentService payments) : ICompensation<Payment>
{
    public Task CompensateAsync(Payment payment, CompensationContext context, CancellationToken cancellationToken) =>
        payments.CancelAsync(context.Id, cancellationToken);
}

builder.Services.AddKepler(kepler => kepler.AddClient<IPaymentService>()
    .AddCompensation<Payment, CancelPayment>("cancel-payment"));   // stands in the files, so it must stay the same

public sealed class Checkout(Undoable<Payment, CancelPayment> step, IPaymentService payments)
{
    public Task<Receipt> PayAsync(Payment payment, CancellationToken cancellationToken) =>
        step.RunAsync(payment, (id, ct) => payments.PayAsync(id, payment, ct), cancellationToken);
}
```

- **A step whose success the application has seen is never undone.**
- **Every step whose success is not noted in its file is undone at least once,** as long as the file is there and the handler can succeed. Any exception counts as "did not succeed", a timeout and a cancellation included. The application gets it at once, and undoing follows in the background.

If the process dies after the note and before the answer, the step stands, although nobody has heard of it. Nobody can promise "exactly once" here: a process can always die between the end of a step and the note of it. **So a handler must cope with three things:**

| It must cope with | Because |
|---|---|
| Being run twice | The process can die after the handler has finished, and before the file is gone |
| A step that never ran | The call may never have reached the provider |
| **A step that is still running** | After a timeout, the provider may still be working. `delay_interval` makes that less likely, but no more. The provider should remember the `id` as cancelled, and then refuse the step |

| Setting | Effect |
|---|---|
| `com.kepler.transaction.impl.defaulttransaction.actived` | Allows such steps. Without it, they fail and name the setting. Files that are still there wait until it is on again |
| `com.kepler.transaction.impl.filepersistent.dir` | The directory of the files. There is no default, and without it the node does not start. **It must outlast the container** |
| `com.kepler.transaction.impl.defaulttransaction.delay_interval` | Milliseconds before a step is undone, at least (`500`). It doubles for each further attempt, up to a minute, or stays the same if it is longer. Up to the same again is added at random |
| `com.kepler.transaction.impl.defaulttransaction.delay_times` | The most attempts for each step until the node starts again. No limit by default |
| `com.kepler.transaction.impl.defaulttransaction.thread` | The most attempts at once (`1`). A pause takes no place. **A handler that hangs keeps its place,** so give the calls that it makes a timeout |

- **If the file cannot be written, the step does not run,** and the call fails with `UNAVAILABLE`. If the note of a success cannot be written, the call fails with `INTERNAL`, and the step is undone. One case is left: the disk takes the note, reports an error, refuses every correction, and the process dies before the step is undone. The next start then takes it for a success.
- **The files hold the arguments, the headers and the tag of the call in plain text.** Kepler's tokens are left out, under the header names that this node is set to. A secret of yours in an argument or a header is not. On Linux and macOS only the owner can read them. On Windows they have the rights of the directory.
- **Arguments are written with System.Text.Json, as the type that is registered.** If they do not come back the same, the step does not run. Four losses go unnoticed: what a derived class adds, what is private or has `[JsonIgnore]`, the type of a value in an `object`, and the comparer of a dictionary or a set.
- **Each node needs a directory of its own.** A second process with the same one does not start. Some network drives cannot keep it out, and `DOTNET_SYSTEM_IO_DISABLEFILELOCKING` lets it in.
- **Whoever can write to the directory chooses what this node undoes.** On Linux and macOS, a node does not start if everybody can, and warns if the group can. It does not look at the owner, or at the directories above. So create it yourself, for the user of the node alone.
- **A file that is damaged, does not fit its type,** or has a name that nobody has registered, stays. The log has an error at each start. Move it away once you have dealt with it. The metrics count it until the next start.
- **The handler has a scope of its own,** and the headers and the tag that the step was called with, but not its deadline. When the node stops, its token ends. The next start goes on. **A handler that returns has undone the step,** so it must throw if it gives up because of its token.
- **It costs two `fsync`s before the step and one after it.** Here that is 0.5 ms (median).
- **A Java node's files cannot be read.** Let it finish them before you replace it. The node warns if there are any.

### Which instance gets a call

Chance decides, in proportion to the weight that each instance publishes (`com.kepler.host.host.priority`). These settings change that, under Java's names:

| Setting | Effect |
|---|---|
| `com.kepler.host.impl.defaulthostcontext.routing` | `roundrobin` instead of `default`: in as many calls in a row as the weights add up to, each instance gets exactly its weight. Each client counts for itself, and calls with different tags count separately. Second attempts are left to chance |
| `com.kepler.router.routing.loadbalance.location_enabled` and `.location_priority.<location>` | Adds a number to the weight of the instances in a location. `.location_priority` alone is the number for all other locations. A sum below zero counts as zero |
| `com.kepler.service.blocker.hostblocker.blocked_ip` | Hosts that this node never connects to: `[10.0.0.1][10.0.0.2]`. They must be written as in the registry. Without the brackets, Java blocks nothing, and a .NET node does not start |

### When a provider fails

All of this is off by default, as in Java, and each setting can have a value per profile.

| Setting | Effect |
|---|---|
| `com.kepler.ack.impl.acktimeoutimpl.demotion` | After so many calls in a row without an answer, an instance gets no more calls to that service, except for one trial at a time. If a trial is answered, the instance gets its share again |
| `com.kepler.invoker.impl.maininvoker.threshold_enabled` and `.threshold` | The most calls to a service at once. Another one fails at once with `RESOURCE_EXHAUSTED`. Attempts of the same call count once |
| `com.kepler.mock.impl.defaultmockercontext.mock` | The fallback answers calls that no instance could take |
| `com.kepler.invoker.impl.demoteinvoker.actived` and `.demote` | Switches the service off: no call leaves the node. The fallback answers, or the call fails with `UNAVAILABLE`. `.actived` has no profiles |

**Suspended instances**

- **What counts:** a timeout, or a connection that is lost before the reply. A provider that is too busy or fails is alive. A timeout does not count if the instance had less than half of the timeout that is configured for the service, because earlier attempts or the caller had used it up. **So give each service a realistic timeout:** with the default of 60 s, a caller that waits for 5 s says nothing about an instance. Several calls that one broken connection ends count one by one, so with a low limit, one break can suspend an instance.
- **The first trial** comes half to one `com.kepler.connection.impl.defaultconnects.delay` later (5 s by default), and the pauses grow to 12 times that.
- **A trial can take as long as any call.** So a service without a timeout may keep a provider suspended until the connection ends.
- **If every instance is suspended,** a call waits as if none were connected, and then fails with `UNAVAILABLE`.
- **Java counts differently:** timeouts of one method within a reporting period, and only while it reports to an admin server. Then it leaves the instance out for all services.

**A fallback** is an ordinary implementation of the contract, from the container:

```csharp
kepler.AddClient<IInventory>().AddFallback<IInventory, LocalInventory>();
```

It never answers a call that may have run: only `UNAVAILABLE` promises that none has. Generic calls have no fallback.

If no instance is there, the call looks for one until `com.kepler.invoker.impl.actualinvoker.timeout` or its own timeout is over, and only then the fallback answers. If the time of the request that caused the call is over first, it fails with `DEADLINE_EXCEEDED`, and no fallback answers. For an answer at once, make that shorter for the service, or switch the service off. If the caller set `CallContext.Timeout`, the calls that the fallback makes have what is left of it, which can be nothing. A fallback must not call its own service: that call would come back to it.

### Tags from web requests

Java has a servlet filter that takes the tag of a web request for the calls that it causes. In ASP.NET Core, this does the same, but only for tags that you know:

```csharp
string[] tags = ["blue", "green"];
app.Use(async (http, next) =>
{
    var tag = http.Request.Query["_kepler.tag"].ToString() is { Length: > 0 } inQuery ? inQuery : http.Request.Headers["_kepler.tag"].ToString();
    using (new CallContext { Tag = tags.Contains(tag) ? tag : "" }.Use())
    {
        await next(http);
    }
});
```

- **Without a tag that you know, the calls have none,** whatever `host.tag` says, as in Java. Use `null` instead of `""` if the setting should count.
- **Whoever can send a web request chooses which providers it reaches,** and the tag also applies to all further calls down the chain. Do not use it where that matters.
- **Keep the list.** A tag can be a long list itself, which costs time for every instance of every call.

## Providing a service

```csharp
builder.Services.AddKepler(kepler => kepler.UseZooKeeper().Serve<IOrderService, OrderService>());
```

Each call gets its own dependency injection scope. `Serve` can also take a profile, several versions, and aliases: other Java names for the same service. Their version and catalogue are the settings `exporteddiscovery.alias_version` and `alias_catalog`.

- **Every request that can be told apart gets one reply.** A declared exception (`[KeplerFault]`) arrives as itself, but without its cause. For any other, the caller learns only `INTERNAL` and "The service failed", and the log has the rest. A request that cannot be read far enough to find its ACK cannot be answered. It is logged. The same goes for a request in a format that this node does not know, such as JSON.
- **Services must be asynchronous.** They share the .NET thread pool with everything else in the process, as in ASP.NET Core. One blocked call never holds up its connection, but hundreds of them at once delay the whole node.
- **The `CancellationToken` of an operation** ends when the caller's connection does, when the caller has no time left (see [Time budgets](#time-budgets)), or when a stopping node runs out of patience. For a `[KeplerOneWay]` operation only the last counts, because nobody ever waits for one. A request that is already too late when it arrives is refused, if its Java caller sends deadlines (`ackfuture.timeout_propagate` and `com.kepler.header.headers.enabled`). As in Java, that needs clocks that agree.
- **A stopping node loses no calls.** It leaves the registry, serves for `demote_waiting` (0.5 s) more while clients notice, refuses new requests, waits up to `drain_timeout` (20 s) for the others, and closes. If the registry does not answer within 3 s, it goes on without it. Calls that are still running at the end are cancelled, and the log has their number. The host must allow for that: its `ShutdownTimeout` is 30 s by default. A node that is killed loses what it was working on. One that ends without a stop, because the application failed to start, gives its calls 5 s. The container is then already disposing its services, so calls that need them can fail.
- **A service is published once the whole application has started,** with the port that it really has. The node tries `serverhost.range` ports from `serverhost.port`, or that one alone if `serverhost.stable` is set.
- **A call to a service of the same node stays within the process,** also when no other node is reachable. It has the same deadline, context and failures as a remote one. **It is not copied, though:** both sides share the arguments and the result. Credentials and reject rules do not apply. The exception is a call that finds the [queue](#limits) of the service full: it becomes a remote call in every respect, to this node or another, or fails if `zkcontext.import` is off. `com.kepler.invoker.impl.actualinvoker.local` set to `false` switches this off.

### Time budgets

A .NET client tells a .NET provider how many milliseconds a call has left. When they are over, the provider cancels the operation and replies `DEADLINE_EXCEEDED`, which is not logged as a failure. The clocks of the nodes need not agree.

- **The calls that a service makes end with the request that it works on,** even if it passes no token on and they have longer timeouts of their own. So the time can only become less from hop to hop.
- **A context of its own does not change that.** `new CallContext { … }.Use()` in a service keeps the deadline.
- **Work that outlasts the request must say so.** Its calls fail otherwise. This applies to work that a service starts and does not wait for, and to cleaning up after a cancellation:

  ```csharp
  using (CallContext.Current.WithoutDeadline().Use())
  {
      await stock.ReleaseAsync(id);
  }
  ```

- **A Java node ends the chain.** It passes the budget on unread, and the next .NET node sees that it was for another node. That holds only if every node has a sid of its own, so do not put `serverhost.sid` into a file that nodes share.
- **`com.kepler.ack.impl.ackfuture.budget` set to `false`** switches it off, for a client or a provider, and also for one profile.
- **Java providers** understand only a deadline by the caller's clock. `com.kepler.ack.impl.ackfuture.timeout_propagate=true` sends it, as in Java. A .NET provider goes by the budget if there is one. A Java provider that finds a request too late does not answer at all.

### Limits

A node never works on more than it can take. [`max_requests` and `max_buffered`](#configuration) are its limits, and always apply. Two things keep one service or one caller from using them up:

**A service can have a queue of its own,** if `com.kepler.queue.impl.queueexecutorimpl.actived` is `true`:

```csharp
[KeplerQueue(Max = 20, Queue = 100)]
public sealed class ReportService : IReportService
```

- **At most `Max` calls run, and `Queue` more wait** in the order in which they came. Any other is refused with `RESOURCE_EXHAUSTED`, and a .NET client tries again later or elsewhere. So does the node itself, for its own calls, unless `zkcontext.import` is off. A one-way call that is refused is lost, and only the provider's log has it.
- **What the attribute leaves out, or sets to 0,** comes from `queueexecutorimpl.max` (twice the processors, at least 16, times two) and `.queue` (50), which can have a value per profile. A class without the attribute has no queue.
- **A call that waits leaves the queue** when its caller has no time left or hangs up. It has not run then. A one-way call stays until it has run or the node stops, because nobody waits for it.
- **A queue is not shared out among callers.** One of them can fill it, with few calls. Then the others are refused by this service, but by no other.
- **Calls from the same node count, too.** A service that calls itself through a full queue waits for itself, until the time is over.
- **Every version and alias has its own queue.**
- **In Java, the setting is inverted:** `actived=true` switches the queues off, and without it none is created. Its `core` has no meaning here, not even for the default of `max`, so set `max` if you had set `core`. Neither has the policy: calls that do not fit are always refused.

**A caller gets at most four times what is still free,** of the requests, their bytes and the bytes of waiting results. So one that is alone can have up to four fifths. The more there are, the less each gets, and something always stays free for the next. Beyond its share, a request is refused, and for a result the caller learns that it could not be sent.

- **A caller is an IP address,** with all its connections. Callers behind one proxy or NAT share an allowance. Whoever has many addresses has many allowances, so this protects from mistakes and not from an attack: restrict who can reach the port.
- **Connections are not shared out.** One caller can take all 10,000, and an idle one stays open.
- **Neither are requests that are still arriving.** One caller can use up `max_buffered` with large ones that it does not finish, for as long as `frame_timeout`. Others then lose their connections.
- **Every request that is refused is logged,** with a line of its own. Keep that in mind if you pay for logs.

### Generic calls

Callers without the contract, such as a gateway, can call operations that allow it:

```csharp
[KeplerGeneric]
Task<Receipt> PayAsync(string account, [KeplerName("class")] int category);
```

- **Parameter names become part of the contract,** because callers can use them. To rename one breaks such callers, unless `[KeplerName]` keeps the old name. It must be the name in Java if you replace a Java provider.
- **Values are converted** to the types that the operation declares, by [these rules](../docs/dotnet-port/wire-contract.md#6-generic-calls). A value that would have to be guessed is refused with `INVALID_ARGUMENT`. The message names the argument and the field, but not the value.
- **Objects arrive as maps,** and become your classes. A field that is missing or null keeps the value from the constructor.
- **A caller that does not know which overload it means** must send the types, also if only one of them accepts generic calls. Java picks one, and which one depends on the JVM.
- **A failure is a `KeplerGenericException` in Java,** as from a Java provider, unless the node refuses the call before it looks for the operation. It describes an exception that the operation declares. Of any other, it says only that the service failed.

| Setting | Effect |
|---|---|
| `com.kepler.generic.reflect.analyse.impl.defaultanalyser.automatic` | `true` opens all operations, apart from those with `[KeplerGeneric(false)]`. The node warns when it starts |
| `com.kepler.generic.reflect.analyse.impl.defaultanalyser.enabled` | `false` closes all of them |
| `com.kepler.generic.reflect.convert.impl.dateconvertor.format` | The format of a date that comes as text, in Java's notation: only `yyyy`, `MM`, `dd`, `HH`, `mm`, `ss`, `SSS`, the single letters `M`, `d`, `H`, `m` and `s`, and quoted text. The time zone is that of the node |

### Validation

A node can check arguments before the service sees them. It is off by default:

```csharp
builder.Services.AddKepler(kepler => kepler.AddValidation().Serve<IOrderService, OrderService>());

Task<Receipt> PayAsync([Required] Order? order, [Range(1, 100)] int parts);
```

- **It covers the calls that a node answers and those that it makes.** `AddValidation(ValidatedCalls.Served)` or `Made` chooses one. An invalid call that a node makes never leaves it. It is not repeated, and the breaker does not count it. A [fallback](#when-a-provider-fails) belongs to the calls that a node makes: with `Served` alone, it gets unchecked arguments.
- **The rules are the attributes of .NET's DataAnnotations,** on parameters and on properties, and `IValidatableObject`. .NET itself looks at one object only. Here, everything that an argument contains is checked, each object once. That follows the contract, as the codec does. Only in a call within the node can an `object` be something else, such as an array of a type that no contract has. Then nobody looks into it.
- **A property with `[KeplerIgnore]` is checked, too.** It never arrives, so `[Required]` on it makes a provider refuse every call.
- **Your own rules** are implementations of `IRequestValidator` in the container. They run as well, once `AddValidation` is there. All of them must leave the arguments as they are, and one that can take long must follow its `CancellationToken`.
- **The call fails with `INVALID_ARGUMENT`,** in Java as a `KeplerValidateException`. The message is `[order.lines[2].amount=...][parts=...]`, with at most 50 rules and 3,000 bytes. If there are more, it ends with ` and more`. **The caller sees the text of the attribute,** so it must not hold a secret. Kepler adds neither the value nor the key of a map.
- **A validator that throws** fails the call with `INTERNAL`. The log of a provider has the reason. A node that checks its own call gets it as the inner exception.
- **It takes time for each object,** about two microseconds for a small one. A request of 1 MB can hold a million. The check ends when the call does, and a service whose call has ended by then does not start. A node checks its own calls before their time begins to run.
- **An argument that is a sequence,** such as a LINQ query, is read once more. One that can be read only once would arrive empty.

### Who may call

All of these are off by default, as in Java.

| Setting | Effect |
|---|---|
| `com.kepler.token.impl.accesstokencontext.enabled` | Callers must send the secret `token_profile` of the service's profile. A node with the check and without a secret does not start. Java lets everybody in then |
| `com.kepler.token.impl.connecttokencontext.enabled` | Clients send the token that a provider has published. A .NET provider checks it only if `token_publish` is on, too, because callers cannot know it otherwise. It proves only that the caller can read the registry |
| `com.kepler.connection.reject.defaultrejectcontext.enabled` | Applies the rule `reject` of the service's profile: `service` refuses everybody if `servicereject.reject` is set, `address` refuses the peers in `addressreject.address`, and `complex` refuses if both do. A peer whose address every service refuses cannot even connect |

- **Secrets go no further than one hop.** A service that calls others does not pass on the tokens it was sent. Java does.
- **A Java client sends tokens only if `com.kepler.header.headers.enabled` is `true`.**
- **`addressreject.address` takes IP addresses and ranges,** such as `10.0.0.7,10.1.0.0/16`. Java takes host names from reverse DNS, which whoever owns an address can choose. A node with host names there does not start.
- **None of this encrypts anything.** Tokens cross the network in the clear, as in Java.

## Traces and metrics

The node reports through .NET's own `ActivitySource` and `Meter`, both named `Kepler`. Nothing is recorded until something listens. With OpenTelemetry, whose packages your application adds:

```csharp
builder.Services.AddOpenTelemetry()
    .WithTracing(traces => traces.AddSource("Kepler"))
    .WithMetrics(metrics => metrics.AddMeter("Kepler", "Kepler.ZooKeeper"));
```

Then add an exporter. Garbage collection, memory and threads come from .NET's `System.Runtime` meter.

| Instrument | Tags besides `rpc.system.name` |
|---|---|
| `rpc.client.call.duration`, `rpc.server.call.duration` | `rpc.method`, such as `com.acme.OrderService/getOrder`. After a failure `error.type`, and `rpc.status_code` if there is a [code](../docs/dotnet-port/spec.md#failure-model). On the client `server.address` and `server.port`, unless the call stayed within the node |
| `kepler.client.retries` | `rpc.method`, `error.type` of the attempt before |
| `kepler.client.suspensions` | `kepler.service`. Counts how often an [instance stopped getting calls](#when-a-provider-fails) |
| `kepler.client.fallbacks` | `rpc.method`. The call itself counts as failed with `UNAVAILABLE` in `rpc.client.call.duration`: the service has not answered |
| `kepler.client.pending_calls` | None |
| `kepler.client.instances` | `kepler.service`, `kepler.state`: `connected` or `disconnected` |
| `kepler.compensation.open` | None. Steps that are neither done nor [undone](#undoing-a-step-that-failed) |
| `kepler.compensation.oldest_age` | None. Seconds since the oldest of them began. **The one to put an alert on** |
| `kepler.compensation.attempts` | `kepler.compensation`, the name of the handler, and `kepler.outcome`: `undone` or `failed` |
| `kepler.server.connections`, `.requests`, `.request_bytes`, `.reply_bytes` | None. Results below 4 KiB do not count |
| `kepler.server.waiting_calls` | `kepler.service`. Calls in the [queue](#limits) of a service, if it has one |
| `kepler.contract.mismatches` | `kepler.type`, the Java name of the registered class. Counts each [difference to the contract](#contracts) once, so alert on any value above 0, not on a rate. There is no series before the first one |
| `kepler.server.lost`, `.abandoned` | None. Requests that could not be answered, and calls cancelled because the node had to stop |

- **A call counts once,** further attempts included, however it ends. So the number of errors is the number of measurements with `error.type`.
- **An operation that the node does not know is `_OTHER`,** and so is every generic call. Otherwise a caller could create any number of time series. The span has the real name.
- **A call within the node** counts on the client's side only, but with what its service threw. A one-way call counts when the service has finished, not when its caller goes on.
- **An expected failure is not an error.** It has the tag `kepler.expected_failure` in place of `error.type`, and the log has it at debug level. Its caller sees no difference. If the operation does not declare the exception, only the provider can know that it was expected.

**Traces cross Java nodes** if those have `com.kepler.header.headers.enabled=true`. They pass the W3C header `traceparent` on unread, and add no spans themselves. A Java node without that setting ends the trace.

- **A `tracestate`** of more than 512 characters, or with control characters, is dropped. The trace goes on without it.
- **A trace that Java began** goes on under the same ID, with zeros in front. An ID that is not hexadecimal, or longer than 32 digits, is hashed. The tag `kepler.trace` has the original. Such a trace always counts as sampled, because Java cannot say.
- **For Java's own tracing** (its `trace`, `span` and `start_time` headers), set `com.kepler.trace.trace.enabled=true` here as well. An existing `trace` is always passed on. Java nodes delete it if their own setting is off.

## Configuration

`AddKeplerConf(path)` reads a `kepler.conf` in Java's `.properties` format as an ordinary configuration source. Sources added later override it, so add environment variables and command-line arguments after it. Java's version and dynamic files need no special support: add them in the same way.

Keys, defaults and profiles are those of the [Java configuration reference](../docs/configuration-keys.md). These keys exist in .NET only:

| Key | Default | Meaning |
|---|---|---|
| `com.kepler.ack.impl.ackfuture.budget` | `true` | Send and follow [time budgets](#time-budgets) |
| `com.kepler.connection.impl.defaultserver.max_requests` | `10000` | The most requests that a node works on, and at most four fifths of them for one [caller](#limits). It answers others with `RESOURCE_EXHAUSTED` |
| `com.kepler.connection.impl.defaultserver.max_buffered` | `268435456` | The most bytes in memory, for each of three things: requests that are still arriving, requests that are worked on, and results that wait to be sent. Beyond it, the connection is closed, the request is refused, or the caller learns that the result could not be sent. Of the last two, one [caller](#limits) gets at most four fifths, or a single larger item. Up to 128 KiB for each connection are not counted, and neither are results below 4 KiB |
| `com.kepler.connection.impl.defaultserver.frame_timeout` | `60000` | Milliseconds that a request may take to arrive once it has begun. Then its connection is closed |
| `com.kepler.main.impl.start.drain_timeout` | `20000` | Milliseconds that a stopping node gives the calls it works on |
| `com.kepler.connection.codec.codecheader.max_frame` | `16777216` | The largest frame in bytes. A larger request is refused before it is sent. A larger reply ends the connection, because the rest of the stream cannot be trusted. Java allows 2 GB, so raise it if your replies are larger |
| `com.kepler.host.host.token_publish` | `false` | Publish the connect token, `host.token`, in the registry. Java clients take it from there, and so can anyone else who reaches ZooKeeper |
| `com.kepler.zookeeper.zkfactory.open_acl` | `false` | Publish without a credential. Anyone who reaches ZooKeeper can then change or remove the node's entries |
| `com.kepler.zookeeper.zkfactory.restrict_parents` | `false` | Let only the credential add nodes below the parents that this process creates. **This locks Java nodes out, those that only call others included:** they cannot create their entries, and do not start. Switch it on only once none are left. What a node has created with it stays so |
| `com.kepler.zookeeper.zkfactory.start_unconnected` | `false` | Start without ZooKeeper and keep trying. Otherwise a node fails after `zkfactory.timeout_connect` |

One default differs: a node accepts 10,000 connections (`resourcehandler.resources`), and Java any number. The port ignores `defaultserver.fragment`, because `max_frame` limits both directions, and the `idle_*` keys, because an idle connection is a healthy one (Java closes it after nine hours, and TCP keep-alive finds the dead ones). It ignores `zkfactory.retry_interval` and `retry_times`. It retries for as long as it runs, after 100 ms at first and at most every 10 s.

### Changing settings while a node runs

Whoever has the credential of a node can write to its settings, `/kepler_configs/<sid>`, as with Java nodes. The value is a Hessian 1 map from text to text. Send only what changes: what is missing from it stays as it is. A node also accepts everything that it has shown with one line changed, but then you vouch for all of it, and without `restrict_parents` somebody else may have written what you have read.

| Area | What can change | When |
|---|---|---|
| Calls | `ackfuture.timeout`, `.timeout_propagate`, `.budget`, `actualinvoker.interval`, `.timeout`, `trace.enabled` | Next call |
| Choice of an instance | `defaulthostcontext.routing`, `loadbalance.location_priority.<location>` | Next call |
| Protection of the caller | `acktimeoutimpl.demotion`, `maininvoker.threshold_enabled`, `.threshold`, `defaultmockercontext.mock`, `demoteinvoker.demote` | Next call |
| Protection of the provider | `defaultrejectcontext.reject`, `servicereject.reject`, `addressreject.address` | Next request, and the next connection |
| Registration | `host.priority`, `host.tag` | At once, also in the registry. The priority `0` takes a provider out of service, as long as another one has more |

- **All or nothing.** If one setting is unknown, needs a restart, is no valid value, names a profile that nothing here has, or has no effect because its switch (such as `demoteinvoker.actived`) is off, nothing changes. The log says which one and why, without its value. What only waits for another live setting is accepted, such as a limit while `threshold_enabled` is off.
- **The node answers in the same place, always:** the next version of the entry is what is in force, unless somebody else has written without a version. If that is not what you have written, look at its log. A push of more than 512 KiB, together with what is there, is refused.
- **Calls under way end by the rules that they began with.** A breaker stays open, and running calls still count for a new limit. Only those that began without any limit do not.
- **Write with the version that you have read.** If two write without, the later one wins. The node logs how many it could not read, but not what was in them.
- **It lasts as long as the process,** also in a new session. What must last longer belongs in the configuration.
- **With `open_acl` and no credential, a node accepts nothing,** because anyone could switch off its access rules. It puts back what was there within 10 s.

`Kepler.ZooKeeper` has a sender, which needs no node of its own:

```csharp
var sender = new SettingsSender(ZooKeeperOptions.From(settings)); // zkfactory.host, zkcontext.root and the node's own zkfactory.auth
var result = await sender.PushAsync(sid, new Dictionary<string, string> { ["com.kepler.ack.impl.ackfuture.timeout"] = "5000" });
```

| Result | Meaning |
|---|---|
| `Applied` | The node shows what you have asked for |
| `Refused` | The node has kept its settings, all of them. Its log says why |
| `NotConfirmed` | No answer within the timeout (15 s). The node can still apply it, so look before you send something else. Sending the same again does no harm |

- **It changes one node.** What to do if only some of your nodes accept a push is up to whoever writes the loop.
- **Java nodes need `isOpen: true`,** because anyone can write their entries, and also forge the answer. They show whatever they are sent, so `Applied` does not mean that it had an effect.
- **Several senders at once are fine.** Only a node with `open_acl` and no credential, which refuses everything anyway, mostly leaves them with `NotConfirmed`. Other tools should name the version that they have read. Otherwise what they write can pass for the node's answer.
- **It throws** if there is a secret among the changes, if the credential is not the node's, or if it is no `digest`.

## Registry

```csharp
services.AddKepler(kepler => kepler.UseZooKeeper());
```

- **Publishing needs a credential**, unless `open_acl` is set. For the default `digest` scheme, set `com.kepler.zookeeper.zkfactory.auth` to `user:password`, from an environment variable or a secret store. **Do not use one that a Java node has:** Java publishes its own in `/kepler_configs`, where everyone can read it. With `restrict_parents`, every provider needs the same one. A consumer needs none.
- **A node publishes a private address that is not loopback, or fails to start.** Java falls back to `localhost`. For a public address or a test on one machine, set `com.kepler.host.impl.serverhost.check` to `false`. Loopback is then the last choice, unless `serverhost.pattern` selects it.
- **An instance on the same machine is also tried at `localhost`,** if nobody answers at the address that it has published. It counts as such if that address is the one that this node publishes, or would. So a provider can listen on loopback only, even on WSL2, where the loopback interface has a second address. Java tries only `localhost` then. To try only what is published, set `com.kepler.connection.impl.defaultconnect.establish_loop` to `false`.
- **Every node shows what it is and how it is configured,** in `/kepler_status/<sid>` and `/kepler_configs/<sid>`, as Java nodes do. Everyone can read both, so the settings are only those that this port knows and that are no secret, and the command line is left out. They do include the address rules of a provider, and the status has the host, the process, the group (by default the user) and the operating system. A node that only calls others shows itself, too, if it has a credential or `open_acl`. If a node cannot write them, there is a warning, and the node works all the same.
- **A node that cannot be read is skipped.** The counter `kepler.registry.invalid_nodes` of the meter `Kepler.ZooKeeper` counts it once, and a warning names its path.
- **To use another registry**, register your own `IServiceRegistry`. `test/Shared/ServiceRegistryContract.cs` tests what it must do. `IChannelFactory`, `IChannelListenerFactory` and `IPayloadCodec` can be replaced in the same way, and `ChannelContract.cs` tests the first two. A codec replaces the built-in one with the same serial.
