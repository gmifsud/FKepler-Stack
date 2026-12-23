---
title: Build and run the Java stack
type: how-to
status: descriptive
date: 2026-12-23
revision: ddec6bf
tags: [kepler, build, jdk, baseline]
---

# Build and run the Java stack

Everything on this page was run on 2026-12-23 at revision `ddec6bf`. It is the baseline for the [.NET port](dotnet-port/spec.md).

## Verdict

| JDK | Build and tests (`mvn -B verify`) | Run a node |
|---|---|---|
| 8 | Pass, 27/27 | **Works with no flags. Reference platform** |
| 11 | Pass, 27/27 | Works with no flags |
| 17, 21 | Pass, 27/27 | Needs `--add-opens`. Without it the node does not start |
| 25 | **Compile fails.** Passes 27/27 with `aspectjweaver` 1.9.24 | Needs the same flag and the newer `aspectjweaver` |

Class files target Java 8 (major version 52) on every JDK.

## Build

```bash
mvn -B verify
```

You need Maven, a JDK and access to Maven Central. The output is `target/kepler-all-<version>.jar`.

**JDK 25.** `javac` rejects `aspectjweaver-1.8.9.jar` with "Invalid CEN header (invalid zip64 extra data field size)". Setting `-Djdk.util.zip.disableZip64ExtraFieldValidation=true` does not help. `pom.xml` still declares 1.8.9.

## Runtime flags

On JDK 16+ every node, provider or consumer, needs this flag:

```text
--add-opens java.base/java.lang=ALL-UNNAMED
```

The vendored Hessian fork opens private fields of `StackTraceElement` in a static initialiser (`src/main/java/com/kepler/com/caucho/hessian/io/StackTraceElementDeserializer.java:57`). Without the flag the `kepler.serial.hessian.1` bean fails, and so does the context. Removing Jackson from the class path does not help.

With only that flag, JDK types outside `java.lang` still fail on JDK 17, 21 and 25:

| Value | Result | Extra flag |
|---|---|---|
| `BigInteger` | `KeplerSerialException` | `--add-opens java.base/java.math=ALL-UNNAMED` (tested on 17) |
| `java.sql.SQLException` as a failure | Caller gets `KeplerSerialException` in its place | `--add-opens java.sql/java.sql=ALL-UNNAMED` (not tested) |
| `java.time.LocalDate` | Fails on every JDK. On 8 and 11 it overflows the stack | None |

`BigDecimal`, `Date`, enums, beans and collections work. So do `java.lang` exceptions.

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

The last block prints `RESULT echo:hi`. On JDK 16+, add the flag above to both `java` commands.

## Measured behaviour worth knowing

These results came from live provider and consumer processes on JDK 8, unless noted. The spec's [parity matrix](dotnet-port/parity-matrix.md) decides what the port does about each.

| Case | Result |
|---|---|
| ACK timeout | Fires late. In 12 of 21 timeouts the caller waited **twice** the configured time (3,000 ms became about 6,000 ms). `AckFuture.java:397` compares with `>`; when the wait ends on the exact millisecond the loop waits a second full period |
| `@Broadcast` with its switch on, two providers | One provider is called, not two |
| `float` parameter, Hessian 1 and 2 | No response; the caller times out |
| `char` or `Character` parameter, Hessian 1 and 2 | `NoSuchMethodException` |
| `Byte`, `Short` or `Float` result, Hessian 1 | `ClassCastException` in the caller. Hessian 2 is correct |
| `null` for a `Float` parameter, Hessian 1 and 2 | `NullPointerException` |
| `LocalDateTime`, Hessian 1 and 2 | Shrinks its fraction of a second a thousandfold: 500 ms arrives as 0.5 ms. A value before 1970 that has a fraction gets no response |
| `List` or `Set` result, Jackson | `NullPointerException` in the caller. `Map` is correct |
| `LocalDate` or `LocalDateTime` parameter, Jackson | No response; the caller times out |
| Declared exception that has a cause | The caller gets the cause (`SQLException`), not the declared `OrderException` |
| Emoji, `BigDecimal`, enums, `Date`, shared references, generic calls | Correct on Hessian 1 and 2 |
