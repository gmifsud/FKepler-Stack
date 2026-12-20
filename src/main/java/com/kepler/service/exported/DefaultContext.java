package com.kepler.service.exported;

import java.lang.reflect.Method;
import java.util.HashMap;
import java.util.Map;
import java.util.concurrent.Future;

import org.apache.commons.logging.Log;
import org.apache.commons.logging.LogFactory;

import com.kepler.KeplerRemoteException;
import com.kepler.KeplerValidateException;
import com.kepler.config.PropertiesUtils;
import com.kepler.generic.GenericDelegate;
import com.kepler.generic.GenericResponse;
import com.kepler.invoker.Invoker;
import com.kepler.method.Methods;
import com.kepler.mock.Mocker;
import com.kepler.protocol.Request;
import com.kepler.protocol.RequestValidation;
import com.kepler.service.Exported;
import com.kepler.service.ExportedContext;
import com.kepler.service.Quiet;
import com.kepler.service.Service;

/**
 * @author kim 2015-07-08
 */
public class DefaultContext implements ExportedContext, ExportedServices, Exported {

	/**
	 * Whether the same service may be exported more than once
	 */
	private static final boolean CONFLICT = PropertiesUtils.get(DefaultContext.class.getName().toLowerCase() + ".conflict", true);

	private static final Log LOGGER = LogFactory.getLog(DefaultContext.class);

	/**
	 * Service to invoker
	 */
	private final Map<Service, Invoker> invokers = new HashMap<Service, Invoker>();

	/**
	 * Service to instance
	 */
	private final Map<Service, Object> services = new HashMap<Service, Object>();

	private final RequestValidation validation;

	private final GenericDelegate delegate;

	private final Methods methods;

	private final Quiet quiet;

	public DefaultContext(RequestValidation validation, GenericDelegate delegate, Methods methods, Quiet quiet) {
		this.validation = validation;
		this.delegate = delegate;
		this.methods = methods;
		this.quiet = quiet;
	}

	public Invoker get(Service service) {
		return this.invokers.get(service);
	}

	public Map<Service, Object> services() {
		return this.services;
	}

	@Override
	public void export(Service service, Object instance) {
		this.valid(service);
		this.services.put(service, instance);
		this.invokers.put(service, Mocker.class.isAssignableFrom(instance.getClass()) ? new MockerInvoker(instance) : new ProxyInvoker(instance));
	}

	public void logout(Service service) throws Exception {
		this.invokers.remove(service);
		this.services.remove(service);
	}

	private void valid(Service service) {
		// The same service uses a single tag even if several versions are exported on one host
		if (DefaultContext.CONFLICT && this.invokers.containsKey(service)) {
			throw new KeplerValidateException("Duplicate service for: " + service);
		}
	}

	private class MockerInvoker implements Invoker {

		private final Mocker mocker;

		private MockerInvoker(Object service) {
			super();
			this.mocker = Mocker.class.cast(service);
		}

		@Override
		public Object invoke(Request request, Method method) throws Throwable {
			return this.mocker.mock(request);
		}

		@Override
		public boolean actived() {
			return true;
		}
	}

	private class ProxyInvoker implements Invoker {

		private final Object service;

		private ProxyInvoker(Object service) {
			super();
			this.service = service;
		}

		@Override
		public Object invoke(Request request, Method method) throws Throwable {
			// Try to resolve a generic request
			GenericResponse generic = DefaultContext.this.delegate.delegate(DefaultContext.this.services.get(request.service()), request.method(), request);
			// Use generic handling for a generic request, otherwise a standard invocation
			return generic.valid() ? generic.response() : this.invoke4method(DefaultContext.this.validation.valid(request));
		}

		/**
		 * Standard invocation
		 * 
		 * @param request
		 * @return
		 * @throws Throwable
		 */
		private Object invoke4method(Request request) throws Throwable {
			// Get the target method
			Method method = DefaultContext.this.methods.method(Service.clazz(request.service()), request.method(), request.types()).method();
			try {
				return this.response(request, this.exists(request, method).invoke(this.service, request.args()));
			} catch (NoSuchMethodException exception) {
				// Rethrow as-is so the client can locate the problem
				DefaultContext.LOGGER.error(exception.getMessage(), exception);
				throw exception;
			} catch (Throwable throwable) {
				// Quiet exception check, or log locally
				DefaultContext.this.quiet.print(request, throwable);
				throw this.throwable(method, this.cause(throwable));
			}
		}

		/**
		 * For an asynchronous invocation, treat the result as a Future and block on get(); otherwise return it directly
		 * 
		 * @param request
		 * @param response
		 * @return
		 * @throws Exception
		 */
		private Object response(Request request, Object response) throws Exception {
			// If non-null and a Future, block for the result
			return response != null && Future.class.isAssignableFrom(response.getClass()) ? Future.class.cast(response).get() : response;
		}

		/**
		 * Whether the method has been resolved
		 * 
		 * @param request
		 * @param method
		 * @return
		 * @throws NoSuchMethodException
		 */
		private Method exists(Request request, Method method) throws NoSuchMethodException {
			if (method == null) {
				throw new NoSuchMethodException("No such method: " + request.method() + " for service: " + request.service());
			}
			return method;
		}

		/**
		 * Rethrow declared exceptions (and subclasses) or JDK built-in exceptions; otherwise wrap in KeplerRemoteException
		 * 
		 * @param method
		 * @param throwable
		 * @return
		 */
		private Throwable throwable(Method method, Throwable throwable) {
			// Guard case, built-in exception
			if (throwable.getClass().getName().startsWith("java")) {
				return throwable;
			}
			for (Class<?> exception : method.getExceptionTypes()) {
				// Declared exception
				if (exception.isAssignableFrom(throwable.getClass())) {
					return throwable;
				}
			}
			return new KeplerRemoteException(new StringBuffer().append(throwable.getClass()).append(" (").append(throwable.getMessage()).append(") ").toString());
		}

		/**
		 * Get the root exception
		 * 
		 * @param throwable
		 * @return
		 */
		private Throwable cause(Throwable throwable) {
			// Example: throw null
			return (throwable == null || throwable.getCause() == null) ? throwable : this.cause(throwable.getCause());
		}

		public boolean actived() {
			return true;
		}
	}
}
