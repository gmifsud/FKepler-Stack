package com.kepler.failure;

import java.lang.reflect.InvocationTargetException;
import java.lang.reflect.Method;
import java.lang.reflect.UndeclaredThrowableException;
import java.util.Arrays;
import java.util.Collections;
import java.util.HashSet;
import java.util.IdentityHashMap;
import java.util.Iterator;
import java.util.Set;
import java.util.concurrent.CompletionException;
import java.util.concurrent.ExecutionException;

import org.apache.commons.logging.Log;
import org.apache.commons.logging.LogFactory;

import com.kepler.KeplerException;
import com.kepler.KeplerGenericException;
import com.kepler.KeplerRemoteException;
import com.kepler.KeplerRoutingException;
import com.kepler.KeplerSerialException;
import com.kepler.KeplerValidateException;
import com.kepler.config.PropertiesUtils;
import com.kepler.org.apache.commons.lang.reflect.MethodUtils;
import com.kepler.protocol.Request;
import com.kepler.service.Quiet;
import com.kepler.service.Service;
import com.kepler.trace.Trace;

/**
 * Decides what a caller learns about a failure (ERR-002, ADR 0005). An exception that belongs to the service's contract, because the
 * method declares it or it is marked as quiet, travels as itself but without its stack trace and the exceptions it holds. Every other
 * failure becomes a Kepler exception with a stable code and a safe message.
 * 
 * DefaultContext and DefaultDelegate classify what comes out of a service, for remote and local callers alike. DefaultServer passes
 * whatever arrives before a reply is written through {@link #reply}, which is therefore the boundary: it lets through what this class
 * has made, and classifies everything else.
 */
public class RemoteFailures {

	/**
	 * Whether to send exceptions as they are, with their stack traces and internal types
	 */
	private static final boolean DISCLOSE = PropertiesUtils.get(RemoteFailures.class.getName().toLowerCase() + ".disclose", false);

	/**
	 * A clause with one of these admits every exception, so it declares none
	 */
	private static final Set<Class<?>> BROAD = Collections.unmodifiableSet(new HashSet<Class<?>>(Arrays.<Class<?>>asList(Throwable.class, Exception.class, RuntimeException.class, Error.class)));

	private static final Log LOGGER = LogFactory.getLog(RemoteFailures.class);

	private static final String UNENCODABLE = "The result could not be encoded";

	private static final String MISMATCH = "The arguments do not fit the method";

	private static final String INVALID = "The arguments are not valid";

	private static final String FAILED = "The service failed";

	private final Quiet quiet;

	public RemoteFailures(Quiet quiet) {
		this.quiet = quiet;
		if (RemoteFailures.DISCLOSE) {
			RemoteFailures.LOGGER.warn("Exceptions of this node's services are sent to callers with their stack traces and internal types (" + RemoteFailures.class.getName().toLowerCase() + ".disclose)");
		}
	}

	/**
	 * A service method failed. The caller of this method has logged the exception.
	 * 
	 * @param method    The interface's method, or null if it could not be determined
	 * @param throwable As thrown by Method.invoke or Future.get
	 */
	public Throwable service(Request request, Method method, Throwable throwable) {
		if (RemoteFailures.DISCLOSE) {
			return this.disclosed(method, this.root(throwable));
		}
		// Method.invoke wraps whatever the service throws, so this one is about the arguments
		if (throwable instanceof IllegalArgumentException) {
			return RemoteFailures.made(new KeplerRemoteException(RemoteFailures.MISMATCH).code(FailureCode.INVALID_ARGUMENT));
		}
		Throwable exposed = this.exposed(request, method, RemoteFailures.thrown(throwable));
		return exposed != null ? exposed : RemoteFailures.made(new KeplerRemoteException(RemoteFailures.FAILED).code(FailureCode.INTERNAL));
	}

	/**
	 * A generic call failed. The caller of this method has logged the exception.
	 * 
	 * @param method The method that was found on the instance, or null if there is none
	 */
	public KeplerGenericException generic(Request request, Method method, Throwable throwable) {
		if (RemoteFailures.DISCLOSE) {
			return new KeplerGenericException(throwable instanceof InvocationTargetException ? InvocationTargetException.class.cast(throwable).getTargetException() : throwable);
		}
		if (throwable instanceof InvocationTargetException) {
			Throwable exposed = this.exposed(request, this.contract(request, method), RemoteFailures.thrown(throwable));
			return exposed != null ? this.describe(request, exposed) : RemoteFailures.made(new KeplerGenericException(RemoteFailures.FAILED).code(FailureCode.INTERNAL));
		}
		if (throwable instanceof KeplerValidateException) {
			return RemoteFailures.made(new KeplerGenericException(this.reason(KeplerValidateException.class.cast(throwable))).code(FailureCode.INVALID_ARGUMENT));
		}
		// The method was not reached: either Kepler refused the call itself, or the arguments could not be converted
		return throwable instanceof KeplerGenericException ? RemoteFailures.made(new KeplerGenericException(RemoteFailures.FAILED).code(FailureCode.INTERNAL)) : RemoteFailures.made(new KeplerGenericException(RemoteFailures.MISMATCH).code(FailureCode.INVALID_ARGUMENT));
	}

	public Throwable missing(Request request, NoSuchMethodException exception) {
		return RemoteFailures.DISCLOSE ? exception : RemoteFailures.made(new KeplerRemoteException(this.missing(request)).code(FailureCode.NOT_FOUND));
	}

	public KeplerGenericException missing4generic(Request request, NoSuchMethodException exception) {
		return RemoteFailures.DISCLOSE ? new KeplerGenericException(exception.getMessage()) : RemoteFailures.made(new KeplerGenericException(this.missing(request)).code(FailureCode.NOT_FOUND));
	}

	/**
	 * Request validation refused the arguments
	 */
	public KeplerException invalid(Request request, KeplerValidateException exception) {
		if (RemoteFailures.DISCLOSE) {
			return exception;
		}
		if (exception.getCause() != null) {
			this.quiet.print(request, exception);
		}
		return RemoteFailures.made(new KeplerValidateException(this.reason(exception)).code(FailureCode.INVALID_ARGUMENT));
	}

	public KeplerException unknown(Service service) {
		KeplerRoutingException exception = new KeplerRoutingException("None invoker for " + service);
		return RemoteFailures.DISCLOSE ? exception : RemoteFailures.made(exception.code(FailureCode.NOT_FOUND));
	}

	/**
	 * The last step before a reply is written. Never throws, because the caller would then get no reply at all.
	 */
	public Throwable reply(Request request, Throwable throwable) {
		return ExposedCopy.made(throwable) ? throwable : this.other(request, throwable);
	}

	/**
	 * Anything that is not known to come from a service method, such as the failure of a mock or a validator. Logs it, and never throws.
	 */
	public Throwable other(Request request, Throwable throwable) {
		if (RemoteFailures.DISCLOSE) {
			return throwable;
		}
		this.log(request, throwable);
		Throwable exposed = this.exposed(request, this.contract(request), throwable);
		return exposed != null ? exposed : RemoteFailures.made(new KeplerRemoteException(RemoteFailures.FAILED).code(FailureCode.INTERNAL));
	}

	/**
	 * Log a failure unless it is quiet. Never throws: getMessage can be overridden, and must cost neither the reply nor the log entry.
	 */
	public void log(Request request, Throwable throwable) {
		try {
			this.quiet.print(request, throwable);
		} catch (Throwable e) {
			this.unreadable(request, RemoteFailures.thrown(throwable));
		}
	}

	private void unreadable(Request request, Throwable throwable) {
		String message = RemoteFailures.message(request, "Unreadable " + throwable.getClass().getName());
		try {
			Exception frames = new Exception(message);
			frames.setStackTrace(throwable.getStackTrace());
			RemoteFailures.LOGGER.error(message, frames);
		} catch (Throwable e) {
			RemoteFailures.LOGGER.error(message);
		}
	}

	/**
	 * Text for the provider's log, in the format of Quiet.print
	 */
	public static String message(Request request, String message) {
		return "[trace=" + request.get(Trace.TRACE) + "][message=" + message + "]";
	}

	/**
	 * Mark an exception of this class as one that reply lets through
	 */
	private static <T extends Throwable> T made(T exception) {
		try {
			return ExposedCopy.of(exception);
		} catch (InstantiationException e) {
			throw new IllegalStateException(e);
		}
	}

	/**
	 * A reply could not be encoded, and this goes in its place. Static because Encoder also serves the client.
	 */
	public static Throwable unencodable(KeplerSerialException exception) {
		return RemoteFailures.DISCLOSE ? exception : RemoteFailures.made(new KeplerRemoteException(RemoteFailures.UNENCODABLE).code(FailureCode.INTERNAL));
	}

	/**
	 * No delegate knows the request's kind of generic call. Static because DelegateRoot decides nothing else.
	 */
	public static KeplerGenericException unsupported() {
		KeplerGenericException exception = new KeplerGenericException("Unsupported request");
		return RemoteFailures.DISCLOSE ? exception : RemoteFailures.made(exception.code(FailureCode.INVALID_ARGUMENT));
	}

	/**
	 * The exception for the caller if it belongs to the contract, or null. Only looks through what a Future or a proxy can have added: if
	 * the service itself has wrapped a declared exception in another one, it has decided against throwing it.
	 */
	private Throwable exposed(Request request, Method method, Throwable throwable) {
		try {
			// A chain can be a cycle
			Set<Throwable> visited = Collections.newSetFromMap(new IdentityHashMap<Throwable, Boolean>());
			for (Throwable each = throwable; each != null && visited.add(each); each = RemoteFailures.wrapper(each) ? each.getCause() : null) {
				if (this.declared(method, each.getClass()) || this.quiet.quiet(request, method, each.getClass())) {
					return this.uncoded(ExposedCopy.of(each));
				}
			}
		} catch (Throwable e) {
			RemoteFailures.LOGGER.error(RemoteFailures.message(request, "Exception could not be copied, so the caller gets " + FailureCode.INTERNAL), e);
		}
		return null;
	}

	/**
	 * A code that the service has received from another node says nothing about this one
	 */
	private Throwable uncoded(Throwable exposed) {
		if (exposed instanceof Coded) {
			Coded.class.cast(exposed).code(null);
		}
		return exposed;
	}

	private static boolean wrapper(Throwable throwable) {
		return throwable instanceof InvocationTargetException || throwable instanceof ExecutionException || throwable instanceof CompletionException || throwable instanceof UndeclaredThrowableException;
	}

	/**
	 * What the service threw, without the wrapper that Method.invoke or Future.get always adds
	 */
	private static Throwable thrown(Throwable throwable) {
		Throwable cause = throwable instanceof InvocationTargetException || throwable instanceof ExecutionException ? ExposedCopy.cause(throwable) : null;
		return cause != null ? cause : throwable;
	}

	private boolean declared(Method method, Class<?> throwable) {
		if (method != null) {
			for (Class<?> exception : method.getExceptionTypes()) {
				if (!RemoteFailures.BROAD.contains(exception) && exception.isAssignableFrom(throwable)) {
					return true;
				}
			}
		}
		return false;
	}

	private Method contract(Request request) {
		return this.contract(request, request.method(), request.types());
	}

	/**
	 * A generic call finds its method on the instance, but the contract is the interface
	 */
	private Method contract(Request request, Method method) {
		return method == null ? null : this.contract(request, method.getName(), method.getParameterTypes());
	}

	private Method contract(Request request, String method, Class<?>[] types) {
		try {
			return MethodUtils.getMatchingAccessibleMethod(Service.clazz(request.service()), method, types);
		} catch (Exception | LinkageError e) {
			RemoteFailures.LOGGER.warn("No contract for " + request.service() + "." + method + ": " + e.getMessage(), e);
			return null;
		}
	}

	private KeplerGenericException describe(Request request, Throwable exposed) {
		try {
			KeplerGenericException exception = new KeplerGenericException(exposed);
			for (Iterator<Object> values = exception.getFields().values().iterator(); values.hasNext();) {
				if (ExposedCopy.internal(values.next())) {
					values.remove();
				}
			}
			return RemoteFailures.made(exception);
		} catch (Throwable e) {
			// Its getMessage can throw. The original has been logged
			RemoteFailures.LOGGER.warn(RemoteFailures.message(request, "Could not describe " + exposed.getClass().getName() + ": " + e.getClass().getName()));
			return RemoteFailures.made(new KeplerGenericException(RemoteFailures.FAILED).code(FailureCode.INTERNAL));
		}
	}

	private String missing(Request request) {
		return "No such method: " + request.method() + " for service: " + request.service();
	}

	/**
	 * The validator's own text, unless it was made from an exception
	 */
	private String reason(KeplerValidateException exception) {
		return exception.getCause() == null && exception.getMessage() != null ? exception.getMessage() : RemoteFailures.INVALID;
	}

	/**
	 * With DISCLOSE: the root exception as it is if it is built in or declared, otherwise its class and message
	 */
	private Throwable disclosed(Method method, Throwable throwable) {
		// Guard case, built-in exception
		if (throwable.getClass().getName().startsWith("java")) {
			return throwable;
		}
		if (method != null) {
			for (Class<?> exception : method.getExceptionTypes()) {
				if (exception.isAssignableFrom(throwable.getClass())) {
					return throwable;
				}
			}
		}
		return new KeplerRemoteException(new StringBuffer().append(throwable.getClass()).append(" (").append(throwable.getMessage()).append(") ").toString());
	}

	private Throwable root(Throwable throwable) {
		return throwable.getCause() == null ? throwable : this.root(throwable.getCause());
	}
}
