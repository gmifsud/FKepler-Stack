package com.kepler.failure;

import static org.junit.jupiter.api.Assertions.assertArrayEquals;
import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertFalse;
import static org.junit.jupiter.api.Assertions.assertNotNull;
import static org.junit.jupiter.api.Assertions.assertNull;
import static org.junit.jupiter.api.Assertions.assertSame;
import static org.junit.jupiter.api.Assertions.assertThrows;
import static org.junit.jupiter.api.Assertions.assertTrue;

import java.io.BufferedReader;
import java.io.InputStreamReader;
import java.nio.charset.StandardCharsets;
import java.nio.file.Paths;
import java.util.ArrayList;
import java.util.Arrays;
import java.util.Collections;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;
import java.util.TreeMap;

import org.apache.log4j.AppenderSkeleton;
import org.apache.log4j.Logger;
import org.apache.log4j.spi.LoggingEvent;
import org.junit.jupiter.api.AfterAll;
import org.junit.jupiter.api.BeforeAll;
import org.junit.jupiter.api.DisplayName;
import org.junit.jupiter.api.Test;
import org.junit.jupiter.params.ParameterizedTest;
import org.junit.jupiter.params.provider.ValueSource;

import com.kepler.KeplerException;
import com.kepler.KeplerGenericException;
import com.kepler.KeplerRemoteException;
import com.kepler.KeplerSerialException;
import com.kepler.KeplerRoutingException;
import com.kepler.KeplerValidateException;
import com.kepler.generic.reflect.impl.DelegateArgs;
import com.kepler.mock.Mocker;
import com.kepler.protocol.Request;
import com.kepler.protocol.Response;
import com.kepler.service.Quiet;
import com.kepler.service.Service;
import com.kepler.testing.LiveServer;

/**
 * What a caller learns when a call fails, checked on the bytes that the production DefaultServer writes to a socket (ERR-002).
 */
class ServerFailureTest {

	private static final Service SERVICE = new Service(FaultService.class.getName(), "1.0.0");

	private static final Service MOCKED = new Service(FaultService.class.getName(), "1.0.0", "mocked");

	private static final Class<?>[] TEXT = new Class<?>[] { String.class };

	/**
	 * Names and texts that exist only on the provider.
	 */
	private static final String[] INTERNAL = new String[] { FaultService.SECRET, "FaultService.java", "InternalException", "Cyclic", "SQLException", "IllegalStateException", "AssertionError", "secret-of-the-validator", "DefaultContext" };

	private static final FaultService.Impl IMPL = new FaultService.Impl();

	private static LiveServer server;

	@BeforeAll
	static void start() throws Exception {
		ServerFailureTest.server = ServerFailureTest.start(ServerFailureTest.IMPL);
	}

	private static LiveServer start(FaultService service) throws Exception {
		return new LiveServer().export(ServerFailureTest.SERVICE, service).export(ServerFailureTest.MOCKED, new Mocker() {
			@Override
			public Object mock(Request request) throws Exception {
				switch (String.valueOf(request.args()[0])) {
				case "unreadable":
					throw new FaultService.Unreadable();
				case "unreadable-wrapper":
					throw new FaultService.UnreadableWrapper();
				case "coded":
					// As from another node: its code says nothing about this one
					throw new KeplerRemoteException(FaultService.SECRET).code("UNAVAILABLE");
				default:
					throw new FaultService.InternalException(FaultService.SECRET, null);
				}
			}
		});
	}

	@AfterAll
	static void stop() {
		ServerFailureTest.server.close();
	}

	private static byte[] reply(int serial, String method, String variant) throws Exception {
		return ServerFailureTest.server.call(LiveServer.request((byte) serial, ServerFailureTest.SERVICE, method, ServerFailureTest.TEXT, variant));
	}

	private static byte[] generic(int serial, String method, Object args) throws Exception {
		return ServerFailureTest.server.call(LiveServer.generic((byte) serial, ServerFailureTest.SERVICE, method, args));
	}

	private static DelegateArgs args(String variant) {
		return new DelegateArgs(new String[] { "java.lang.String" }, variant);
	}

	private static void assertClean(byte[] reply) {
		String text = new String(reply, StandardCharsets.ISO_8859_1);
		for (String each : ServerFailureTest.INTERNAL) {
			assertFalse(text.contains(each), () -> "\"" + each + "\" is in the reply: " + text);
		}
	}

	/**
	 * Decode a failure, and check everything that no failure may carry
	 */
	private static Throwable failure(byte[] reply) throws Exception {
		ServerFailureTest.assertClean(reply);
		Response response = LiveServer.decode(reply);
		assertFalse(response.valid(), "the call succeeded");
		Throwable throwable = response.throwable();
		assertEquals(0, throwable.getStackTrace().length, "stack frames");
		assertNull(throwable.getCause(), "cause");
		assertEquals(0, throwable.getSuppressed().length, "suppressed exceptions");
		return throwable;
	}

	private static void assertFailure(byte[] reply, Class<? extends KeplerException> type, String code, String message) throws Exception {
		Throwable throwable = ServerFailureTest.failure(reply);
		assertSame(type, throwable.getClass());
		assertEquals(message, throwable.getMessage());
		assertEquals(code, Coded.class.cast(throwable).code());
	}

	private static void assertInternal(byte[] reply) throws Exception {
		ServerFailureTest.assertFailure(reply, KeplerRemoteException.class, FailureCode.INTERNAL, "The service failed");
	}

	@ParameterizedTest(name = "serial {0}")
	@ValueSource(ints = { 0, 1, 2 })
	@DisplayName("SRV-001: an undeclared exception reaches the caller as a KeplerRemoteException with the code INTERNAL and nothing of the original")
	void undeclaredIsWithheld(int serial) throws Exception {
		for (String variant : new String[] { "jdk", "custom", "error", "cycle", "unreadable" }) {
			ServerFailureTest.assertInternal(ServerFailureTest.reply(serial, "undeclared", variant));
		}
		// A mocked service has no declared exceptions of its own
		ServerFailureTest.assertInternal(ServerFailureTest.server.call(LiveServer.request((byte) serial, ServerFailureTest.MOCKED, "undeclared", ServerFailureTest.TEXT, "jdk")));
		ServerFailureTest.assertInternal(ServerFailureTest.server.call(LiveServer.request((byte) serial, ServerFailureTest.MOCKED, "undeclared", ServerFailureTest.TEXT, "unreadable")));
		ServerFailureTest.assertInternal(ServerFailureTest.server.call(LiveServer.request((byte) serial, ServerFailureTest.MOCKED, "undeclared", ServerFailureTest.TEXT, "coded")));
		ServerFailureTest.assertInternal(ServerFailureTest.reply(serial, "echo", LiveServer.Validation.CRASH));
	}

	@ParameterizedTest(name = "serial {0}")
	@ValueSource(ints = { 0, 1, 2 })
	@DisplayName("SRV-002: failures that differ only in what is withheld are the same bytes")
	void withheldPartsDoNotInterfere(int serial) throws Exception {
		byte[] undeclared = ServerFailureTest.reply(serial, "undeclared", "jdk");
		for (String variant : new String[] { "custom", "error", "cycle", "unreadable" }) {
			assertArrayEquals(undeclared, ServerFailureTest.reply(serial, "undeclared", variant), variant);
		}
		assertArrayEquals(ServerFailureTest.reply(serial, "declared", "plain"), ServerFailureTest.reply(serial, "declared", "proxied"));
		assertArrayEquals(ServerFailureTest.reply(serial, "declared", "plain"), ServerFailureTest.reply(serial, "declared", "unreadable-cause"));
		assertArrayEquals(ServerFailureTest.reply(serial, "declared", "plain"), ServerFailureTest.reply(serial, "declared", "failing-cause"));
		// The service has decided against throwing the declared exception
		assertArrayEquals(undeclared, ServerFailureTest.reply(serial, "declared", "wrapped"));
		assertArrayEquals(ServerFailureTest.reply(serial, "declared", "message-from-cause"), ServerFailureTest.reply(serial, "declared", "closed-cause"));
		assertArrayEquals(ServerFailureTest.reply(serial, "declared", "message-from-cause"), ServerFailureTest.reply(serial, "declared", "message-from-other-cause"));
	}

	@ParameterizedTest(name = "serial {0}")
	@ValueSource(ints = { 0, 1, 2 })
	@DisplayName("SRV-003: a declared exception arrives as itself with its message and fields, without the exceptions it holds, and the service's own object is unchanged")
	void declaredIsStripped(int serial) throws Exception {
		FaultService.OrderException received = (FaultService.OrderException) ServerFailureTest.failure(ServerFailureTest.reply(serial, "declared", "full"));
		assertEquals("no-stock", received.getMessage());
		assertEquals("sku-7", received.sku);
		assertNull(received.origin);
		assertNull(received.history);
		assertNull(received.details);
		assertNull(received.reference);

		FaultService.OrderException thrown = (FaultService.OrderException) ServerFailureTest.IMPL.thrown;
		assertTrue(thrown.getStackTrace().length > 0);
		assertNotNull(thrown.getCause());
		assertNotNull(thrown.origin);
		assertEquals(1, thrown.getSuppressed().length);
	}

	@ParameterizedTest(name = "serial {0}")
	@ValueSource(ints = { 0, 1, 2 })
	@DisplayName("SRV-004: a declared exception loses a message that the JDK took from its cause")
	void messageFromCauseIsWithheld(int serial) throws Exception {
		Throwable received = ServerFailureTest.failure(ServerFailureTest.reply(serial, "declared", "message-from-cause"));
		assertSame(FaultService.OrderException.class, received.getClass());
		// Jackson 2.4 reads every absent message as the text "null"
		assertEquals("null", String.valueOf(received.getMessage()));
		// Keeps the cause in a field of its own
		received = ServerFailureTest.failure(ServerFailureTest.reply(serial, "declared", "own-cause"));
		assertSame(javax.xml.transform.TransformerException.class, received.getClass());
		assertEquals("null", String.valueOf(received.getMessage()));
	}

	@ParameterizedTest(name = "serial {0}")
	@ValueSource(ints = { 0, 1, 2 })
	@DisplayName("SRV-005: \"throws Exception\" declares nothing")
	void broadClauseDeclaresNothing(int serial) throws Exception {
		byte[] reply = ServerFailureTest.reply(serial, "broad", "any");
		ServerFailureTest.assertInternal(reply);
		assertFalse(new String(reply, StandardCharsets.ISO_8859_1).contains("OrderException"));
	}

	@ParameterizedTest(name = "serial {0}")
	@ValueSource(ints = { 0, 1, 2 })
	@DisplayName("SRV-006: a quiet exception keeps its type, because callers match on it")
	void quietKeepsType(int serial) throws Exception {
		Throwable annotated = ServerFailureTest.failure(ServerFailureTest.reply(serial, "quiet", "annotated"));
		assertSame(FaultService.OutcomeException.class, annotated.getClass());
		assertEquals("expected", annotated.getMessage());

		// IllegalStateException is internal everywhere else, so this reply is checked on its own
		Throwable listed = LiveServer.decode(ServerFailureTest.reply(serial, "quiet", "listed")).throwable();
		assertSame(IllegalStateException.class, listed.getClass());
		assertEquals("expected", listed.getMessage());
		assertEquals(0, listed.getStackTrace().length);
	}

	@ParameterizedTest(name = "serial {0}")
	@ValueSource(ints = { 0, 1, 2 })
	@DisplayName("SRV-007: an unknown service or method is reported with the code NOT_FOUND and names only what the caller asked for")
	void unknownTarget(int serial) throws Exception {
		Service unknown = new Service("com.acme.Missing", "1.0.0");
		ServerFailureTest.assertFailure(ServerFailureTest.server.call(LiveServer.request((byte) serial, unknown, "any", ServerFailureTest.TEXT, "x")), KeplerRoutingException.class, FailureCode.NOT_FOUND, "None invoker for " + unknown);
		ServerFailureTest.assertFailure(ServerFailureTest.reply(serial, "missing", "x"), KeplerRemoteException.class, FailureCode.NOT_FOUND, "No such method: missing for service: " + ServerFailureTest.SERVICE);
	}

	@ParameterizedTest(name = "serial {0}")
	@ValueSource(ints = { 0, 1, 2 })
	@DisplayName("SRV-008: refused arguments are reported with the code INVALID_ARGUMENT and the validator's text, unless that text comes from an exception")
	void invalidArguments(int serial) throws Exception {
		ServerFailureTest.assertFailure(ServerFailureTest.reply(serial, "echo", LiveServer.Validation.INVALID), KeplerValidateException.class, FailureCode.INVALID_ARGUMENT, "[name=must not be empty]");
		ServerFailureTest.assertFailure(ServerFailureTest.reply(serial, "echo", LiveServer.Validation.BROKEN), KeplerValidateException.class, FailureCode.INVALID_ARGUMENT, "The arguments are not valid");
	}

	@ParameterizedTest(name = "serial {0}")
	@ValueSource(ints = { 0, 1, 2 })
	@DisplayName("SRV-009: a result that cannot be encoded is reported without the serialiser's message")
	void unencodableResult(int serial) throws Exception {
		byte[] reply = ServerFailureTest.reply(serial, "unencodable", "any");
		ServerFailureTest.assertFailure(reply, KeplerRemoteException.class, FailureCode.INTERNAL, "The result could not be encoded");
		assertFalse(new String(reply, StandardCharsets.ISO_8859_1).contains("Unencodable"));
	}

	// Not Jackson, which cannot encode a KeplerGenericException (docs/testing.md, Known gaps)
	@ParameterizedTest(name = "serial {0}")
	@ValueSource(ints = { 0, 1 })
	@DisplayName("SRV-010: a generic call gets a KeplerGenericException that describes only declared exceptions")
	void genericCall(int serial) throws Exception {
		ServerFailureTest.assertFailure(ServerFailureTest.generic(serial, "undeclared", ServerFailureTest.args("custom")), KeplerGenericException.class, FailureCode.INTERNAL, "The service failed");
		ServerFailureTest.assertFailure(ServerFailureTest.generic(serial, "broad", ServerFailureTest.args("any")), KeplerGenericException.class, FailureCode.INTERNAL, "The service failed");
		ServerFailureTest.assertFailure(ServerFailureTest.generic(serial, "echo", ServerFailureTest.args(LiveServer.Validation.INVALID)), KeplerGenericException.class, FailureCode.INVALID_ARGUMENT, "[name=must not be empty]");
		ServerFailureTest.assertFailure(ServerFailureTest.generic(serial, "missing", ServerFailureTest.args("x")), KeplerGenericException.class, FailureCode.NOT_FOUND, "No such method: missing for service: " + ServerFailureTest.SERVICE);
		ServerFailureTest.assertFailure(ServerFailureTest.generic(serial, "echo", new DelegateArgs(new String[] { "com.acme.Missing" }, "x")), KeplerGenericException.class, FailureCode.INVALID_ARGUMENT, "The arguments do not fit the method");
		ServerFailureTest.assertFailure(ServerFailureTest.generic(serial, "echo", "neither a bean nor arguments"), KeplerGenericException.class, FailureCode.INVALID_ARGUMENT, "Unsupported request");

		ServerFailureTest.assertFailure(ServerFailureTest.generic(serial, "echo", ServerFailureTest.args(LiveServer.Validation.CRASH)), KeplerGenericException.class, FailureCode.INTERNAL, "The service failed");
		KeplerGenericException declared = (KeplerGenericException) ServerFailureTest.failure(ServerFailureTest.generic(serial, "declared", ServerFailureTest.args("full")));
		assertEquals("[exception=" + FaultService.OrderException.class + "][message=no-stock]", declared.getMessage());
		assertEquals(Collections.singletonList(FaultService.OrderException.class.getName()), declared.getThrowableClass());
		assertNull(declared.code());
	}

	@Test
	@DisplayName("SRV-011: every withheld exception is logged once at error level, with its cause and the trace ID of the call")
	void withheldIsLoggedOnce() throws Exception {
		final List<LoggingEvent> events = Collections.synchronizedList(new ArrayList<LoggingEvent>());
		AppenderSkeleton appender = new AppenderSkeleton() {
			@Override
			protected void append(LoggingEvent event) {
				events.add(event);
			}

			@Override
			public void close() {
			}

			@Override
			public boolean requiresLayout() {
				return false;
			}
		};
		Logger.getRootLogger().addAppender(appender);
		try {
			ServerFailureTest.reply(1, "undeclared", "custom");
			ServerFailureTest.assertLogged(events, FaultService.InternalException.class);
			ServerFailureTest.reply(1, "declared", "full");
			ServerFailureTest.assertLogged(events, FaultService.OrderException.class);
			ServerFailureTest.generic(1, "undeclared", ServerFailureTest.args("jdk"));
			ServerFailureTest.assertLogged(events, IllegalStateException.class);
			ServerFailureTest.reply(1, "echo", LiveServer.Validation.BROKEN);
			ServerFailureTest.assertLogged(events, KeplerValidateException.class);
			ServerFailureTest.reply(1, "echo", LiveServer.Validation.CRASH);
			ServerFailureTest.assertLogged(events, IllegalStateException.class);
			ServerFailureTest.reply(1, "declared", "self-caused");
			ServerFailureTest.assertLogged(events, FaultService.SelfCaused.class);
			ServerFailureTest.reply(1, "undeclared", "unreadable");
			LoggingEvent unreadable = ServerFailureTest.assertLogged(events, Exception.class);
			String text = unreadable.getRenderedMessage() + Arrays.toString(unreadable.getThrowableStrRep());
			assertTrue(text.contains(FaultService.Unreadable.class.getName()) && text.contains("FaultService$Impl.undeclared"), text);
			ServerFailureTest.reply(1, "declared", "unreadable-cause");
			ServerFailureTest.assertLogged(events, FaultService.OrderException.class);
			ServerFailureTest.reply(1, "missing", "x");
			ServerFailureTest.assertLogged(events, NoSuchMethodException.class);
			ServerFailureTest.generic(1, "missing", ServerFailureTest.args("x"));
			ServerFailureTest.assertLogged(events, NoSuchMethodException.class);
			ServerFailureTest.reply(1, "unencodable", "any");
			ServerFailureTest.assertLogged(events, KeplerSerialException.class);
			ServerFailureTest.server.call(LiveServer.request((byte) 1, ServerFailureTest.MOCKED, "undeclared", ServerFailureTest.TEXT, "jdk"));
			ServerFailureTest.assertLogged(events, FaultService.InternalException.class);
		} finally {
			Logger.getRootLogger().removeAppender(appender);
		}
	}

	private static LoggingEvent assertLogged(List<LoggingEvent> events, Class<? extends Throwable> type) {
		List<LoggingEvent> failures = new ArrayList<LoggingEvent>();
		synchronized (events) {
			for (LoggingEvent event : events) {
				if (event.getThrowableInformation() != null) {
					failures.add(event);
				}
			}
			events.clear();
		}
		assertEquals(1, failures.size(), "log entries with an exception");
		Throwable logged = failures.get(0).getThrowableInformation().getThrowable();
		logged = logged instanceof java.lang.reflect.InvocationTargetException ? logged.getCause() : logged;
		assertSame(type, logged.getClass());
		assertEquals(org.apache.log4j.Level.ERROR, failures.get(0).getLevel());
		assertTrue(failures.get(0).getRenderedMessage().contains("[trace=" + LiveServer.TRACE_ID + "]"), failures.get(0).getRenderedMessage());
		return failures.get(0);
	}

	@Test
	@DisplayName("SRV-012: a call within the process fails as a remote call does")
	void localCall() throws Exception {
		for (String[] each : new String[][] { { "undeclared", "custom" }, { "declared", "full" }, { "broad", "any" }, { "missing", "x" }, { "echo", LiveServer.Validation.BROKEN }, { "echo", LiveServer.Validation.CRASH } }) {
			Throwable remote = ServerFailureTest.failure(ServerFailureTest.reply(1, each[0], each[1]));
			Throwable local = assertThrows(Throwable.class, () -> ServerFailureTest.server.exported().get(ServerFailureTest.SERVICE).invoke(LiveServer.request((byte) 1, ServerFailureTest.SERVICE, each[0], ServerFailureTest.TEXT, each[1]), null));
			assertSame(remote.getClass(), local.getClass(), each[0]);
			assertEquals(remote.getMessage(), local.getMessage(), each[0]);
			assertNull(local.getCause(), each[0]);
			assertEquals(0, local.getStackTrace().length, each[0]);
		}
	}

	@Test
	@DisplayName("SRV-016: a call within the process to a mocked service fails as a remote call does")
	void localMock() throws Exception {
		for (String variant : new String[] { "jdk", "unreadable-wrapper" }) {
			KeplerRemoteException local = assertThrows(KeplerRemoteException.class, () -> ServerFailureTest.server.exported().get(ServerFailureTest.MOCKED).invoke(LiveServer.request((byte) 1, ServerFailureTest.MOCKED, "undeclared", ServerFailureTest.TEXT, variant), null));
			assertEquals("The service failed", local.getMessage(), variant);
			assertEquals(FailureCode.INTERNAL, local.code(), variant);
			assertNull(local.getCause(), variant);
		}
	}

	@ParameterizedTest(name = "serial {0}")
	@ValueSource(ints = { 0, 1, 2 })
	@DisplayName("SRV-020: a declared exception that is one of Kepler's own does not pass on the code of another node")
	void relayedCode(int serial) throws Exception {
		ServerFailureTest.assertFailure(ServerFailureTest.reply(serial, "declared", "relayed"), KeplerRemoteException.class, null, "no-stock");
	}

	// Not Jackson, which cannot read an ExecutionException (docs/build-and-run.md)
	@ParameterizedTest(name = "serial {0}")
	@ValueSource(ints = { 0, 1 })
	@DisplayName("SRV-021: a declared exception arrives even if it is of a type that also serves as a wrapper, or has a field that cannot be read")
	void declaredWrapper(int serial) throws Exception {
		Throwable wrapper = ServerFailureTest.failure(ServerFailureTest.reply(serial, "declared", "execution"));
		assertSame(java.util.concurrent.ExecutionException.class, wrapper.getClass());
		assertEquals("no-stock", wrapper.getMessage());
		FaultService.OrderException unreadable = (FaultService.OrderException) ServerFailureTest.failure(ServerFailureTest.reply(serial, "declared", "unreadable-field"));
		assertEquals("sku-7", unreadable.sku);
		assertNull(unreadable.reference);
	}

	@Test
	@DisplayName("SRV-022: the last step before a reply lets through only what was made for a caller in this process")
	void boundary() throws Exception {
		RemoteFailures failures = new RemoteFailures(LiveServer.Inert.of(Quiet.class));
		Request request = LiveServer.request((byte) 1, ServerFailureTest.SERVICE, "undeclared", ServerFailureTest.TEXT, "any");
		KeplerRemoteException foreign = new KeplerRemoteException(FaultService.SECRET).code("UNAVAILABLE");
		foreign.setStackTrace(new StackTraceElement[0]);
		for (Throwable each : new Throwable[] { new IllegalStateException(FaultService.SECRET), foreign, new FaultService.Unreadable() }) {
			KeplerRemoteException made = (KeplerRemoteException) failures.reply(request, each);
			assertEquals("The service failed", made.getMessage());
			assertEquals(FailureCode.INTERNAL, made.code());
			assertSame(made, failures.reply(request, made));
		}
	}

	@ParameterizedTest(name = "serial {0}")
	@ValueSource(ints = { 0, 1 })
	@DisplayName("SRV-018: an exception of an inner class does not bring the service along")
	void innerClass(int serial) throws Exception {
		assertEquals("no-stock", ServerFailureTest.failure(ServerFailureTest.reply(serial, "declared", "anonymous")).getMessage());
	}

	// Not Jackson, which has never sent private fields without a getter
	@ParameterizedTest(name = "serial {0}")
	@ValueSource(ints = { 0, 1 })
	@DisplayName("SRV-017: a declared subclass of KeplerException keeps its own field with the name code")
	void ownCode(int serial) throws Exception {
		assertEquals("OUT_OF_STOCK", ((FaultService.CodedException) ServerFailureTest.failure(ServerFailureTest.reply(serial, "declared", "coded"))).code);
		assertEquals(42, ((FaultService.NumberedException) ServerFailureTest.failure(ServerFailureTest.reply(serial, "declared", "numbered"))).code);
	}

	@Test
	@DisplayName("SRV-013: with the disclose setting, failures arrive as they did before")
	void disclosed() throws Exception {
		// The setting is read once, at class loading, so it needs a JVM of its own
		String classpath = System.getProperty("surefire.test.class.path", System.getProperty("java.class.path"));
		Process process = new ProcessBuilder(Paths.get(System.getProperty("java.home"), "bin", "java").toString(), "-D" + RemoteFailures.class.getName().toLowerCase() + ".disclose=true", "-cp", classpath, Disclosed.class.getName()).redirectErrorStream(true).start();
		Map<String, String> actual = new TreeMap<String, String>();
		StringBuilder output = new StringBuilder();
		try (BufferedReader reader = new BufferedReader(new InputStreamReader(process.getInputStream(), StandardCharsets.UTF_8))) {
			for (String line = reader.readLine(); line != null; line = reader.readLine()) {
				output.append(line).append('\n');
				if (line.startsWith("CASE ")) {
					actual.put(line.split(" ", 3)[1], line.split(" ", 3)[2]);
				}
			}
		}
		assertEquals(0, process.waitFor(), output.toString());

		Map<String, String> expected = new TreeMap<String, String>();
		expected.put("undeclared/jdk", "java.lang.IllegalStateException: " + FaultService.SECRET + " frames=true");
		expected.put("undeclared/custom", "java.sql.SQLException: " + FaultService.SECRET + " frames=true");
		expected.put("declared/full", "java.sql.SQLException: " + FaultService.SECRET + " frames=true");
		expected.put("declared/plain", FaultService.OrderException.class.getName() + ": no-stock frames=true");
		expected.put("broad/any", FaultService.OrderException.class.getName() + ": " + FaultService.SECRET + " frames=true");
		expected.put("missing/x", "java.lang.NoSuchMethodException: No such method: missing for class: interface " + FaultService.class.getName() + "[classes=[class java.lang.String]] frames=true");
		expected.put("echo/broken", "com.kepler.KeplerValidateException: java.lang.IllegalStateException: secret-of-the-validator frames=false");
		expected.put("generic", "com.kepler.KeplerGenericException: [exception=" + FaultService.InternalException.class + "][message=" + FaultService.SECRET + "] frames=false");
		expected.put("unknown", "com.kepler.KeplerRoutingException: None invoker for " + new Service("com.acme.Missing", "1.0.0") + " frames=false");
		expected.put("unencodable", "com.kepler.KeplerSerialException frames=false");
		assertEquals(expected, actual, output.toString());
	}

	/**
	 * Child JVM of SRV-013
	 */
	public static final class Disclosed {

		public static void main(String[] none) throws Exception {
			try (LiveServer server = ServerFailureTest.start(new FaultService.Impl())) {
				ServerFailureTest.server = server;
				Map<String, byte[]> replies = new LinkedHashMap<String, byte[]>();
				for (String each : new String[] { "undeclared/jdk", "undeclared/custom", "declared/full", "declared/plain", "broad/any", "missing/x", "echo/broken" }) {
					replies.put(each, ServerFailureTest.reply(1, each.split("/")[0], each.split("/")[1]));
				}
				replies.put("generic", ServerFailureTest.generic(1, "undeclared", ServerFailureTest.args("custom")));
				replies.put("unencodable", ServerFailureTest.reply(1, "unencodable", "any"));
				replies.put("unknown", server.call(LiveServer.request((byte) 1, new Service("com.acme.Missing", "1.0.0"), "any", ServerFailureTest.TEXT, "x")));
				for (Map.Entry<String, byte[]> each : replies.entrySet()) {
					Throwable throwable = LiveServer.decode(each.getValue()).throwable();
					// The serialiser's message is not part of the check
					System.out.println("CASE " + each.getKey() + " " + (each.getKey().equals("unencodable") ? throwable.getClass().getName() : throwable) + " frames=" + (throwable.getStackTrace().length > 0) + (throwable instanceof Coded && Coded.class.cast(throwable).code() != null ? " code" : ""));
				}
			}
			System.exit(0);
		}
	}
}
