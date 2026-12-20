package com.kepler;

/**
 * Asynchronous request error
 * 
 * @author kim 2015-08-28
 */
public class KeplerAsyncException extends KeplerLocalException {

	private static final long serialVersionUID = 1L;

	public KeplerAsyncException(Throwable e) {
		super(e);
	}
}
