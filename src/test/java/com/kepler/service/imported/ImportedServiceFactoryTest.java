package com.kepler.service.imported;

import static org.junit.jupiter.api.Assertions.assertArrayEquals;
import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertFalse;
import static org.junit.jupiter.api.Assertions.assertSame;
import static org.junit.jupiter.api.Assertions.assertThrows;
import static org.junit.jupiter.api.Assertions.assertTrue;

import java.io.IOException;
import java.lang.reflect.Method;
import java.util.ArrayList;
import java.util.List;

import org.junit.jupiter.api.DisplayName;
import org.junit.jupiter.api.Test;
import org.opentest4j.TestAbortedException;
import org.springframework.cglib.core.CodeGenerationException;
import org.springframework.core.SpringVersion;

import com.kepler.config.Profile;
import com.kepler.id.IDGenerator;
import com.kepler.id.IDGenerators;
import com.kepler.invoker.Invoker;
import com.kepler.protocol.Request;
import com.kepler.protocol.RequestValidation;
import com.kepler.service.Imported;
import com.kepler.service.Service;
import com.kepler.testing.CodecBeans;

/**
 * Client proxy at the Invoker boundary: the production factory builds the proxy and the Request, and a recording Invoker answers.
 */
class ImportedServiceFactoryTest {

	private static final byte[] ACK = { 1, 2, 3 };

	private static final int[] SPRING_MINIMUM = { 5, 1, 20 };

	@com.kepler.annotation.Service(version = "1.0.0")
	public interface Echo {

		String echo(String value);
	}

	private static final class RecordingInvoker implements Invoker {

		private final List<Request> requests = new ArrayList<Request>();

		private final Throwable failure;

		private RecordingInvoker(Throwable failure) {
			this.failure = failure;
		}

		@Override
		public Object invoke(Request request, Method method) throws Throwable {
			this.requests.add(request);
			if (this.failure != null) {
				throw this.failure;
			}
			return "reply";
		}

		@Override
		public boolean actived() {
			return true;
		}
	}

	private static final class FixedIds implements IDGenerators, IDGenerator {

		@Override
		public IDGenerator get(Service service, Method method) {
			return this;
		}

		@Override
		public IDGenerator get(Service service, String method) {
			return this;
		}

		@Override
		public byte[] generate() {
			return ImportedServiceFactoryTest.ACK;
		}

		@Override
		public String name() {
			return "fixed";
		}
	}

	private static final class NoValidation implements RequestValidation {

		@Override
		public Object[] valid(Object[] args) {
			return args;
		}

		@Override
		public Request valid(Request request) {
			return request;
		}

		@Override
		public Scope scope() {
			return Scope.CLIENT;
		}
	}

	private static final class NoRegistry implements Imported {

		@Override
		public void subscribe(Service service) {
		}

		@Override
		public void unsubscribe(Service service) {
		}
	}

	/**
	 * ADR 0003: no flag is needed before JDK 16, or with Spring 5.1.20 or later
	 */
	private static boolean supported() {
		String java = System.getProperty("java.specification.version");
		if (java.startsWith("1.") || Integer.parseInt(java) < 16) {
			return true;
		}
		String[] spring = SpringVersion.getVersion().split("\\.");
		for (int index = 0; index < ImportedServiceFactoryTest.SPRING_MINIMUM.length; index++) {
			int difference = Integer.parseInt(spring[index]) - ImportedServiceFactoryTest.SPRING_MINIMUM[index];
			if (difference != 0) {
				return difference > 0;
			}
		}
		return true;
	}

	/**
	 * Reports the test as skipped on a platform that ADR 0003 documents as needing --add-opens, when it was not given
	 */
	private static Echo proxy(Invoker invoker) throws Exception {
		try {
			// Headers are off by default (Headers.ENABLED), so the header collaborators are never consulted
			return new ImportedServiceFactory<Echo>(Echo.class, invoker, new NoValidation(), CodecBeans.REQUESTS, null, null, new FixedIds(), new Profile(), CodecBeans.SERIALS, new NoRegistry()).getObject();
		} catch (LinkageError | CodeGenerationException e) {
			// CGLIB's static initialiser failed (Spring 4), or it could not define the proxy class (Spring 5.0 to 5.1.x)
			assertFalse(ImportedServiceFactoryTest.supported(), "client proxy failed on a supported platform, Spring " + SpringVersion.getVersion() + ": " + e);
			throw new TestAbortedException("Spring " + SpringVersion.getVersion() + " needs --add-opens on this JDK (ADR 0003)", e);
		}
	}

	@Test
	@DisplayName("PROXY-001: a call on an imported interface reaches the Invoker as a Request and returns its result; Object methods stay local")
	void callReachesInvoker() throws Exception {
		RecordingInvoker invoker = new RecordingInvoker(null);
		Echo echo = ImportedServiceFactoryTest.proxy(invoker);
		assertEquals("reply", echo.echo("ping"));
		assertTrue(echo.equals(echo));
		assertFalse(echo.equals(ImportedServiceFactoryTest.proxy(invoker)));
		assertEquals(System.identityHashCode(echo), echo.hashCode());
		assertEquals(echo.getClass().getName() + "@" + Integer.toHexString(System.identityHashCode(echo)), echo.toString());

		assertEquals(1, invoker.requests.size());
		Request request = invoker.requests.get(0);
		assertEquals(new Service(Echo.class.getName(), "1.0.0"), request.service());
		assertEquals("echo", request.method());
		assertArrayEquals(new Object[] { "ping" }, request.args());
		assertArrayEquals(ImportedServiceFactoryTest.ACK, request.ack());
		assertFalse(request.async());
	}

	@Test
	@DisplayName("PROXY-002: a checked exception that the interface does not declare reaches the caller unwrapped")
	void undeclaredExceptionIsNotWrapped() throws Exception {
		IOException failure = new IOException("undeclared");
		Echo echo = ImportedServiceFactoryTest.proxy(new RecordingInvoker(failure));
		assertSame(failure, assertThrows(Throwable.class, () -> echo.echo("ping")));
	}
}
