package com.kepler;

import com.kepler.config.PropertiesUtils;

/**
 * @author kim
 *
 * 2016-02-17
 */
public class KeplerException extends RuntimeException {

	private static final boolean STACK = PropertiesUtils.get(KeplerException.class.getName().toLowerCase() + ".stack_trace", false);

	private static final long serialVersionUID = 1L;

	public KeplerException(String e) {
		super(e);
	}

	public KeplerException(Throwable e) {
		super(e);
	}

	public Throwable fillInStackTrace() {
		// Return immediately if stack traces are disabled
		return KeplerException.STACK ? super.fillInStackTrace() : null;
	}
}
