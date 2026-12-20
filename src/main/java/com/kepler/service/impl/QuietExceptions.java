package com.kepler.service.impl;

import java.lang.reflect.InvocationTargetException;
import java.lang.reflect.Method;
import java.util.ArrayList;
import java.util.Arrays;
import java.util.Collections;
import java.util.HashMap;
import java.util.List;
import java.util.Map;

import org.apache.commons.logging.Log;
import org.apache.commons.logging.LogFactory;
import org.springframework.core.annotation.AnnotationUtils;

import com.kepler.annotation.QuietMethod;
import com.kepler.annotation.QuietThrowable;
import com.kepler.config.PropertiesUtils;
import com.kepler.method.Methods;
import com.kepler.protocol.Request;
import com.kepler.service.Exported;
import com.kepler.service.Imported;
import com.kepler.service.Quiet;
import com.kepler.service.Service;
import com.kepler.trace.Trace;

/**
 * @author kim 2015-12-15
 */
public class QuietExceptions implements Quiet, Imported, Exported {

	/**
	 * Whether to log quiet exceptions locally
	 */
	private static final boolean WARNING = PropertiesUtils.get(QuietExceptions.class.getName().toLowerCase() + ".warning", false);

	private static final List<Class<? extends Throwable>> EMPTY = Collections.unmodifiableList(new ArrayList<Class<? extends Throwable>>());

	private static final Log LOGGER = LogFactory.getLog(QuietExceptions.class);

	private final Map<Service, QuietMethods> quiets = new HashMap<Service, QuietMethods>();

	private final Methods methods;

	public QuietExceptions(Methods methods) {
		super();
		this.methods = methods;
	}

	/**
	 * Extract the quiet exceptions for every method of the service
	 * 
	 * @param service
	 * @throws Exception
	 */
	private void install(Service service) throws Exception {
		try {
			// Get the QuietMethods for the service
			QuietMethods methods = this.methods(this.quiets, service);
			for (Method each : Service.clazz(service).getMethods()) {
				// Register the quiet exception set for methods annotated with @QuietMethod
				QuietMethod method = AnnotationUtils.findAnnotation(each, QuietMethod.class);
				methods.put(each, method != null ? Arrays.asList(method.quiet()) : QuietExceptions.EMPTY);
			}
		} catch (ClassNotFoundException | NoClassDefFoundError e) {
			QuietExceptions.LOGGER.info("Class not found: " + service);
		}
	}

	/**
	 * Get the QuietMethods for the service
	 * 
	 * @param service
	 * @return
	 */
	private QuietMethods methods(Map<Service, QuietMethods> quiets, Service service) {
		QuietMethods methods = quiets.get(service);
		// Create if null
		methods = methods != null ? methods : new QuietMethods();
		// Write back
		quiets.put(service, methods);
		return methods;
	}

	@Override
	public void export(Service service, Object instance) throws Exception {
		this.install(service);
	}

	public void logout(Service service) throws Exception {
		this.quiets.remove(service);
	}

	@Override
	public void subscribe(Service service) throws Exception {
		this.install(service);
	}

	public void unsubscribe(Service service) throws Exception {
		this.quiets.remove(service);
	}

	public boolean quiet(Request request, Method method, Class<? extends Throwable> throwable) {
		try {
			// Guard case, exception annotated as quiet
			if (AnnotationUtils.findAnnotation(throwable, QuietThrowable.class) != null) {
				return true;
			}
			QuietMethods methods = this.quiets.get(request.service());
			// If both QuietMethods (non-generic) and the actual method are available, resolve via QuietMethods; if either is unavailable, fall back to the exception itself
			return (methods != null && method != null) ? methods.exceptions(method).contains(throwable) : false;
		} catch (Exception e) {
			QuietExceptions.LOGGER.debug(e.getMessage(), e);
			return false;
		}
	}

	@Override
	public boolean quiet(Request request, Class<? extends Throwable> throwable) {
		try {
			return this.quiet(request, this.methods.method(Service.clazz(request.service()), request.method(), request.types()).method(), throwable);
		} catch (Exception e) {
			QuietExceptions.LOGGER.debug(e.getMessage(), e);
			return false;
		}
	}

	public boolean print(Request request, Method method, Throwable throwable) {
		Throwable actual = InvocationTargetException.class.isAssignableFrom(throwable.getClass()) ? InvocationTargetException.class.cast(throwable).getTargetException() : throwable;
		String message = "[trace=" + request.get(Trace.TRACE) + "][message=" + actual.getMessage() + "]";
		boolean quiet = this.quiet(request, method, actual.getClass());
		if (!quiet) {
			// Non-quiet exceptions are logged at ERROR
			QuietExceptions.LOGGER.error(message, actual);
		} else {
			// Quiet exceptions are logged at WARN if configured (off by default)
			if (QuietExceptions.WARNING) {
				QuietExceptions.LOGGER.warn(message, actual);
			}
		}
		return quiet;
	}

	public boolean print(Request request, Throwable throwable) {
		Throwable actual = InvocationTargetException.class.isAssignableFrom(throwable.getClass()) ? InvocationTargetException.class.cast(throwable).getTargetException() : throwable;
		String message = "[trace=" + request.get(Trace.TRACE) + "][message=" + actual.getMessage() + "]";
		boolean quiet = this.quiet(request, actual.getClass());
		if (!quiet) {
			// Non-quiet exceptions are logged at ERROR
			QuietExceptions.LOGGER.error(message, actual);
		} else {
			// Quiet exceptions are logged at WARN if configured (off by default)
			if (QuietExceptions.WARNING) {
				QuietExceptions.LOGGER.warn(message, actual);
			}
		}
		return quiet;
	}

	private class QuietMethods {

		private final Map<Method, List<Class<? extends Throwable>>> quiet = new HashMap<Method, List<Class<? extends Throwable>>>();

		/**
		 * Method -> its quiet exceptions
		 * 
		 * @param method
		 * @param throwables
		 * @return
		 */
		private QuietMethods put(Method method, List<Class<? extends Throwable>> throwables) {
			this.quiet.put(method, throwables);
			return this;
		}

		public List<Class<? extends Throwable>> exceptions(Method method) {
			List<Class<? extends Throwable>> exceptions = this.quiet.get(method);
			return exceptions != null ? exceptions : QuietExceptions.EMPTY;
		}
	}
}
