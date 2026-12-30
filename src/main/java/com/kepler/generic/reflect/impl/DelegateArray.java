package com.kepler.generic.reflect.impl;

import com.kepler.failure.RemoteFailures;
import com.kepler.generic.GenericDelegate;
import com.kepler.generic.GenericResponseFactory;
import com.kepler.generic.reflect.GenericArgs;
import com.kepler.generic.reflect.analyse.FieldsAnalyser;
import com.kepler.method.MethodInfo;
import com.kepler.method.Methods;
import com.kepler.protocol.Request;
import com.kepler.protocol.RequestValidation;
import com.kepler.service.Quiet;

/**
 * @author KimShen
 *
 */
public class DelegateArray extends DefaultDelegate implements GenericDelegate {

	private final Methods methods;

	public DelegateArray(GenericResponseFactory factory, RequestValidation validation, FieldsAnalyser analyser, Methods methods, Quiet quiet, RemoteFailures failures) {
		super(factory, validation, analyser, quiet, failures);
		this.methods = methods;
	}

	@Override
	protected MethodInfo method(Object instance, String method, Request request) throws Exception {
		// Actual method matched by arguments (using Instance.class)
		GenericArgs args = GenericArgs.class.cast(request.args()[0]);
		return args.guess() ? this.methods.method(instance.getClass(), method, args.args().length) : this.methods.method(instance.getClass(), method, args.classes());
	}

	@Override
	protected Object[] args(MethodInfo detail, Request request) throws Exception {
		return GenericArgs.class.cast(request.args()[0]).args();
	}
}