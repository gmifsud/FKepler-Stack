package com.kepler.method;

/**
 * Method lookup
 * 
 * @author KimShen
 *
 */
public interface Methods {

	/**
	 * @param look up by parameter count
	 * 
	 * @throws Exception
	 */
	public MethodInfo method(Class<?> service, String method, int size) throws Exception;

	/**
	 * @param look up by parameter types
	 * 
	 * @throws Exception
	 */
	public MethodInfo method(Class<?> service, String method, Class<?>[] classes) throws Exception;

	/**
	 * @param look up by parameter names
	 * 
	 * @throws Exception
	 */
	public MethodInfo method(Object instance, String method, String[] names) throws Exception;
}
