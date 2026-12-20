package com.kepler;

/**
 * @author kim 2015-07-08
 */
public class KeplerValidateException extends KeplerLocalException {

	private static final long serialVersionUID = 1L;

	public KeplerValidateException(String e) {
		super(e);
	}

	public KeplerValidateException(Throwable e) {
		super(e);
	}
}
