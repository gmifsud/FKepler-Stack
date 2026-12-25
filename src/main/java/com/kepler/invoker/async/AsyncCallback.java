package com.kepler.invoker.async;

/**
 * @author kim
 *
 * 2016-02-16
 */
abstract public class AsyncCallback {


	/**
	 * Callback on success
	 * 
	 * @param args
	 */
	abstract protected void callback(Object... args);

	/**
	 * Callback on failure
	 * 
	 * @param throwable
	 */
	abstract protected void throwable(Throwable throwable);
}
