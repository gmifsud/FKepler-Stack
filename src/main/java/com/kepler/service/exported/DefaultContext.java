package com.kepler.service.exported;

import java.lang.reflect.Method;
import java.util.HashMap;
import java.util.Map;
import java.util.concurrent.Future;

import org.apache.commons.logging.Log;
import org.apache.commons.logging.LogFactory;

import com.kepler.KeplerValidateException;
import com.kepler.config.PropertiesUtils;
import com.kepler.failure.RemoteFailures;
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

	private final RemoteFailures failures;

	private final Methods methods;

	private final Quiet quiet;

	public DefaultContext(RequestValidation validation, GenericDelegate delegate, Methods methods, Quiet quiet, RemoteFailures failures) {
		this.validation = validation;
		this.delegate = delegate;
		this.failures = failures;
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
			try {
				return this.mocker.mock(request);
			} catch (Throwable throwable) {
				throw DefaultContext.this.failures.other(request, throwable);
			}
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
			return generic.valid() ? generic.response() : this.invoke4method(this.valid(request));
		}

		private Request valid(Request request) throws Throwable {
			try {
				return DefaultContext.this.validation.valid(request);
			} catch (KeplerValidateException exception) {
				throw DefaultContext.this.failures.invalid(request, exception);
			} catch (Throwable throwable) {
				throw DefaultContext.this.failures.other(request, throwable);
			}
		}

		/**
		 * Standard invocation
		 * 
		 * @param request
		 * @return
		 * @throws Throwable
		 */
		private Object invoke4method(Request request) throws Throwable {
			Method method = null;
			try {
				// Get the target method
				method = DefaultContext.this.methods.method(Service.clazz(request.service()), request.method(), request.types()).method();
				return this.response(request, this.exists(request, method).invoke(this.service, request.args()));
			} catch (NoSuchMethodException exception) {
				DefaultContext.LOGGER.error(RemoteFailures.message(request, exception.getMessage()), exception);
				throw DefaultContext.this.failures.missing(request, exception);
			} catch (Throwable throwable) {
				// Quiet exception check, or log locally
				DefaultContext.this.failures.log(request, throwable);
				throw DefaultContext.this.failures.service(request, method, throwable);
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

		public boolean actived() {
			return true;
		}
	}
}
