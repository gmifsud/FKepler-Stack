package com.kepler.generic.reflect.impl;

import java.lang.reflect.InvocationTargetException;
import java.lang.reflect.Method;

import org.apache.commons.logging.Log;
import org.apache.commons.logging.LogFactory;

import com.kepler.KeplerGenericException;
import com.kepler.KeplerValidateException;
import com.kepler.config.PropertiesUtils;
import com.kepler.failure.RemoteFailures;
import com.kepler.generic.GenericDelegate;
import com.kepler.generic.GenericResponse;
import com.kepler.generic.GenericResponseFactory;
import com.kepler.generic.reflect.analyse.Fields;
import com.kepler.generic.reflect.analyse.FieldsAnalyser;
import com.kepler.method.MethodInfo;
import com.kepler.protocol.Request;
import com.kepler.protocol.RequestValidation;
import com.kepler.service.Quiet;

/**
 * @author KimShen
 *
 */
abstract public class DefaultDelegate implements GenericDelegate {

	public static final String DELEGATE_KEY = DefaultDelegate.class.getName().toLowerCase() + ".delegate";

	public static final String DELEGATE_VAL = PropertiesUtils.get(DefaultDelegate.DELEGATE_KEY, "generic_reflect");

	private static final Log LOGGER = LogFactory.getLog(DefaultDelegate.class);

	private final GenericResponseFactory factory;

	private final RequestValidation validation;

	private final FieldsAnalyser analyser;

	private final RemoteFailures failures;

	private final Quiet quiet;

	public DefaultDelegate(GenericResponseFactory factory, RequestValidation validation, FieldsAnalyser analyser, Quiet quiet, RemoteFailures failures) {
		this.validation = validation;
		this.analyser = analyser;
		this.failures = failures;
		this.factory = factory;
		this.quiet = quiet;
	}

	/**
	 * Get the Fields, throwing an exception if absent
	 * 
	 * @param method
	 * @return
	 * @throws Exception
	 */
	private Fields[] fields(Method method) throws Exception {
		Fields[] fields = this.analyser.get(method);
		if (fields == null) {
			throw new KeplerGenericException("No such analyser for: " + method + ", please set @Generic");
		}
		return fields;
	}

	/**
	 * Whether to log the exception (or stay quiet)
	 */
	private void exception(Object instance, Request request, String method, Throwable e) {
		try {
			this.quiet.print(request, this.method(instance, method, request).method(), e);
		} catch (Throwable inner) {
			DefaultDelegate.LOGGER.debug("Method could not be determined, or exception not be read", inner);
			this.failures.log(request, e);
		}
	}

	/**
	 * A validator that fails in any other way than by refusing the arguments has failed as a part of the service
	 */
	private Object[] valid(Object[] args) throws InvocationTargetException {
		try {
			return this.validation.valid(args);
		} catch (KeplerValidateException e) {
			throw e;
		} catch (Throwable e) {
			throw new InvocationTargetException(e);
		}
	}

	@Override
	public GenericResponse delegate(Object instance, String method, Request request) throws KeplerGenericException {
		MethodInfo info = null;
		try {
			info = this.method(instance, method, request);
			Object[] args = this.args(info, request);
			// Fields for the Method
			Fields[] fields_all = this.fields(info.method());
			for (int index = 0; index < fields_all.length; index++) {
				Fields fields = fields_all[index];
				// If the argument list or current value is Null use Null, otherwise try to parse
				args[index] = args[index] == null ? null : fields.actual(args[index]);
			}
			// Proxied invocation
			return this.factory.response(info.method().invoke(instance, this.valid(args)));
		} catch (NoSuchMethodException e) {
			// NoSucheMethod ignores quiet mode
			DefaultDelegate.LOGGER.error(RemoteFailures.message(request, e.getMessage()), e);
			throw this.failures.missing4generic(request, e);
		} catch (Throwable e) {
			this.exception(instance, request, method, e);
			throw this.failures.generic(request, info != null ? info.method() : null, e);
		}
	}

	abstract MethodInfo method(Object instance, String method, Request request) throws Exception;

	abstract Object[] args(MethodInfo info, Request request) throws Exception;
}