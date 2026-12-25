package com.kepler.generic.reflect.convert;

/**
 * @author KimShen
 *
 */
public interface ConvertorSelector {

	/**
	 * Select a Convertor for the given Class
	 * 
	 * @param clazz 
	 * @return
	 * @throws Exception
	 */
	public Convertor select(Class<?> clazz);
}
