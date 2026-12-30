package com.kepler.testing;

import java.io.DataInputStream;
import java.io.DataOutputStream;
import java.lang.reflect.InvocationHandler;
import java.lang.reflect.Method;
import java.lang.reflect.Proxy;
import java.net.InetSocketAddress;
import java.net.ServerSocket;
import java.net.Socket;

import org.springframework.context.support.ClassPathXmlApplicationContext;

import com.kepler.KeplerValidateException;
import com.kepler.connection.Reject;
import com.kepler.generic.impl.DefaultMarker;
import com.kepler.header.Headers;
import com.kepler.header.HeadersContext;
import com.kepler.header.impl.LazyHeaders;
import com.kepler.host.impl.ServerHost;
import com.kepler.protocol.Request;
import com.kepler.protocol.RequestProcessor;
import com.kepler.protocol.RequestValidation;
import com.kepler.protocol.Response;
import com.kepler.quality.Quality;
import com.kepler.queue.QueueExecutor;
import com.kepler.service.Exported;
import com.kepler.service.ExportedContext;
import com.kepler.service.Service;
import com.kepler.trace.Trace;

import io.netty.buffer.ByteBuf;
import io.netty.buffer.Unpooled;

/**
 * The production DefaultServer on a loopback port (kepler-test-server.xml), called over a plain socket. A reply is available as bytes,
 * because what a failure must not contain is a property of the wire, not of the decoded exception.
 */
public final class LiveServer implements AutoCloseable {

	/**
	 * Header that carries the trace ID in every call
	 */
	public static final String TRACE_ID = "trace-of-the-call";

	private static final int WAIT_MS = 10000;

	private static final byte[] ACK = new byte[] { 1, 2, 3, 4 };

	private final ClassPathXmlApplicationContext context = new ClassPathXmlApplicationContext("kepler-test-server.xml");

	private final int port = this.context.getBean("kepler.host.local", ServerHost.class).port();

	/**
	 * Factory for Spring: a free loopback port
	 */
	public static ServerHost host() throws Exception {
		try (ServerSocket probe = new ServerSocket()) {
			probe.bind(new InetSocketAddress("127.0.0.1", 0));
			return new ServerHost.Builder(new ServerHost(new Doubles.FixedPid())).setHost("127.0.0.1").setPort(probe.getLocalPort()).setSid("live-server").setName("server").toServerHost();
		}
	}

	public LiveServer export(Service service, Object instance) throws Exception {
		for (String each : new String[] { "kepler.service.exported.quiet", "kepler.service.exported.context", "kepler.service.exported.generic", "kepler.service.exported.encoder" }) {
			this.context.getBean(each, Exported.class).export(service, instance);
		}
		return this;
	}

	/**
	 * For calls within the process, which do not pass DefaultServer
	 */
	public ExportedContext exported() {
		return this.context.getBean("kepler.service.exported.context", ExportedContext.class);
	}

	public static Request request(byte serial, Service service, String method, Class<?>[] types, Object... args) {
		return LiveServer.request(new LazyHeaders(), serial, service, method, types, args);
	}

	public static Request generic(byte serial, Service service, String method, Object args) {
		return LiveServer.request(new DefaultMarker().mark(new LazyHeaders()), serial, service, method, new Class<?>[] { args.getClass() }, args);
	}

	private static Request request(Headers headers, byte serial, Service service, String method, Class<?>[] types, Object... args) {
		return CodecBeans.REQUESTS.factory(serial).request(headers.put(Trace.TRACE, LiveServer.TRACE_ID), service, method, false, args, types, LiveServer.ACK, serial);
	}

	/**
	 * Payload of the reply, without the length prefix
	 */
	public byte[] call(Request request) throws Exception {
		ByteBuf encoded = CodecBeans.REQUEST_ENCODER.encode(request.service(), request.method(), request);
		byte[] payload = new byte[encoded.readableBytes()];
		encoded.readBytes(payload);
		encoded.release();
		try (Socket socket = new Socket("127.0.0.1", this.port)) {
			socket.setSoTimeout(LiveServer.WAIT_MS);
			DataOutputStream output = new DataOutputStream(socket.getOutputStream());
			output.writeInt(payload.length);
			output.write(payload);
			output.flush();
			DataInputStream input = new DataInputStream(socket.getInputStream());
			byte[] reply = new byte[input.readInt()];
			input.readFully(reply);
			return reply;
		}
	}

	public static Response decode(byte[] reply) throws Exception {
		return Response.class.cast(CodecBeans.RESPONSE_DECODER.decode(Unpooled.wrappedBuffer(reply)));
	}

	@Override
	public void close() {
		this.context.close();
	}

	/**
	 * Refuses two marked arguments: one as a validator does, one as a validator that itself failed
	 */
	public static final class Validation implements RequestValidation {

		public static final String INVALID = "invalid", BROKEN = "broken", CRASH = "crash";

		@Override
		public Object[] valid(Object[] args) throws KeplerValidateException {
			for (Object arg : args) {
				if (Validation.INVALID.equals(arg)) {
					throw new KeplerValidateException("[name=must not be empty]");
				}
				if (Validation.CRASH.equals(arg)) {
					throw new IllegalStateException("secret-of-the-validator");
				}
				if (Validation.BROKEN.equals(arg)) {
					throw new KeplerValidateException(new IllegalStateException("secret-of-the-validator"));
				}
			}
			return args;
		}

		@Override
		public Request valid(Request request) throws KeplerValidateException {
			this.valid(request.args());
			return request;
		}

		@Override
		public Scope scope() {
			return Scope.SERVICE;
		}
	}

	/**
	 * Collaborators of DefaultServer that do nothing on this path
	 */
	public static final class Inert {

		public static <T> T of(Class<T> type) {
			return type.cast(Proxy.newProxyInstance(Inert.class.getClassLoader(), new Class<?>[] { type }, new InvocationHandler() {
				@Override
				public Object invoke(Object proxy, Method method, Object[] args) {
					if (method.getName().equals("process")) {
						return args[0];
					}
					Class<?> type = method.getReturnType();
					return type == boolean.class ? (Object) false : type == long.class ? (Object) 0L : type == int.class ? (Object) 0 : null;
				}
			}));
		}

		public static Trace trace() {
			return Inert.of(Trace.class);
		}

		public static Reject reject() {
			return Inert.of(Reject.class);
		}

		public static Quality quality() {
			return Inert.of(Quality.class);
		}

		public static HeadersContext headers() {
			return Inert.of(HeadersContext.class);
		}

		public static QueueExecutor queue() {
			return Inert.of(QueueExecutor.class);
		}

		public static RequestProcessor processor() {
			return Inert.of(RequestProcessor.class);
		}
	}
}
