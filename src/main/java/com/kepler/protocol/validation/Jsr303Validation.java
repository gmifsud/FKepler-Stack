package com.kepler.protocol.validation;

import java.util.Set;

import javax.validation.ConstraintViolation;
import javax.validation.Validation;
import javax.validation.Validator;

import com.kepler.KeplerValidateException;
import com.kepler.protocol.Request;
import com.kepler.protocol.RequestValidation;

/**
 * @author kim 2015-10-30
 */
public class Jsr303Validation implements RequestValidation {

	private static final Validator VALIDATOR = Validation.buildDefaultValidatorFactory().getValidator();

	private final Scope support;

	public Jsr303Validation(Scope support) {
		super();
		this.support = support;
	}

	/**
	 * Combine exceptions and throw
	 * 
	 * @param exceptions
	 */
	private void appendAndThrow(Set<ConstraintViolation<Object>> exceptions) {
		StringBuffer buffer = new StringBuffer();
		for (ConstraintViolation<Object> valid : exceptions) {
			// [property path 1=error message] [property path 2=error message]
			buffer.append("[").append(valid.getPropertyPath()).append("=").append(valid.getMessage() + "]");
		}
		throw new KeplerValidateException(buffer.toString());
	}

	private void valid(Object arg) {
		if (arg != null) {
			Set<ConstraintViolation<Object>> exceptions = Jsr303Validation.VALIDATOR.validate(arg);
			// If there are violations, assemble them
			if (!exceptions.isEmpty()) {
				this.appendAndThrow(exceptions);
			}
		}
	}

	public Object[] valid(Object[] args) throws KeplerValidateException {
		for (Object arg : args) {
			this.valid(arg);
		}
		return args;
	}

	@Override
	public Request valid(Request request) throws KeplerValidateException {
		for (Object arg : request.args()) {
			this.valid(arg);
		}
		return request;
	}

	public Scope scope() {
		return this.support;
	}
}
