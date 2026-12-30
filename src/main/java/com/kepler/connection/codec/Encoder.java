package com.kepler.connection.codec;

import java.lang.reflect.Method;
import java.util.HashMap;
import java.util.Map;

import org.apache.commons.logging.Log;
import org.apache.commons.logging.LogFactory;

import com.kepler.KeplerSerialException;
import com.kepler.config.PropertiesUtils;
import com.kepler.connection.stream.WrapOutputStream;
import com.kepler.failure.RemoteFailures;
import com.kepler.protocol.Protocols;
import com.kepler.serial.SerialID;
import com.kepler.serial.SerialOutput;
import com.kepler.serial.SerialResend;
import com.kepler.serial.Serials;
import com.kepler.service.Exported;
import com.kepler.service.Imported;
import com.kepler.service.Service;

import io.netty.buffer.ByteBuf;
import io.netty.buffer.ByteBufAllocator;
import io.netty.buffer.PooledByteBufAllocator;
import io.netty.buffer.UnpooledByteBufAllocator;
import io.netty.channel.AdaptiveRecvByteBufAllocator;
import io.netty.channel.RecvByteBufAllocator.Handle;
import io.netty.util.ReferenceCountUtil;

/**
 * @author KimShen
 *
 */
public class Encoder implements Imported, Exported {

	/**
	 * Whether to estimate the allocation size
	 */
	private static final boolean ESTIMATE = PropertiesUtils.get(Encoder.class.getName().toLowerCase() + ".estimate", true);

	/**
	 * Whether to allocate from the pooled allocator
	 */
	private static final boolean POOLED = PropertiesUtils.get(Encoder.class.getName().toLowerCase() + ".pooled", true);

	/**
	 * Adjustment factor
	 */
	private static final double ADJUST = PropertiesUtils.get(Encoder.class.getName().toLowerCase() + ".adjust", 0.75);

	private static final Log LOGGER = LogFactory.getLog(Encoder.class);

	/**
	 * Memory allocator
	 */
	private final ByteBufAllocator allocator = Encoder.POOLED ? PooledByteBufAllocator.DEFAULT : UnpooledByteBufAllocator.DEFAULT;

	/**
	 * Buffer-size estimators
	 */
	private final Map<ServiceAndMethod, Handle> estimates = new HashMap<ServiceAndMethod, Handle>();

	private final Protocols protocols;

	private final Serials serials;

	public Encoder(Serials serials, Protocols protocols) {
		super();
		this.protocols = protocols;
		this.serials = serials;
	}

	private Handle install(ServiceAndMethod service_method) throws Exception {
		synchronized (this) {
			Handle handle = this.estimates.get(service_method);
			// Double Check
			if (handle != null) {
				return handle;
			}
			this.estimates.put(service_method, (handle = AdaptiveRecvByteBufAllocator.DEFAULT.newHandle()));
			return handle;
		}
	}

	/**
	 * Install per service-method allocators (method overloads are not distinguished)
	 * 
	 * @param service
	 * @throws Exception
	 */
	private void install(Service service) throws Exception {
		try {
			for (Method method : Service.clazz(service).getMethods()) {
				ServiceAndMethod service_method = new ServiceAndMethod(service, method.getName());
				this.estimates.put(service_method, AdaptiveRecvByteBufAllocator.DEFAULT.newHandle());
			}
		} catch (ClassNotFoundException | NoClassDefFoundError e) {
			Encoder.LOGGER.info("Class not found: " + service);
		}
	}

	private void uninstall(Service service) throws Exception {
		this.estimates.remove(service);
	}

	@Override
	public void export(Service service, Object instance) throws Exception {
		this.install(service);
	}

	public void logout(Service service) throws Exception {
		this.uninstall(service);
	}

	@Override
	public void subscribe(Service service) throws Exception {
		this.install(service);
	}

	public void unsubscribe(Service service) throws Exception {
		this.uninstall(service);
	}

	/**
	 * Allocate a buffer of the estimated size
	 * 
	 * @param service_method
	 * @return
	 * @throws Exception
	 */
	private ByteBuf estimate(ServiceAndMethod service_method) throws Exception {
		if (Encoder.ESTIMATE) {
			Handle handle = this.estimates.get(service_method);
			return handle != null ? handle.allocate(this.allocator) : this.install(service_method).allocate(this.allocator);
		} else {
			return this.allocator.ioBuffer();
		}
	}

	/**
	 * @param output  serialisation factory
	 * @param stream 
	 * @param buffer  buffer size
	 * @param message actual message
	 * @param clazz serialisation type
	 * @param trace trace ID for the log
	 * @return
	 */
	private WrapOutputStream stream(SerialOutput output, WrapOutputStream stream, Integer buffer, Class<?> clazz, Object message, String trace) throws KeplerSerialException {
		try {
			output.output(message, clazz, stream, buffer);
		} catch (KeplerSerialException e) {
			// On a serialisation error, check whether the message should be resent
			if (SerialResend.class.isAssignableFrom(message.getClass())) {
				Encoder.LOGGER.error("[trace=" + trace + "][message=" + e.getMessage() + "]", e);
				output.output(SerialResend.class.cast(message).resend(RemoteFailures.unencodable(e)), clazz, stream.reset(), buffer);
			} else {
				throw e;
			}
		}
		return stream;
	}

	public ByteBuf encode(Service service, String method, Object message) throws Exception {
		return this.encode(service, method, message, null);
	}

	public ByteBuf encode(Service service, String method, Object message, String trace) throws Exception {
		// Serialisation strategy
		byte serial_id = SerialID.class.cast(message).serial();
		// Serialisation implementation
		SerialOutput serial_output = this.serials.output(serial_id);
		ServiceAndMethod service_method = new ServiceAndMethod(service, method);
		// Allocate the buffer
		ByteBuf buffer = this.estimate(service_method);
		try (WrapOutputStream stream = new WrapOutputStream(buffer.writeByte(serial_id))) {
			WrapOutputStream output = this.stream(serial_output, stream, (int) (buffer.capacity() * Encoder.ADJUST), this.protocols.protocol(serial_id), message, trace);
			if (Encoder.ESTIMATE) {
				output.record(this.estimates.get(service_method)).buffer();
			}
			return output.buffer();
		} catch (Exception exception) {
			// On exception, release the ByteBuf
			if (buffer.refCnt() > 0) {
				ReferenceCountUtil.release(buffer);
			}
			throw exception;
		}
	}

	private class ServiceAndMethod {

		private final Service service;

		private final String method;

		private ServiceAndMethod(Service service, String method) {
			super();
			this.service = service;
			this.method = method;
		}

		public int hashCode() {
			return this.service.hashCode() ^ this.method.hashCode();
		}

		public boolean equals(Object ob) {
			// Guard case1, null
			if (ob == null) {
				return false;
			}
			ServiceAndMethod target = ServiceAndMethod.class.cast(ob);
			// Guard case2, service or method differs
			if (!this.service.equals(target.service) || !this.method.equals(target.method)) {
				return false;
			}
			return true;
		}

		public String toString() {
			return "[service=" + this.service + "][method=" + this.method + "]";
		}
	}
}
