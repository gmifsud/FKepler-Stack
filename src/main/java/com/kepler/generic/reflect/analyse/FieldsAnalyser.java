package com.kepler.generic.reflect.analyse;

import java.lang.reflect.Method;

/**
 * Fields analyser
 * 
 * @author KimShen
 *
 */
public interface FieldsAnalyser {

	/**
	 * Get the Fields for a Class
	 * 
	 * @param clazz
	 * @return
	 */
	public Fields get(Class<?> clazz);

	/**
	 * Get the Fields array for a Method
	 * 
	 * @param method
	 * @return
	 */
	public Fields[] get(Method method);

	/**
	 * Get the Fields for a Class and extension
	 * 
	 * @param clazz
	 * @param extension
	 * @return
	 */
	public Fields get(Class<?> clazz, Class<?>[] extension);
}
