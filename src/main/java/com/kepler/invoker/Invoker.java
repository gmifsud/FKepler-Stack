package com.kepler.invoker;

import java.lang.reflect.Method;

import com.kepler.protocol.Request;

/**
 * @author kim 2015-07-08
 */
public interface Invoker {

	public static final Object EMPTY = new Object();

	/**
	 * @param request
	 * @param method original method, may be null
	 * @return
	 * @throws Throwable
	 */
	public Object invoke(Request request, Method method) throws Throwable;

	/**
	 * Whether this Invoker is activated
	 * 
	 * @return
	 */
	public boolean actived();
}
