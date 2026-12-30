---
title: Build and run the Java stack
type: how-to
status: descriptive
date: 2026-12-23
revision: ddec6bf
tags: [kepler, build, jdk, baseline]
---

# Build and run the Java stack

Everything on this page was run on 2026-12-23 at revision `ddec6bf`, except where [ADR 0003](adr/0003-jdk16-without-add-opens.md) is cited: those results include its fix. It is the baseline for the [.NET port](dotnet-port/spec.md).

## Verdict

| JDK | Build and tests (`mvn -B verify`) | Run a node |
|---|---|---|
| 8 | Pass, 41/41 | **Works with no flags. Reference platform** |
| 11 | Pass, 27/27 | Works with no flags |
| 17, 21 | Pass, 39 of 41; `PROXY-001` and `PROXY-002` are skipped with Spring 4.2.4 ([ADR 0003](adr/0003-jdk16-without-add-opens.md)) | Works with no flags on Spring 5.1.20 or later. With the 4.2.4 that `pom.xml` declares, needs `--add-opens` |
| 25 | **Compile fails.** Passed 27/27 with `aspectjweaver` 1.9.24 before ADR 0003; not run since | As 17 and 21, and the newer `aspectjweaver` (expected; not run since ADR 0003) |

Class files target Java 8 (major version 52) on every JDK.

## Build

```bash
mvn -B verify
```

You need Maven, a JDK and access to Maven Central. The output is `target/kepler-all-<version>.jar`.

**JDK 25.** `javac` rejects `aspectjweaver-1.8.9.jar` with "Invalid CEN header (invalid zip64 extra data field size)". Setting `-Djdk.util.zip.disableZip64ExtraFieldValidation=true` does not help. `pom.xml` still declares 1.8.9.

## Runtime flags

Kepler's own code needs no flag to start. On JDK 16+ the Spring version decides whether the node does, because every node creates client proxies:

| Spring on the class path | Flag on JDK 16+ |
|---|---|
| 5.1.20, 5.2.25, 5.3.39 (tested) | None |
| 4.2.4, 4.3.30, 5.0.4, 5.1.0 (tested) | `--add-opens java.base/java.lang=ALL-UNNAMED` |

The older versions fail when `ImportedServiceFactory` creates a client proxy: their CGLIB opens `ClassLoader.defineClass` in a static initialiser. Providers create such proxies too, for the admin feeders. Spring is `provided`, so the application chooses the version. Use 5.3.x on JDK 17 or later.

**Exception, even with a supported Spring version:** a node still needs the flag if an aspect matches an imported interface and Spring proxies classes (`proxy-target-class="true"`). Spring then puts a second CGLIB proxy around the client proxy, and start-up fails (tested with 5.1.20 and 5.3.39). The setting applies to the whole application context. It can come from the application, or from importing `kepler-trace-delegate.xml` or `kepler-transaction-delegate.xml`, which both set it. Without it, Spring uses a JDK proxy there and no flag is needed.

Jackson needs no flag. 13 versions from 2.4.2 to 2.18.2 were tested on JDK 21.

These values still fail without a flag on JDK 17 and 21:

| Value | Result |
|---|---|
| `List.of(…)` and similar immutable collections, Hessian | `KeplerSerialException`. Opening `java.util` does not help: the value then fails to decode |
| An exception class with `writeReplace()`, Hessian | Fails to encode. Needs `--add-opens java.base/java.lang=ALL-UNNAMED` |
| An exception class with `@JsonAutoDetect(fieldVisibility = ANY)`, Jackson | Fails to encode, because Jackson opens the private fields of `Throwable`. Needs the same flag |
| An exception class that renames its `cause` property, Jackson 2.4.2 to 2.12.7 | Fails to decode. Needs the same flag. Jackson 2.13.5 and 2.18.2 decode it without its cause on JDK 21, with or without the flag |
| `NoSuchFileException`, `AccessDeniedException`, every tested Jackson version | Fail to decode. Need `--add-opens java.base/java.nio.file=ALL-UNNAMED` |
| `AssertionError`, Jackson 2.4.2 to 2.12.7 | Fails to decode. Needs `--add-opens java.base/java.lang=ALL-UNNAMED` |
| `ExecutionException`, every tested Jackson version | Fails to decode. Needs `--add-opens java.base/java.util.concurrent=ALL-UNNAMED` |
| `java.time.LocalDate` | Fails on every JDK. On 8 and 11 it overflows the stack |

`BigInteger`, `BigDecimal`, `Date`, enums, beans, `ArrayList` and `HashMap` work. So do `SQLException` and the common `java.lang` exceptions, such as `IllegalStateException`.

Setting `-Dcom.caucho.hessian.unsafe=false` restores Hessian's reflective path, which needs `--add-opens` on JDK 16+.

**`com.kepler.main.impl.Start` runs on JDK 8 only.** It casts the application class loader to `URLClassLoader` (`src/main/java/com/kepler/main/impl/Start.java:98`), which throws `ClassCastException` on 9+. Create the Spring context yourself instead, as below.

## Run a provider and a consumer

A node needs ZooKeeper and a `kepler.conf` on the class path. This example runs ZooKeeper in-process, so it needs nothing else installed. Run the blocks from the repository root, in one shell.

1. Build, and collect the class path.

```bash
mvn -B -q -DskipTests package dependency:build-classpath -Dmdep.outputFile=target/cp.txt
mkdir -p target/demo/src/demo target/demo/out
```

2. Write the service, its implementation and a launcher.

```bash
cat > target/demo/src/demo/Echo.java <<'JAVA'
package demo;
@com.kepler.annotation.Service(version = "1.0.0")
public interface Echo { String echo(String value); }
JAVA
cat > target/demo/src/demo/EchoImpl.java <<'JAVA'
package demo;
@com.kepler.annotation.Autowired
public class EchoImpl implements Echo { public String echo(String value) { return "echo:" + value; } }
JAVA
cat > target/demo/src/demo/Demo.java <<'JAVA'
package demo;
import java.net.InetSocketAddress;
import java.nio.file.Files;
import org.apache.zookeeper.server.NIOServerCnxnFactory;
import org.apache.zookeeper.server.ZooKeeperServer;
import org.springframework.context.support.ClassPathXmlApplicationContext;
public class Demo {
	public static void main(String[] args) throws Exception {
		if (args[0].equals("provider")) {
			NIOServerCnxnFactory zk = new NIOServerCnxnFactory();
			zk.configure(new InetSocketAddress("127.0.0.1", 22181), 50);
			zk.startup(new ZooKeeperServer(Files.createTempDirectory("snap").toFile(), Files.createTempDirectory("log").toFile(), 2000));
			new ClassPathXmlApplicationContext("provider.xml");
			System.out.println("PROVIDER READY");
			Thread.currentThread().join();
		}
		Echo echo = new ClassPathXmlApplicationContext("consumer.xml").getBean(Echo.class);
		System.out.println("RESULT " + echo.echo("hi"));
		System.exit(0);
	}
}
JAVA
```

3. Write the Spring wiring and the configuration.

```bash
NS='xmlns="http://www.springframework.org/schema/beans" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance" xsi:schemaLocation="http://www.springframework.org/schema/beans http://www.springframework.org/schema/beans/spring-beans.xsd"'
cat > target/demo/out/provider.xml <<XML
<beans $NS>
	<import resource="classpath:kepler-server.xml"/>
	<bean class="demo.EchoImpl"/>
</beans>
XML
cat > target/demo/out/consumer.xml <<XML
<beans $NS>
	<import resource="classpath:kepler-server.xml"/>
	<bean id="echo" class="com.kepler.service.imported.ImportedServiceFactory" parent="kepler.service.imported.abstract">
		<constructor-arg index="0" value="demo.Echo"/>
	</bean>
</beans>
XML
echo 'com.kepler.zookeeper.zkfactory.host=127.0.0.1:22181' > target/demo/out/kepler.conf
```

4. Compile and run.

```bash
export DEMO_CP="target/demo/out:target/classes:$(cat target/cp.txt)"
javac -cp "$DEMO_CP" -d target/demo/out target/demo/src/demo/*.java
java -cp "$DEMO_CP" demo.Demo provider > target/demo/provider.log 2>&1 &
DEMO_PID=$!
until grep -q 'PROVIDER READY' target/demo/provider.log; do sleep 0.5; done
java -cp "$DEMO_CP" demo.Demo consumer 2>/dev/null | grep RESULT
kill $DEMO_PID
```

The last block prints `RESULT echo:hi`. On JDK 16+, add the flag above to both `java` commands, because this class path has Spring 4.2.4.

## What a caller learns about a failure

A provider sends one of two things ([ADR 0005](adr/0005-callers-get-codes-not-exceptions.md)):

| The service threw | The caller gets |
|---|---|
| An exception that the interface's method declares, or one marked with `@QuietMethod` or `@QuietThrowable` | That exception, without its stack trace, cause and any other exception it holds |
| Anything else | `KeplerRemoteException: The service failed`. `code()` returns `INTERNAL` |

`throws Exception`, `Throwable`, `RuntimeException` and `Error` declare nothing. A declared exception inside an undeclared one counts as undeclared, unless reflection, a `Future` or a proxy put it there. The provider's log has the full exception, with the trace ID of the call (`[trace=…]`). Callers send a trace ID only if **both** `com.kepler.trace.trace.enabled` and `com.kepler.header.headers.enabled` are `true` on the caller. Both are off by default, and the log then says `[trace=null]`.

**If you replace Kepler's Spring files,** pass the bean `kepler.failures` to `DefaultServer`, `DefaultContext`, `DelegateMap` and `DelegateArray`.

**Before you upgrade a provider,** turn on trace IDs in its callers. The provider's log becomes the only place that says what went wrong, and the ID is what links a caller's failure to it.

Then look for callers that catch an exception the interface does not declare. The provider's log shows the candidates: its `ERROR` entries from `QuietExceptions` name every exception that a service threw. For each type that a caller needs, do one of these:

1. Declare it on the interface's method. An unchecked exception can be declared too.
2. Mark the class with `@QuietThrowable`, if it is an ordinary outcome. The provider then no longer logs it.

If you need time, start the provider with `-Dcom.kepler.failure.remotefailures.disclose=true`. It then sends exceptions as before, stack traces included, and says so in its log at start-up. Providers and consumers can be upgraded in any order.

## Measured behaviour worth knowing

These results came from live provider and consumer processes on JDK 8, unless noted. The spec's [parity matrix](dotnet-port/parity-matrix.md) decides what the port does about each.

| Case | Result |
|---|---|
| ACK timeout | Fires late. In 12 of 21 timeouts the caller waited **twice** the configured time (3,000 ms became about 6,000 ms). `AckFuture.java:397` compares with `>`; when the wait ends on the exact millisecond the loop waits a second full period |
| `@Broadcast` with its switch on, two providers | One provider is called, not two |
| `float` parameter, Hessian 1 and 2 | No response; the caller times out |
| `char` or `Character` parameter, Hessian 1 and 2 | `KeplerRemoteException` with the code `NOT_FOUND` |
| `Byte`, `Short` or `Float` result, Hessian 1 | `ClassCastException` in the caller. Hessian 2 is correct |
| `null` for a `Float` parameter, Hessian 1 and 2 | Fails with `NullPointerException` in the provider |
| `LocalDateTime`, Hessian 1 and 2 | Shrinks its fraction of a second a thousandfold: 500 ms arrives as 0.5 ms. A value before 1970 that has a fraction gets no response |
| `List` or `Set` result, Jackson | `NullPointerException` in the caller. `Map` is correct |
| `LocalDate` or `LocalDateTime` parameter, Jackson | No response; the caller times out |
| Emoji, `BigDecimal`, enums, `Date`, shared references, generic calls | Correct on Hessian 1 and 2 |
