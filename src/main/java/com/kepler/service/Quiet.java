package com.kepler.service;

import java.lang.reflect.Method;

import com.kepler.protocol.Request;

/**
 * Quiet service registry
 * 
 * @author kim 2015-12-15
 */
public interface Quiet {

	public boolean quiet(Request request, Method method, Class<? extends Throwable> throwable);

	/**
	 * Whether the exception is quiet
	 * 
	 * @param request
	 * @param throwable
	 * @return
	 */
	public boolean quiet(Request request, Class<? extends Throwable> throwable);

	public boolean print(Request request, Method method, Throwable throwable);

	/**
	 * Log the exception if it is not quiet
	 * 
	 * @param request
	 * @param throwable
	 */
	public boolean print(Request request, Throwable throwable);
}
