package com.kepler.transaction;

/**
 * @author KimShen
 *
 */
public interface Invoker {

	/**
	 * @param uuid transaction ID
	 * @param args actual arguments
	 * @return execution result
	 * @throws Exception
	 */
	public Object invoke(String uuid, Object... args) throws Exception;
}
